[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ApplicationExe,
    [ValidatePattern('^\d{1,3}\.\d{1,3}\.\d{1,5}$')][string]$Version = '0.1.4',
    [string]$NoticesFolder,
    [string]$OutputDirectory,
    [string]$WixBin,
    [string]$VoiceRuntimeArchive,
    [string]$DefaultServerUrl = 'https://servidor.taild9ba7a.ts.net:8444/gui/',
    [switch]$IsolatedTest
)
$ErrorActionPreference = 'Stop'
# Installer version fields are USHORT build and one byte each for major/minor.
$v=[Version]::Parse($Version)
if($v.Major -gt 255 -or $v.Minor -gt 255 -or $v.Build -gt 65535){throw 'Versión fuera del intervalo de Windows Installer.'}
$app=(Resolve-Path -LiteralPath $ApplicationExe).Path
if((Split-Path -Leaf $app) -ne 'MalvaDesktop.exe'){throw 'El binario debe llamarse MalvaDesktop.exe.'}
$appVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo($app)
if($appVersion.FileMajorPart -ne $v.Major -or $appVersion.FileMinorPart -ne $v.Minor -or $appVersion.FileBuildPart -ne $v.Build -or $appVersion.FilePrivatePart -ne 0){
    throw 'La versión del binario y la del instalador no coinciden.'
}
if(-not $NoticesFolder){$NoticesFolder=Join-Path $PSScriptRoot 'dist\wv-sdk-4370'}
$license=(Resolve-Path -LiteralPath (Join-Path $NoticesFolder 'LICENSE.txt')).Path
$notice=(Resolve-Path -LiteralPath (Join-Path $NoticesFolder 'NOTICE.txt')).Path
if(-not $OutputDirectory){$OutputDirectory=Join-Path $PSScriptRoot 'dist'}
$null=New-Item -ItemType Directory -Force -Path $OutputDirectory
$output=(Resolve-Path -LiteralPath $OutputDirectory).Path
if(-not $WixBin){
    # Pinned official WiX 3.14.1 release, unpacked locally, never installed on the computer.
    $cache=Join-Path $PSScriptRoot 'dist\tools'
    $null=New-Item -ItemType Directory -Force -Path $cache
    $zip=Join-Path $cache 'wix314-binaries.zip'
    $WixBin=Join-Path $cache 'wix314'
    $wixHash='6AC824E1642D6F7277D0ED7EA09411A508F6116BA6FAE0AA5F2C7DAA2FF43D31'
    if(-not (Test-Path -LiteralPath $zip)){
        $tmpZip=Join-Path $cache ("wix-"+[guid]::NewGuid().ToString('N')+'.zip')
        try {
            Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/wixtoolset/wix3/releases/download/wix3141rtm/wix314-binaries.zip' -OutFile $tmpZip
            if((Get-FileHash -LiteralPath $tmpZip -Algorithm SHA256).Hash -ne $wixHash){throw 'No coincide la huella de WiX.'}
            Move-Item -LiteralPath $tmpZip -Destination $zip
        }finally{if(Test-Path -LiteralPath $tmpZip -PathType Leaf){Remove-Item -LiteralPath $tmpZip}}
    }
    if((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $wixHash){throw 'No coincide la huella de WiX.'}
    Expand-Archive -LiteralPath $zip -DestinationPath $WixBin -Force
}
$candle=(Resolve-Path -LiteralPath (Join-Path $WixBin 'candle.exe')).Path
$light=(Resolve-Path -LiteralPath (Join-Path $WixBin 'light.exe')).Path
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$stage=Join-Path $output ("installer-build-"+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $stage
$helper=Join-Path $stage 'MalvaStartup.exe'
$defines=@()
if($IsolatedTest){$defines += '/define:SETUP_QA'}
& $compiler /nologo /target:winexe /r:System.Drawing.dll /codepage:65001 /optimize+ "/out:$helper" @defines (Join-Path $PSScriptRoot 'installer\LyraelStartup.cs') (Join-Path $PSScriptRoot 'WindowsBrandIcon.cs') (Join-Path $PSScriptRoot 'ManagedVoiceStore.cs')
if($LASTEXITCODE -ne 0){throw 'No se pudo compilar el asistente de inicio del MSI.'}
$all=@{
    ProductName='Malva'; ProgramFolder='Malva'; RegistryMarker='LyraelDesktop'; RunValue='LyraelDesktop';
    UpgradeCode='57bb8f23-e480-4c79-8f31-ce868966dafd';
    ProgramGuid='d98ad95a-6c8e-4e16-bd97-3110ab792643'; StartupGuid='f5099e50-8db7-4759-a011-6d8918653157';
    NoticeGuid='62c8eb17-f468-475a-801f-5a65c00a7b83'; MarkerGuid='8bf9f42b-b74c-4261-b456-541744329f52';
    VoiceGuid='83cfa484-c470-4d9d-9ccc-d404c438c237';
    ShortcutGuid='54b34da7-fdb8-4645-81e9-e4bf43379368'; InitialServerGuid='46da3571-63ec-4096-8ec6-1f3a5bd7c720'
}
if($IsolatedTest){
    $all.ProductName='Malva (prueba de instalador)'
    $all.ProgramFolder='Malva-Setup-QA'
    $all.RegistryMarker='LyraelDesktopSetupQA'
    $all.RunValue='LyraelDesktopSetupQA'
    $all.UpgradeCode='9718b09d-abdb-42b9-b329-9cb32d2c821d'
    $all.ProgramGuid='1921432d-a65f-479a-81a7-b52d9b21a58d'
    $all.StartupGuid='da408715-4840-41f9-abf2-4edeba341e39'
    $all.NoticeGuid='211e2c47-2abc-4875-ac61-def7ef372276'
    $all.MarkerGuid='a1ab75c6-40ba-44a7-968d-560122908256'
    $all.VoiceGuid='5b413361-bd9d-4c33-813b-3054223f627a'
    $all.ShortcutGuid='c024af79-c844-4b6c-a99b-fa5b33db02b9'
    $all.InitialServerGuid='04cfc2b7-952e-4be4-a6c7-3ca31c0d57cd'
}
if ($DefaultServerUrl -ne 'not-configured') {
    $candidate = $null
    if ($DefaultServerUrl -cnotmatch '^https://[a-z0-9][a-z0-9.-]*\.ts\.net(?::[0-9]{1,5})?/gui/$' -or
        -not [Uri]::TryCreate($DefaultServerUrl,[UriKind]::Absolute,[ref]$candidate) -or
        $candidate.HostNameType -ne [UriHostNameType]::Dns -or $candidate.Port -lt 1 -or $candidate.Port -gt 65535) {
        throw 'Use an HTTPS .ts.net server URL ending in /gui/, or not-configured.'
    }
}
$all.DefaultServerUrl=$DefaultServerUrl
$all.Version=$v.ToString(3)
$all.NextFileVersion=$v.ToString(3)+'.1'
$all.ApplicationExe=$app
$all.StartupToolExe=$helper
$all.License=$license
$all.Notice=$notice
$all.VoiceSources=(Join-Path $PSScriptRoot 'voice')
$all.EmbedPrivateVoiceRuntime='0'
$all.VoiceRuntime=''
if($VoiceRuntimeArchive){
    if(!$IsolatedTest){throw 'Solo el MSI aislado puede empaquetar el runtime de ensayo.'}
    $all.VoiceRuntime=(Resolve-Path -LiteralPath $VoiceRuntimeArchive).Path
    if((Get-FileHash -LiteralPath $all.VoiceRuntime).Hash -cne 'DCE409744B088F94C6E37BA41F8100C384C27E029E843237364C602D30D475E5'){
        throw 'El runtime Python de voz no coincide con la referencia.'
    }
    $all.EmbedPrivateVoiceRuntime='1'
}
$wixArgs=@(foreach($k in $all.Keys){"-d$k="+$all[$k]})
$obj=Join-Path $stage 'Setup.wixobj'
& $candle -nologo -arch x86 @wixArgs -out $obj (Join-Path $PSScriptRoot 'installer\Lyrael.wxs')
if($LASTEXITCODE -ne 0){throw 'WiX no pudo compilar la definición del MSI.'}
$name=if($IsolatedTest){"Malva-Setup-QA-$($v.ToString(3)).msi"}else{"Malva-Setup-$($v.ToString(3)).msi"}
$msi=Join-Path $output $name
& $light -nologo -ext (Join-Path $WixBin 'WixUIExtension.dll') -cultures:es-es -out $msi $obj
if($LASTEXITCODE -ne 0){throw 'WiX no pudo enlazar el MSI.'}
Write-Output $msi
