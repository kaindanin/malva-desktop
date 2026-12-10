[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FirstMsi,
    [Parameter(Mandatory)][string]$UpgradeMsi,
    [Parameter(Mandatory)][string]$SameVersionMsi,
    [Parameter(Mandatory)][string]$NewerExe
)
$ErrorActionPreference='Stop'
$FirstMsi=(Resolve-Path -LiteralPath $FirstMsi).Path
$UpgradeMsi=(Resolve-Path -LiteralPath $UpgradeMsi).Path
$SameVersionMsi=(Resolve-Path -LiteralPath $SameVersionMsi).Path
$NewerExe=(Resolve-Path -LiteralPath $NewerExe).Path
if(([Diagnostics.FileVersionInfo]::GetVersionInfo($NewerExe)).FileVersion -ne '0.1.3.0'){throw 'Se esperaba un binario inerte de versión 0.1.3.'}
if((Split-Path -Leaf $FirstMsi) -notmatch '^Lyrael-Setup-QA-[0-9.]+\.msi$' -or
   (Split-Path -Leaf $UpgradeMsi) -notmatch '^Lyrael-Setup-QA-[0-9.]+\.msi$' -or
   (Split-Path -Leaf $SameVersionMsi) -notmatch '^Lyrael-Setup-QA-[0-9.]+\.msi$'){throw 'Solo se aceptan los MSI de prueba aislados.'}
