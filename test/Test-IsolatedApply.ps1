[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CurrentHelper,
    [Parameter(Mandatory)][string]$PreviousHelper,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference='Stop'
$current=(Resolve-Path -LiteralPath $CurrentHelper).Path
$previous=(Resolve-Path -LiteralPath $PreviousHelper).Path
$root=(Resolve-Path -LiteralPath $OutputDirectory).Path
$qa=Join-Path $root ('apply-fixture-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $qa
$csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$stub=Join-Path $qa 'SyntheticTarget.cs'
@'
using System;
using System.IO;
using System.Reflection;
using System.Threading;
internal static class SyntheticTarget
{
    static int Main(string[] args){
#if CANDIDATE
        string dir=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        File.WriteAllText(Path.Combine(dir,"candidate-start.txt"),String.Join("|",args));
        Thread.Sleep(2400);
#else
        Thread.Sleep(2500);
#endif
        return 0;
    }
}
'@ | Set-Content -LiteralPath $stub -Encoding utf8
$oldStub=Join-Path $qa 'old-stub.exe'
$newStub=Join-Path $qa 'new-stub.exe'
& $csc /nologo /target:winexe /codepage:65001 "/out:$oldStub" $stub
if($LASTEXITCODE){throw 'Could not compile isolated previous target.'}
& $csc /nologo /target:winexe /codepage:65001 /define:CANDIDATE "/out:$newStub" $stub
if($LASTEXITCODE){throw 'Could not compile isolated replacement target.'}
$oldHash=(Get-FileHash -LiteralPath $oldStub -Algorithm SHA256).Hash.ToLowerInvariant()
$newHash=(Get-FileHash -LiteralPath $newStub -Algorithm SHA256).Hash.ToLowerInvariant()

function Check-Apply([string]$helperBin,[string]$label,[bool]$tray,[bool]$wrongHash){
    $sandbox=(New-Item -ItemType Directory -Path (Join-Path $qa $label)).FullName
    $stage=(New-Item -ItemType Directory -Path (Join-Path $sandbox ('malva-update-'+[Guid]::NewGuid().ToString('N')))).FullName
    $target=Join-Path $sandbox 'MalvaDesktop.exe'
    $helper=Join-Path $stage 'apply.exe'
    Copy-Item -LiteralPath $oldStub -Destination $target
    Copy-Item -LiteralPath $newStub -Destination (Join-Path $stage 'candidate.exe')
    Copy-Item -LiteralPath $helperBin -Destination $helper
    [IO.File]::WriteAllText((Join-Path $stage 'verified.sha256'),$(if($wrongHash){'0'*64}else{$newHash}),[Text.Encoding]::ASCII)
    $parent=Start-Process -FilePath $target -WindowStyle Hidden -PassThru
    $flags=@('--apply-update',$parent.Id)
    if($tray){$flags+='--tray'}
    $apply=Start-Process -FilePath $helper -ArgumentList $flags -WindowStyle Hidden -PassThru
    if(-not $apply.WaitForExit(17000)){
        Stop-Process -Id $apply.Id -ErrorAction SilentlyContinue
        throw "The isolated helper did not exit: $label"
    }
    if($wrongHash){
        if($apply.ExitCode -ne 2 -or (Get-FileHash -LiteralPath $target).Hash.ToLowerInvariant() -ne $oldHash -or
            (Test-Path -LiteralPath (Join-Path $sandbox 'candidate-start.txt'))){throw 'The fixture accepted a mismatched digest.'}
        if(-not $parent.HasExited){$null=$parent.WaitForExit(4000)}
        Write-Output 'Passed: updater rejects an invalid digest without swapping or starting the candidate.'
        return
    }
    $marker=Join-Path $sandbox 'candidate-start.txt'
    if($apply.ExitCode -ne 0 -or -not $parent.HasExited -or (Get-FileHash -LiteralPath $target).Hash.ToLowerInvariant() -ne $newHash -or
        (Get-FileHash -LiteralPath (Join-Path $stage 'previous.exe')).Hash.ToLowerInvariant() -ne $oldHash -or
        -not(Test-Path -LiteralPath $marker) -or [IO.File]::ReadAllText($marker) -ne $(if($tray){'--tray'}else{''})){
        throw "The updater did not wait, atomically replace, keep the previous binary, or pass the correct mode: $label"
    }
    Write-Output "Passed: actual $label updater waits for exit, atomically replaces and retains recovery copy; launch mode is correct."
}
Check-Apply $previous '0.1.11-normal' $false $false
Check-Apply $current 'candidate-normal' $false $false
Check-Apply $current 'candidate-tray' $true $false
Check-Apply $current 'candidate-wrong-digest' $true $true
