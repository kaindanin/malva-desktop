[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$GenericQaMsi,
    [Parameter(Mandatory)][string]$ConfiguredQaMsi,
    [Parameter(Mandatory)][string]$ExeSha256,
    [string]$ExpectedUrl = 'https://qa-malva.tail-qa.ts.net:8444/gui/'
)
$ErrorActionPreference='Stop'
$generic=(Resolve-Path -LiteralPath $GenericQaMsi).Path
$configured=(Resolve-Path -LiteralPath $ConfiguredQaMsi).Path
if($generic -eq $configured -or $ExeSha256 -notmatch '^[a-fA-F0-9]{64}$' -or
   (Split-Path -Leaf $generic) -notmatch '^Malva-Setup-QA-[0-9.]+\.msi$' -or
   (Split-Path -Leaf $configured) -notmatch '^Malva-Setup-QA-[0-9.]+-configurado\.msi$'){
    throw 'Only distinct packages for the isolated setup test are accepted.'
}
$run='HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run'
$qa='HKCU:\Software\LyraelDesktopSetupQA'
$installed=Join-Path $env:LOCALAPPDATA 'Programs\Malva-Setup-QA'
$marker=Join-Path $qa 'Installer'
$exe=Join-Path $installed 'MalvaDesktop.exe'
$expected=$ExpectedUrl
$other='https://otro-servidor.tail-qa.ts.net:9444/gui/'
$actual=[Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\LyraelDesktop','Url',$null)
if((Test-Path -LiteralPath $installed) -or (Test-Path -LiteralPath $marker) -or
   [Microsoft.Win32.Registry]::GetValue($run,'LyraelDesktopSetupQA',$null)){
    throw 'An existing test installation was found; do not touch it.'
}
$original=$false
if(Test-Path -LiteralPath $qa){
    $old=Get-Item -LiteralPath $qa
    $original=$true
    if($old.ValueCount -ne 0 -or $old.SubKeyCount -ne 0){throw 'The QA settings key is already in use.'}
}else{$null=New-Item -Path $qa}
$logs=Join-Path (Split-Path -Parent $configured) ('logs-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $logs
$engine=Join-Path $env:SystemRoot 'System32\msiexec.exe'
$script:n=0
function Change-Msi([string]$op,[string]$msi,[int[]]$acceptable=@(0)){
    $script:n+=1
    $log=Join-Path $logs ("msi-$script:n.log")
    $p=Start-Process -FilePath $engine -ArgumentList @($op,('"' + $msi + '"'),'/qn','/norestart','/l*v',('"' + $log + '"')) -PassThru -WindowStyle Hidden
    if(-not $p.WaitForExit(90000)){throw "MSI timeout. Examine $log before another install."}
    if($p.ExitCode -notin $acceptable){throw "MSI failed ($($p.ExitCode)). See $log."}
}
function Read-QaUrl {
    [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\LyraelDesktopSetupQA','Url',$null)
}
function Ensures([bool]$condition,[string]$outcome){
    if(-not $condition){throw "Failed: $outcome"}
    Write-Output "OK: $outcome"
}
$token=[Guid]::NewGuid().ToString('N')
$null=New-ItemProperty -LiteralPath $qa -Name 'BootstrapQAMarker' -PropertyType String -Value $token
try{
    Change-Msi '/i' $generic
    Ensures ($null -eq (Read-QaUrl)) 'generic does not write a URL'
    Ensures ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -eq $ExeSha256) 'installs the approved EXE'
    Change-Msi '/i' $configured
    Ensures ((Read-QaUrl) -ceq $expected) 'configured package initializes URL when upgrading an unconfigured installation of the same version'
    Change-Msi '/x' $generic @(1605)
    Change-Msi '/x' $configured
    Ensures ((Read-QaUrl) -ceq $expected) 'uninstall preserves the selected address'
    Remove-ItemProperty -LiteralPath $qa -Name 'Url'
    Change-Msi '/i' $configured
    Ensures ((Read-QaUrl) -ceq $expected) 'installation without any existing URL receives the private server automatically'
    $null=Set-ItemProperty -LiteralPath $qa -Name 'Url' -Value $other
    Change-Msi '/i' $generic
    Ensures ((Read-QaUrl) -ceq $other) 'generic reinstall preserves an existing URL'
    Change-Msi '/i' $configured
    Ensures ((Read-QaUrl) -ceq $other) 'configured reinstall does not overwrite an existing URL'
    Ensures (([Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\LyraelDesktopSetupQA','BootstrapQAMarker',$null)) -ceq $token) 'the rest of the user settings are left alone'
    Ensures ($null -eq [Microsoft.Win32.Registry]::GetValue($run,'LyraelDesktopSetupQA',$null)) 'no automatic startup is enabled without an opt-in'
    Change-Msi '/x' $configured
    Ensures ((Read-QaUrl) -ceq $other) 'uninstall of a migrated copy still preserves a manually chosen server'
    Ensures (-not (Test-Path -LiteralPath $installed)) 'no test program is left installed'
    Ensures ($actual -ceq [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\LyraelDesktop','Url',$null)) 'the live desktop configuration was not changed'
}finally{
    if(Test-Path -LiteralPath $marker){
        Write-Warning "A test package is still registered. Do not retry until the logs have been checked: $logs"
    }else{
        if((Read-QaUrl) -cin @($other,$expected)){Remove-ItemProperty -LiteralPath $qa -Name 'Url'}
        if(([Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\LyraelDesktopSetupQA','BootstrapQAMarker',$null)) -ceq $token){
            Remove-ItemProperty -LiteralPath $qa -Name 'BootstrapQAMarker'
        }
        if(-not $original -and (Test-Path -LiteralPath $qa)){
            $item=Get-Item -LiteralPath $qa
            if($item.Property.Count -eq 0 -and $item.SubKeyCount -eq 0){Remove-Item -LiteralPath $qa}
        }
    }
}
