[CmdletBinding()]
param(
    [ValidatePattern('^\d{1,5}\.\d{1,5}\.\d{1,5}$')]
    [string]$Version = '0.1.4',
    [string]$OutputDirectory,
    [switch]$BuildOnly,
    [switch]$RunDesktopChecks,
    [switch]$AllowLocalLink,
    [switch]$IsolatedUpdateTest
)
$ErrorActionPreference = 'Stop'
if($IsolatedUpdateTest -and -not $BuildOnly){throw 'Isolated updater builds must use -BuildOnly.'}
$defines=@()
if($IsolatedUpdateTest){$defines += '/define:SETUP_QA'}
if (-not $OutputDirectory) {
    $OutputDirectory = if ($BuildOnly) { Join-Path $PSScriptRoot 'dist' } else { Join-Path $env:LOCALAPPDATA 'LyraelDesktop' }
}
$null = New-Item -ItemType Directory -Force -Path $OutputDirectory
$output = (Resolve-Path -LiteralPath $OutputDirectory).Path
$exe = Join-Path $output 'MalvaDesktop.exe'
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Falta el compilador de .NET Framework.' }
# ABI and Microsoft licensing stay with the single-file build.
$packageVersion = '1.0.4370.26'
$packageHash = '1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4'
$sdk = Join-Path $PSScriptRoot 'dist\wv-sdk-4370'
$null = New-Item -ItemType Directory -Force -Path $sdk
$sdkZip = Join-Path $sdk 'sdk.zip'
if (-not (Test-Path -LiteralPath $sdkZip -PathType Leaf)) {
    $packageUri = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$packageVersion/microsoft.web.webview2.$packageVersion.nupkg"
    Invoke-WebRequest -Uri $packageUri -OutFile $sdkZip -TimeoutSec 60
}
if ((Get-FileHash -LiteralPath $sdkZip -Algorithm SHA256).Hash -ne $packageHash) { throw 'SDK WebView2: huella de NuGet incorrecta.' }
Expand-Archive -LiteralPath $sdkZip -DestinationPath $sdk -Force
$wvNames = @('Microsoft.Web.WebView2.Core', 'Microsoft.Web.WebView2.WinForms')
$references = @()
$resources = @()
foreach ($m in $wvNames) {
    $dll = Join-Path $sdk "lib\net462\$m.dll"
    $references += "/r:$dll"
    $resources += "/resource:$dll,Lyrael.$m.dll"
}
foreach ($arch in @('x86','x64','arm64')) {
    $dll = Join-Path $sdk "runtimes\win-$arch\native\WebView2Loader.dll"
    $resources += "/resource:$dll,Lyrael.$arch.WebView2Loader.dll"
}
foreach($document in @('LICENSE.txt','NOTICE.txt')){
    $license = Join-Path $sdk $document
    $resources += "/resource:$license,Lyrael.WebView2.$document"
}
$sources = @('LyraelDesktop.cs','LyraelUpdate.cs','MsiDesktopUpdate.cs','LyraelChatWindow.cs','WindowPlacement.cs','EmbeddedBrowser.cs','WindowsBrandIcon.cs','DesktopBridge.cs','DesktopTrayMenu.cs','DesktopSettingsDialog.cs','ChatNotification.cs','ServerReachability.cs','LocalActionConsent.cs','ManagedVoiceBridge.cs','ManagedVoiceStore.cs') | ForEach-Object {Join-Path $PSScriptRoot $_}
$references += '/r:System.IO.Compression.FileSystem.dll'
$manifest = Join-Path $PSScriptRoot 'MalvaDesktop.manifest'
$tmp = Join-Path $output ("MalvaDesktop-version-" + [Guid]::NewGuid().ToString('N') + '.cs')
try {
    [IO.File]::WriteAllText($tmp, ('[assembly: System.Reflection.AssemblyVersion("' + $Version + '.0")][assembly: System.Reflection.AssemblyFileVersion("' + $Version + '.0")]'))
    & $compiler /nologo /target:winexe "/win32manifest:$manifest" /codepage:65001 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll "/out:$exe" @defines @references @resources @sources $tmp
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo compilar Malva Desktop.' }
    $test = Start-Process -FilePath $exe -ArgumentList '--self-test' -WindowStyle Hidden -PassThru -Wait
    if ($test.ExitCode -ne 0) { throw 'Malva Desktop no superó su comprobación de inicio.' }
    if($RunDesktopChecks){
        if(-not $BuildOnly){throw 'Las pruebas de escritorio requieren -BuildOnly.'}
        $qaExe = Join-Path $output 'desktop-qa.exe'
        $qaProfile = Join-Path $output ("qa-profile-"+[Guid]::NewGuid().ToString('N'))
        $null = New-Item -ItemType Directory -Path $qaProfile
        & $compiler /nologo /target:exe "/win32manifest:$manifest" /main:DesktopIntegrationTest /r:Microsoft.CSharp.dll /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll "/out:$qaExe" @defines @references @resources @sources $tmp (Join-Path $PSScriptRoot 'test\DesktopIntegrationTest.cs') (Join-Path $PSScriptRoot 'test\DesktopRestartTest.cs') (Join-Path $PSScriptRoot 'test\DesktopDpiTest.cs')
        if($LASTEXITCODE -ne 0){throw 'No se pudo compilar el ensayo.'}
        $sock=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $sock.Start()
        try{$port=$sock.LocalEndpoint.Port}finally{$sock.Stop()}
        & $qaExe "http://127.0.0.1:$port/" $qaProfile
        if($LASTEXITCODE -ne 0){throw 'La prueba de WebView2 y la ventana no ha pasado.'}
    }
} finally {
    if (Test-Path -LiteralPath $tmp -PathType Leaf) { Remove-Item -LiteralPath $tmp }
}
if ($BuildOnly -and $AllowLocalLink) { throw '-AllowLocalLink solo se admite al instalar.' }
if ($AllowLocalLink) {
    $scheme = 'HKCU:\Software\Classes\lyrael-local'
    New-Item -Path $scheme -Force | Out-Null
    Set-Item -LiteralPath $scheme -Value 'URL:Acciones locales de Malva'
    New-ItemProperty -LiteralPath $scheme -Name 'URL Protocol' -Value '' -PropertyType String -Force | Out-Null
    $command = Join-Path $scheme 'shell\open\command'
    New-Item -Path $command -Force | Out-Null
    Set-Item -LiteralPath $command -Value ('"' + $exe + '" "%1"')
}
Write-Output $exe

