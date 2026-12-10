[CmdletBinding()]
param(
    [ValidatePattern('^\d{1,5}\.\d{1,5}\.\d{1,5}$')]
    [string]$Version = '0.1.0',
    [string]$OutputDirectory,
    [switch]$BuildOnly,
    [switch]$AllowLocalLink
)
$ErrorActionPreference = 'Stop'
if (-not $OutputDirectory) {
    $OutputDirectory = if ($BuildOnly) { Join-Path $PSScriptRoot 'dist' } else { Join-Path $env:LOCALAPPDATA 'LyraelDesktop' }
}
$null = New-Item -ItemType Directory -Force -Path $OutputDirectory
$output = (Resolve-Path -LiteralPath $OutputDirectory).Path
$exe = Join-Path $output 'LyraelDesktop.exe'
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Falta el compilador de .NET Framework.' }
$tmp = Join-Path $output ("LyraelDesktop-version-" + [Guid]::NewGuid().ToString('N') + '.cs')
try {
    [IO.File]::WriteAllText($tmp, ('[assembly: System.Reflection.AssemblyVersion("' + $Version + '.0")][assembly: System.Reflection.AssemblyFileVersion("' + $Version + '.0")]'))
    & $compiler /nologo /target:winexe /codepage:65001 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll "/out:$exe" (Join-Path $PSScriptRoot 'LyraelDesktop.cs') (Join-Path $PSScriptRoot 'LyraelUpdate.cs') $tmp
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo compilar Lyrael Desktop.' }
    $test = Start-Process -FilePath $exe -ArgumentList '--self-test' -WindowStyle Hidden -PassThru -Wait
    if ($test.ExitCode -ne 0) { throw 'Lyrael Desktop no superó su comprobación de inicio.' }
} finally {
    if (Test-Path -LiteralPath $tmp -PathType Leaf) { Remove-Item -LiteralPath $tmp }
}
if ($BuildOnly -and $AllowLocalLink) { throw '-AllowLocalLink solo se admite al instalar.' }
if ($AllowLocalLink) {
    $scheme = 'HKCU:\Software\Classes\lyrael-local'
    New-Item -Path $scheme -Force | Out-Null
    Set-Item -LiteralPath $scheme -Value 'URL:Acciones locales de Lyrael'
    New-ItemProperty -LiteralPath $scheme -Name 'URL Protocol' -Value '' -PropertyType String -Force | Out-Null
    $command = Join-Path $scheme 'shell\open\command'
    New-Item -Path $command -Force | Out-Null
    Set-Item -LiteralPath $command -Value ('"' + $exe + '" "%1"')
}
Write-Output $exe