$installed=Join-Path $env:LOCALAPPDATA 'Programs\Lyrael-Setup-QA'
$exe=Join-Path $installed 'LyraelDesktop.exe'
$menu=Join-Path ([Environment]::GetFolderPath('Programs')) 'Lyrael-Setup-QA'
$reg='HKCU:\Software\LyraelDesktopSetupQA'
$installedMarker=Join-Path $reg 'Installer'
$run='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName='LyraelDesktopSetupQA'
$expectedRun='"'+$exe+'" --tray'
$token=[Guid]::NewGuid().ToString('N')
$work=Join-Path (Split-Path -Parent $FirstMsi) ('msi-qa-'+$token)
$profile=Join-Path $work 'simulated-private-profile'
$null=New-Item -ItemType Directory -Force -Path $profile
$sentinel=Join-Path $profile 'session.test'
[IO.File]::WriteAllText($sentinel,$token)
$msiexec=Join-Path $env:SystemRoot 'System32\msiexec.exe'
$logNumber=0
function Assert([bool]$ok,[string]$title){if(-not $ok){throw "Falló: $title"}; Write-Host "OK: $title"}
function Invoke-Installer([string]$mode,[string]$msi,[string[]]$properties,[int]$expect=0){
    $script:logNumber+=1
    $log=Join-Path $work ("msi-$logNumber.log")
    $arguments=@($mode,('"'+$msi+'"'),'/qn','/norestart','/l*v',('"'+$log+'"'))+$properties
    $f=Start-Process -FilePath $msiexec -ArgumentList $arguments -WindowStyle Hidden -PassThru
    if(-not $f.WaitForExit(60000)){throw "Windows Installer no terminó: $log"}
    if($f.ExitCode -ne $expect){throw "Windows Installer devolvió $($f.ExitCode), se esperaba $expect. Registro: $log"}
}
function Test-State {
    Assert (([IO.File]::ReadAllText($sentinel) -eq $token) -and ((Get-ItemPropertyValue -Path $reg -Name 'FakePreference') -eq $token)) 'conserva datos y preferencias de la cuenta'
}
function Get-Startup {
    [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run', $runName, $null)
}
if((Test-Path -LiteralPath $installed) -or (Test-Path -LiteralPath $reg) -or (Get-Startup)){
    throw 'Hay un estado de QA anterior. No se toca hasta identificarlo.'
}
$null=New-Item -Path $reg
New-ItemProperty -LiteralPath $reg -Name 'FakePreference' -Value $token -PropertyType String | Out-Null
try{
    Invoke-Installer '/i' $FirstMsi @()
    Assert (Test-Path -LiteralPath $exe -PathType Leaf) 'instalación del binario en LocalAppData\Programs'
    Assert (Test-Path -LiteralPath $installedMarker) 'marcadores de instalación solo en HKCU'
    Assert (-not (Get-Startup)) 'instalación limpia sin arranque automático'
    Assert (-not (Test-Path -LiteralPath $menu)) 'instalación limpia sin acceso si no se solicita'
    Invoke-Installer '/x' $FirstMsi @()
    Assert (-not (Test-Path -LiteralPath $installed)) 'desinstala archivos de programa'
    Test-State

    Invoke-Installer '/i' $FirstMsi @('STARTMENUOPTIN=1','AUTOSTARTOPTIN=1')
    Assert ((Get-Startup) -eq $expectedRun) 'respeta la elección de arrancar al iniciar sesión'
    $links=@(Get-ChildItem -LiteralPath $menu -Filter '*.lnk' -File)
    Assert ($links.Count -eq 1) 'crea un solo acceso al menú Inicio, si se solicita'
    $shell=New-Object -ComObject WScript.Shell
    $link=$shell.CreateShortcut($links[0].FullName)
    Assert ($link.TargetPath -eq $exe) 'el acceso ejecuta el cliente instalado, sin pasar por la web'
    Test-State

    # Simulate the app's tray toggle under the isolated QA value. Updating must not re-enable it.
    Remove-ItemProperty -LiteralPath $run -Name $runName
    Invoke-Installer '/i' $UpgradeMsi @()
    Assert (-not (Get-Startup)) 'la actualización no reactiva una preferencia desmarcada'
    Assert (Test-Path -LiteralPath $links[0].FullName -PathType Leaf) 'la actualización mantiene el acceso elegido'
    Assert ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -eq '0.1.2.0') 'la actualización cambia el binario'
    Test-State
    # Simulate opt-in from a tray app even if not selected in the update wizard.
    New-ItemProperty -LiteralPath $run -Name $runName -Value $expectedRun -PropertyType String | Out-Null
    $stage=Join-Path $installed ('lyrael-update-'+[Guid]::NewGuid().ToString('N'))
    $null=New-Item -ItemType Directory -Path $stage
    $ownedBackup=Join-Path $stage 'previous.exe'
    [IO.File]::WriteAllText($ownedBackup,'synthetic-binary-backup')
    Invoke-Installer '/x' $UpgradeMsi @()
    Assert (-not (Test-Path -LiteralPath $stage)) 'desinstala archivos administrados del actualizador'
    Assert (-not (Get-Startup)) 'desinstalar elimina únicamente el inicio que pertenece al cliente'
    Assert (-not (Test-Path -LiteralPath $menu)) 'desinstalar quita el acceso propio'
    Test-State

    Invoke-Installer '/i' $FirstMsi @()
    Copy-Item -LiteralPath $NewerExe -Destination $exe -Force
    Invoke-Installer '/i' $UpgradeMsi @() 1603
    Assert ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -eq '0.1.3.0') 'el MSI no degrada un cliente actualizado desde la app'
    Test-State
    Invoke-Installer '/x' $FirstMsi @()
    Invoke-Installer '/i' $FirstMsi @()
    Invoke-Installer '/i' $SameVersionMsi @()
    Invoke-Installer '/x' $FirstMsi @() 1605
    Assert (Test-Path -LiteralPath $installedMarker) 'recompilar la misma versión no genera una segunda instalación'
    Test-State
    $unrelated='"C:\Windows\notepad.exe"'
    New-ItemProperty -LiteralPath $run -Name $runName -Value $unrelated -PropertyType String | Out-Null
    Invoke-Installer '/x' $SameVersionMsi @()
    Assert ((Get-Startup) -eq $unrelated) 'no elimina un arranque que no pertenece a la ruta instalada'
    Test-State
}finally{
    if(Test-Path -LiteralPath $installedMarker){
        Write-Warning "Quedó una instalación de prueba. Examina los registros en $work antes de reintentar."
    }else{
        if(Get-Startup){Remove-ItemProperty -LiteralPath $run -Name $runName}
        if(Test-Path -LiteralPath $reg){Remove-ItemProperty -LiteralPath $reg -Name 'FakePreference' -ErrorAction SilentlyContinue; Remove-Item -LiteralPath $reg}
    }
}
Write-Output "Logs: $work"
