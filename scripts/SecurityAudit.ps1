# Run from the repository with Windows PowerShell or PowerShell on Windows.
# .\scripts\SecurityAudit.ps1 -Directory .\artifacts\release-audit
# Supply a flat folder with the published executable, portable ZIP and installer.
# Defender uses the device's existing policy, including cloud protection. This
# script never submits samples, alters security settings, or remediates files.
# https://learn.microsoft.com/en-us/defender-endpoint/command-line-arguments-microsoft-defender-antivirus
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Directory)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Test-MoneyFlowTrackedPaths {
    # Inspect paths only. Never print credential or financial file contents.
    $listing = & git -C $root -c core.quotePath=false ls-files --cached -z
    if ($LASTEXITCODE -ne 0 -or !$listing) { throw 'Unable to inventory the Git index.' }
    $paths = (($listing -join [Environment]::NewLine).Split([char]0)) | Where-Object { $_ }
    $patterns = @(
        '(^|/)(Backups?|Receipts?|Statements?|artifacts|TestResults|\.ssh|\.aws|\.gnupg)/',
        '(^|/)(\.env(\..*)?|\.netrc|\.npmrc|\.git-credentials|security\.dat.*|id_(rsa|dsa|ecdsa|ed25519)(\..*)?)$',
        '(^|/)(credentials?|secrets?|private[-_]?key|service[-_]?account)(\.[^/]*)?$',
        '(^|/)(client_secret[^/]*|google-client[^/]*|token)\.json$',
        '\.(db[0-9]*|sqlite[0-9]*|mfb|mfcloud|dpapi|snapshot|bak|mdf|ldf)([.-][^/]*)?$',
        '\.(csv|xlsx?|ods|ofx|qfx|qif|pdf|log|pfx|p12|pem|key|ppk|jks|keystore|kdbx|exe|zip|msi)$'
    )
    $blocked = @($paths | Where-Object { $_ -match ($patterns -join '|') })
    if ($blocked.Count) {
        foreach ($path in $blocked) { Write-Warning "Review tracked path $path" }
        throw "Found $($blocked.Count) tracked paths requiring review."
    }
    Write-Output "Git path check passed for $(@($paths).Count) tracked files."
}

function Get-MoneyFlowReleaseFiles {
    $artifacts = Join-Path $root 'artifacts'
    $folder = Get-Item -LiteralPath $Directory -Force
    if ($folder -isnot [IO.DirectoryInfo] -or
        !$folder.FullName.StartsWith($artifacts + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Select an existing release subfolder beneath the repository artifacts directory.'
    }
    for ($part = $folder; $part.FullName -ne $root; $part = $part.Parent) {
        if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Release folders cannot be junctions or symbolic links.'
        }
    }
    $assets = @()
    $name = '^MoneyFlow-\d+\.\d+\.\d+(?:-rc\.\d+)?-win-x64\.(zip|msi)$'
    foreach ($file in Get-ChildItem -LiteralPath $folder.FullName -Force) {
        if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.LinkType) {
            throw 'Only regular files are allowed. Use a flat, dedicated folder.'
        }
        if ($file.Name -match '^MoneyFlow(?:-\d+\.\d+\.\d+(?:-rc\.\d+)?-win-x64)?\.(exe|msi|zip)\.sha256$') { continue }
        if ($file.Length -eq 0 -or ($file.Name -ne 'MoneyFlow.exe' -and $file.Name -notmatch $name)) {
            throw 'An empty or unexpected file is present. Include only the intended release assets.'
        }
        $assets += $file
    }
    $zip = @($assets | Where-Object Extension -eq '.zip')
    if ($assets.Count -ne 3 -or $zip.Count -ne 1 -or
        $assets.Name -notcontains 'MoneyFlow.exe' -or $assets.Name -notcontains ($zip[0].BaseName + '.msi')) {
        throw 'Expected MoneyFlow.exe and one matching pair of versioned MoneyFlow ZIP and MSI files.'
    }
    return $assets
}

function Get-MoneyFlowDefenderCommand {
    $platform = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Microsoft\Windows Defender\Platform'
    if (Test-Path -LiteralPath $platform -PathType Container) {
        foreach ($version in Get-ChildItem -LiteralPath $platform -Directory | Sort-Object Name -Descending) {
            $candidate = Join-Path $version.FullName 'MpCmdRun.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
        }
    }
    $fallback = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Windows Defender\MpCmdRun.exe'
    if (Test-Path -LiteralPath $fallback -PathType Leaf) { return $fallback }
    throw 'Microsoft Defender command-line scanner is unavailable.'
}

try {
    Test-MoneyFlowTrackedPaths
    $files = @(Get-MoneyFlowReleaseFiles)
    $status = Get-MpComputerStatus
    Write-Output "Defender signatures $($status.AntivirusSignatureVersion) updated $($status.AntivirusSignatureLastUpdated)"
    if (!$status.AMServiceEnabled -or !$status.AntivirusEnabled -or !$status.AntivirusSignatureVersion) {
        throw 'Microsoft Defender Antivirus or its signatures are unavailable.'
    }
    if ($status.DefenderSignaturesOutOfDate) { Write-Warning 'Microsoft Defender reports outdated signatures.' }
    $scanner = Get-MoneyFlowDefenderCommand
    $failed = 0
    foreach ($file in $files) {
        if ($file.Extension -ne '.zip' -and (Get-Command Get-AuthenticodeSignature -ErrorAction SilentlyContinue)) {
            $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
            Write-Output "$($file.Name) Authenticode status $($signature.Status)"
        } elseif ($file.Extension -ne '.zip') {
            Write-Output "Authenticode cmdlet unavailable. Check signing status separately using the Windows SDK SignTool."
        }
        Write-Output "Scanning $($file.Name) with Microsoft Defender."
        & $scanner -Scan -ScanType 3 -File $file.FullName -DisableRemediation
        $code = $LASTEXITCODE
        if ($code -ne 0) {
            $failed++
            Write-Warning "Microsoft Defender reported a detection or scan failure for $($file.Name) with exit code $code."
        }
    }
    if ($failed) { throw "Defender did not clear $failed release files." }
    Write-Output "Microsoft Defender completed scans of all $($files.Count) assets without reported detections."
    exit 0
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
