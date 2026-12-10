param([string]$PreviousMsi,[string]$NewMsi)
$ErrorActionPreference='Stop'
$prev=(Resolve-Path -LiteralPath $PreviousMsi).Path
$next=(Resolve-Path -LiteralPath $NewMsi).Path
if((Split-Path -Leaf $prev) -notmatch '^Lyrael-Setup-QA-[0-9.]+\.msi$' -or
   (Split-Path -Leaf $next) -notmatch '^Malva-Setup-QA-[0-9.]+\.msi$'){throw 'Only isolated testing packages are allowed'}
$run='HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run'
$runName='LyraelDesktopSetupQA'
$oldDir=Join-Path $env:LOCALAPPDATA 'Programs\Lyrael-Setup-QA'
$newDir=Join-Path $env:LOCALAPPDATA 'Programs\Malva-Setup-QA'
$marker='HKCU:\Software\LyraelDesktopSetupQA\Installer'
$pref='HKCU:\Software\LyraelDesktopSetupQA'
$qa=Join-Path (Split-Path -Parent $next) ('migration-qa-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $qa
$nv='"'+(Join-Path $newDir 'MalvaDesktop.exe')+'" --tray'
$ov='"'+(Join-Path $oldDir 'LyraelDesktop.exe')+'" --tray'
function value { [Microsoft.Win32.Registry]::GetValue($run,$runName,$null) }
function assert([bool]$ok,[string]$name){if(!$ok){throw $name};"OK: $name" }
function msi($action,$file,$label,$properties=@()){
    $log=Join-Path $qa ($label+'.log')
    $p=Start-Process msiexec.exe -ArgumentList (@($action,('"'+$file+'"'),'/qn','/norestart','/l*v',('"'+$log+'"'))+$properties) -WindowStyle Hidden -PassThru
    if(!$p.WaitForExit(60000) -or $p.ExitCode -ne 0){throw "MSI $label error: $($p.ExitCode). Log $log"}
}
if((Test-Path -LiteralPath $oldDir) -or (Test-Path -LiteralPath $newDir) -or (Test-Path -LiteralPath $marker) -or (value)){throw 'QA dirty'}
New-Item -Path $pref -Force | Out-Null
New-ItemProperty -LiteralPath $pref -Name 'RenameQA' -Value 'keep' -PropertyType String -Force | Out-Null
foreach($enabled in $false,$true){
  $props=@('STARTMENUOPTIN=1')
  if($enabled){$props+='AUTOSTARTOPTIN=1'}
  msi '/i' $prev "old-$enabled" $props
  assert ($(if($enabled){(value) -eq $ov}else{!(value)})) "previous startup choice = $enabled"
  msi '/i' $next "next-$enabled"
  assert (!(Test-Path -LiteralPath "$oldDir\LyraelDesktop.exe")) 'removes old installed binary'
  assert (Test-Path -LiteralPath "$newDir\MalvaDesktop.exe") 'installs Malva Desktop binary'
  assert ($(if($enabled){(value) -eq $nv}else{!(value)})) "preserves startup choice on rename = $enabled"
  $menu=Join-Path ([Environment]::GetFolderPath('Programs')) 'Malva-Setup-QA'
  $l=@(Get-ChildItem -LiteralPath $menu -Filter '*.lnk')
  assert ($l.Count -eq 1) 'keeps one opted-in Start shortcut'
  assert (((New-Object -ComObject WScript.Shell).CreateShortcut($l[0].FullName).TargetPath) -eq "$newDir\MalvaDesktop.exe") 'Start launches new native binary'
  assert ((Get-ItemPropertyValue -LiteralPath $pref -Name 'RenameQA') -eq 'keep') 'preserves existing user setting'
  msi '/x' $next "remove-$enabled"
  assert (!(value)) 'uninstall removes only enabled startup link of Malva'
}
Remove-ItemProperty -LiteralPath $pref -Name 'RenameQA' -ErrorAction SilentlyContinue
