# Run on Windows with PowerShell. This simulates process termination only.
# All databases, binaries and archives are generated below ignored artifacts.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$token = [guid]::NewGuid().ToString('N')
$run = Join-Path $artifacts "recovery-$token"
$binary = Join-Path $run 'probe\RecoveryProbe.exe'
$project = Join-Path $root 'tools\RecoveryProbe\RecoveryProbe.csproj'

function Invoke-MoneyFlowRecoveryPhase([string]$Phase) {
    $ready = Join-Path $run "$Phase.ready"
    $log = Join-Path $run "$Phase.log"
    $errors = Join-Path $run "$Phase.error.log"
    # Retain the actual child handle. Never look up a process by name or PID.
    $child = Start-Process -FilePath $binary -WorkingDirectory $run -ArgumentList @($Phase,$token) -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError $errors
    try {
        # Windows PowerShell needs the handle cached before exit to expose
        # the exit code reliably when standard streams are redirected.
        $null = $child.Handle
        if ($Phase -eq 'verify') {
            if (!$child.WaitForExit(120000)) { throw 'Recovery verification timed out.' }
            $child.WaitForExit()
            $result = [IO.File]::ReadAllText($log).Trim()
            if ($child.ExitCode -ne 0 -or !$result.StartsWith('PASS ')) {
                throw "Recovery verification failed (exit $($child.ExitCode)). $result $([IO.File]::ReadAllText($errors))"
            }
            return $result
        }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path -LiteralPath $ready -PathType Leaf)) {
            if ($child.HasExited) { throw "Writer stopped before $Phase. $([IO.File]::ReadAllText($errors))" }
            if ($timer.Elapsed.TotalSeconds -gt 90) { throw "Writer timed out before $Phase." }
            Start-Sleep -Milliseconds 100
        }
        if ($child.HasExited) { throw "Writer unexpectedly exited at $Phase." }
        $child.Kill()
        if (!$child.WaitForExit(15000)) { throw "Writer failed to stop at $Phase." }
        if (!$child.ExitCode) { throw 'Writer exited normally instead of being interrupted.' }
        return [IO.File]::ReadAllText($ready)
    }
    finally {
        if (!$child.HasExited) {
            $child.Kill()
            if (!$child.WaitForExit(15000)) { throw 'The probe child failed to exit.' }
        }
        $child.Dispose()
    }
}

if (!(Test-Path -LiteralPath $artifacts)) { New-Item -ItemType Directory -Path $artifacts | Out-Null }
if ((Get-Item -LiteralPath $artifacts).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Use a local artifacts directory without a junction or symbolic link.'
}
New-Item -ItemType Directory -Path $run | Out-Null
try {
    dotnet build $project -c Release --artifacts-path (Join-Path $run 'build') -o (Join-Path $run 'probe') --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Recovery probe build failed.' }
    $report = @(
        Invoke-MoneyFlowRecoveryPhase 'writing'
        Invoke-MoneyFlowRecoveryPhase 'committed'
        Invoke-MoneyFlowRecoveryPhase 'verify'
    )
    $evidence = Join-Path $artifacts "recovery-$token.txt"
    $report | Set-Content -LiteralPath $evidence -Encoding UTF8
    Write-Output $report
    Write-Output "Report saved at $evidence"
}
finally {
    $folder = Get-Item -LiteralPath $run -Force
    if ($folder.Parent.FullName -ne $artifacts -or $folder.Name -ne "recovery-$token" -or
        ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ((Get-Item -LiteralPath $artifacts).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $folder.FullName -Force -Recurse -Attributes ReparsePoint)) {
        throw 'The test directory changed unexpectedly. Cleanup stopped.'
    }
    Remove-Item -LiteralPath $folder.FullName -Recurse -Force
}
