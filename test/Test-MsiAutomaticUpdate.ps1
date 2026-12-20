[CmdletBinding()]
param([Parameter(Mandatory)][string]$First,[Parameter(Mandatory)][string]$Next)
$ErrorActionPreference='Stop'
$First=(Resolve-Path -LiteralPath $First).Path
$Next=(Resolve-Path -LiteralPath $Next).Path
$engine=Join-Path $env:SystemRoot 'System32\msiexec.exe'
$prog=Join-Path $env:LOCALAPPDATA 'Programs\Malva-Setup-QA'
$profile=Join-Path $env:LOCALAPPDATA 'LyraelDesktopSetupQA'
$pack=Join-Path $env:LOCALAPPDATA 'Malva-Setup-QA\VoicePackages'
$menu=Join-Path ([Environment]::GetFolderPath('Programs')) 'Malva-Setup-QA'
$exe=Join-Path $prog 'MalvaDesktop.exe'
$reg='HKCU:\Software\LyraelDesktopSetupQA'
$run='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$token=[Guid]::NewGuid().ToString('N')
$qaGuid='{9718B09D-ABDB-42B9-B329-9CB32D2C821D}'
foreach($p in $prog,$profile,$pack,$menu){if(Test-Path -LiteralPath $p){throw "Existing QA location; nothing was changed: $p"}}
$oldRegistry=Test-Path -LiteralPath $reg
if($oldRegistry -and (@(Get-ChildItem -LiteralPath $reg).Count -or
    @((Get-Item -LiteralPath $reg).Property | Where-Object {$_ -ne 'Url'}).Count)){
    throw 'Existing non-default QA registry state.'
}
if((Get-ItemProperty $run -Name LyraelDesktopSetupQA -ErrorAction SilentlyContinue).LyraelDesktopSetupQA){
    throw 'Existing QA startup entry.'
}
function Assert([bool]$condition,[string]$message){if(!$condition){throw $message};Write-Host "OK: $message"}
function InstallerProperty([string]$source,[string]$name){
    $instance=New-Object -ComObject WindowsInstaller.Installer
    $db=$instance.OpenDatabase($source,0)
    $view=$db.OpenView(("SELECT {0}Value{0} FROM {0}Property{0} WHERE {0}Property{0}='{1}'" -f [char]96,$name))
    $null=$view.Execute()
    return [string]$view.Fetch().StringData(1)
}
foreach($p in $First,$Next){
    if((Split-Path -Leaf $p) -notmatch '^Malva-Setup-QA-[0-9.]+\.msi$' -or
       (Get-Item -LiteralPath $p).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
       (InstallerProperty $p 'UpgradeCode') -ine $qaGuid){throw 'Only isolated QA packages are allowed.'}
}
$from=InstallerProperty $First 'ProductVersion'
$to=InstallerProperty $Next 'ProductVersion'
if([Version]$from -ge [Version]$to){throw 'Upgrade version must be newer.'}
$firstCode=InstallerProperty $First 'ProductCode'
$nextCode=InstallerProperty $Next 'ProductCode'
function WindowsInstall([string]$mode,[string]$target,[string]$props=''){
    $result=Start-Process -FilePath $engine -ArgumentList "$mode `"$target`" /qn /norestart $props" -PassThru -Wait -WindowStyle Hidden
    return $result.ExitCode
}
function RunUpdate([string]$msi,[string]$version,[string]$sha){
    $result=Start-Process -FilePath $exe -ArgumentList "--qa-start-msi `"$msi`" $version $sha" -PassThru -Wait -WindowStyle Hidden
    return $result.ExitCode
}
function Reports { @(Get-ChildItem -LiteralPath (Join-Path $profile 'MsiUpdates') -Filter 'qa-result.txt' -Recurse -File -ErrorAction SilentlyContinue) }
function WaitForReports([int]$count){
    $until=(Get-Date).AddSeconds(35)
    do{
        if(@(Reports).Count -ge $count){return}
        Start-Sleep -Milliseconds 250
    }while((Get-Date) -lt $until)
    throw 'The verified update did not finish in QA.'
}
function State {
    Assert ((Get-Content -LiteralPath (Join-Path $profile 'qa-session.txt') -Raw) -eq $token) 'the desktop profile has not changed'
    Assert ((Get-Content -LiteralPath (Join-Path $pack 'qa-voice-marker.txt') -Raw) -eq $token) 'the voice packages have not changed'
    Assert ((Get-ItemPropertyValue -LiteralPath $reg -Name QaPreference) -eq $token) 'the stored preference has not changed'
    Assert ((Get-ItemPropertyValue -LiteralPath $run -Name LyraelDesktopSetupQA) -eq ('"'+$exe+'" --tray')) 'the enabled desktop startup survives'
    Assert (@(Get-ChildItem -LiteralPath $menu -Filter '*.lnk' -File).Count -eq 1) 'the original Start shortcut survives'
}
try{
    Assert ((WindowsInstall '/i' $First 'STARTMENUOPTIN=1 AUTOSTARTOPTIN=1') -eq 0) "initial per-user setup $from"
    Assert ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -eq "$from.0") 'baseline executable has the expected version'
    [void][IO.Directory]::CreateDirectory($profile)
    [void][IO.Directory]::CreateDirectory($pack)
    [IO.File]::WriteAllText((Join-Path $profile 'qa-session.txt'),$token)
    [IO.File]::WriteAllText((Join-Path $pack 'qa-voice-marker.txt'),$token)
    New-ItemProperty -LiteralPath $reg -Name QaPreference -Value $token | Out-Null
    $hash=(Get-FileHash -LiteralPath $Next).Hash.ToLowerInvariant()
    Assert ((RunUpdate $Next $to ('0'*64)) -eq 1) 'incorrect digest rejected before app shutdown'
    Assert ((RunUpdate $Next $from $hash) -eq 1) 'incorrect package version rejected before app shutdown'
    Assert ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -eq "$from.0") 'failed preflight did not change the installed app'
    State

    Assert ((RunUpdate $Next $to $hash) -eq 0) 'installed app handed off the verified MSI'
    WaitForReports 1
    Assert ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -eq "$to.0") 'Windows Installer replaced the app and the replacement reopened for self-test'
    foreach($part in 'Voice\device_voice.py','Voice\device_piper.py','Voice\xtts_runner.py','Voice\device_whisper.py','Voice\dictation_calls.py','MalvaStartup.exe',
                     'Microsoft-WebView2-LICENSE.txt','Microsoft-WebView2-NOTICE.txt'){
        Assert (Test-Path -LiteralPath (Join-Path $prog $part) -PathType Leaf) "updated component $part"
    }
    State
    $missing=Join-Path $prog 'Voice\device_piper.py'
    Remove-Item -LiteralPath $missing
    Assert ((RunUpdate $Next $to $hash) -eq 0) 'handed off repair for existing per-user product'
    WaitForReports 2
    Assert (Test-Path -LiteralPath $missing -PathType Leaf) 'same-version repair restored a missing packaged voice component'
    State
    $pending=Join-Path $profile ('MsiUpdates\malva-msi-'+[Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($pending)
    [IO.File]::WriteAllText((Join-Path $pending 'candidate.msi'),'QA fixture, not a package')
    $prune=Start-Process -FilePath $exe -ArgumentList '--qa-prune' -PassThru -Wait -WindowStyle Hidden
    Assert ($prune.ExitCode -eq 0) 'next launch can prune completed staging'
    Assert (!(Get-ChildItem (Join-Path $profile 'MsiUpdates') -Filter 'msi-apply.exe' -Recurse -File)) 'old updater copies are removed'
    Assert (Test-Path -LiteralPath (Join-Path $pending 'candidate.msi') -PathType Leaf) 'unfinished downloads are not pruned'
}finally{
    foreach($code in $nextCode,$firstCode){
        $status=WindowsInstall '/x' $code
        if($status -notin @(0,1605)){Write-Warning "Isolated MSI cleanup returned $status. No production files were touched."}
    }
    $voiceMarker=Join-Path $pack 'qa-voice-marker.txt'
    if((Test-Path -LiteralPath $voiceMarker -PathType Leaf) -and
       (Get-Content -LiteralPath $voiceMarker -Raw) -eq $token){
        Remove-Item -LiteralPath $voiceMarker
        if(!@(Get-ChildItem -LiteralPath $pack -Force).Count){Remove-Item -LiteralPath $pack}
    }
    if(Test-Path -LiteralPath (Join-Path $profile 'qa-session.txt')){
        Remove-Item -LiteralPath (Join-Path $profile 'qa-session.txt')
        $updates=Join-Path $profile 'MsiUpdates'
        if(Test-Path -LiteralPath $updates){
            foreach($folder in Get-ChildItem -LiteralPath $updates -Directory){
                if($folder.Name -cnotmatch '^malva-msi-[a-f0-9]{32}$' -or
                   $folder.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){continue}
                foreach($name in 'candidate.msi','msi-apply.exe','qa-result.txt','finished'){
                    $file=Join-Path $folder.FullName $name
                    if(Test-Path -LiteralPath $file -PathType Leaf){Remove-Item -LiteralPath $file}
                }
                if(!@(Get-ChildItem -LiteralPath $folder.FullName -Force).Count){Remove-Item -LiteralPath $folder.FullName}
            }
            if(!@(Get-ChildItem -LiteralPath $updates -Force).Count){Remove-Item -LiteralPath $updates}
        }
        if(!@(Get-ChildItem -LiteralPath $profile -Force).Count){Remove-Item -LiteralPath $profile}
    }
    if(Test-Path -LiteralPath $reg){
        Remove-ItemProperty -LiteralPath $reg -Name QaPreference -ErrorAction SilentlyContinue
        if(!$oldRegistry -and !@(Get-ChildItem -LiteralPath $reg).Count -and !(Get-Item -LiteralPath $reg).Property){Remove-Item -LiteralPath $reg}
    }
}
Assert (!(Test-Path -LiteralPath $prog)) 'both test products removed'
