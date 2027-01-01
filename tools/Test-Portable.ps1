param(
    [Parameter(Mandatory)] [string]$Archive,
    [switch]$LaunchSmoke
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Archive
$name = [regex]::Match($file.Name, '^KeyboardKnob-v(?<version>\d+\.\d+\.\d+(?:(?:-preview|-rc)\.\d+)?)-win-x64\.zip$')
if (!$name.Success) { throw "Unexpected archive name: $($file.Name)" }
$version = $name.Groups['version'].Value
$checksum = (Get-Content -LiteralPath ($file.FullName + '.sha256') -Raw).Trim() -split '\s+', 2
if ($checksum.Count -ne 2 -or $checksum[0] -notmatch '^[a-fA-F0-9]{64}$' -or $checksum[1] -cne $file.Name) {
    throw 'The checksum file must identify the exact archive.'
}
if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ine $checksum[0]) {
    throw 'Archive SHA-256 does not match the checksum file.'
}

$required = @('KeyboardKnob.Desktop.exe', 'Knob-Diagnostics.cmd', 'LICENSE', 'THIRD-PARTY-NOTICES.md',
    'licenses/dotnet-runtime-LICENSE.TXT', 'licenses/dotnet-runtime-THIRD-PARTY-NOTICES.TXT')
$extract = Join-Path ([IO.Path]::GetTempPath()) ('keyboard-knob-portable-' + [guid]::NewGuid().ToString('N'))
$process = $null
$zip = $null
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($file.FullName)
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $zip.Entries) {
        $relative = $entry.FullName.Replace('\', '/')
        if ($relative -eq 'licenses/') { continue }
        if (!$seen.Add($relative) -or
            ($relative -notin $required -and $relative -notmatch '^licenses/[A-Za-z0-9][A-Za-z0-9._-]*(?:\.txt|-LICENSE)$')) {
            throw "Unexpected or duplicate archive entry: $relative"
        }
    }
    foreach ($relative in $required) {
        if (!$seen.Contains($relative)) { throw "Missing archive entry: $relative" }
    }
    [IO.Compression.ZipFileExtensions]::ExtractToDirectory($zip, $extract)
    $binary = Get-Item -LiteralPath (Join-Path $extract 'KeyboardKnob.Desktop.exe')
    if (($binary.VersionInfo.ProductVersion -split '\+', 2)[0] -cne $version) {
        throw "Archive version and executable product version differ: $($binary.VersionInfo.ProductVersion)"
    }
    $reader = [IO.BinaryReader]::new($binary.OpenRead())
    try {
        $null = $reader.BaseStream.Seek(0x3c, [IO.SeekOrigin]::Begin)
        $header = $reader.ReadUInt32()
        $null = $reader.BaseStream.Seek($header, [IO.SeekOrigin]::Begin)
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw 'The archived executable is not a Windows x64 PE.'
        }
    } finally { $reader.Dispose() }

    if ($LaunchSmoke) {
        if (Get-Process -Name KeyboardKnob.Desktop -ErrorAction SilentlyContinue) {
            throw 'Launch smoke requires an isolated account or runner with no existing Keyboard Knob instance.'
        }
        $process = Start-Process -FilePath $binary.FullName -WorkingDirectory $extract -ArgumentList '--background' -PassThru
        $statusPath = Join-Path $extract 'data\background-status.json'
        $deadline = [DateTime]::UtcNow.AddSeconds(25)
        $status = $null
        do {
            if ($process.HasExited) { throw "Portable executable exited early ($($process.ExitCode))." }
            if (Test-Path -LiteralPath $statusPath) {
                $status = Get-Content -LiteralPath $statusPath -Raw | ConvertFrom-Json
                if ($status.ProcessId -eq $process.Id) { break }
            }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($status.ProcessId -ne $process.Id -or $status.State -ne 'Incomplete') {
            throw "Fresh portable startup did not reach the unconfigured state: $($status.State) $($status.Detail)"
        }
        if (Test-Path -LiteralPath (Join-Path $extract 'data\profile.json')) {
            throw 'Fresh launch unexpectedly created a profile.'
        }
        $exit = [Threading.EventWaitHandle]::OpenExisting('Local\KeyboardKnob.Configurator.Exit')
        try { $null = $exit.Set() } finally { $exit.Dispose() }
        if (!$process.WaitForExit(7000) -or $process.ExitCode -ne 0) { throw 'Portable executable did not shut down cleanly.' }
        $final = Get-Content -LiteralPath $statusPath -Raw | ConvertFrom-Json
        if ($final.State -ne 'Exited' -or $final.ProcessId -ne $process.Id) { throw 'Portable shutdown status was not recorded.' }
        Write-Output 'PASS: fresh portable launch and shutdown.'
    }
    Write-Output "PASS: $($file.Name), SHA-256, archive allowlist, and x64 product version $version."
} finally {
    if ($process) {
        if (!$process.HasExited) { $process.Kill(); $null = $process.WaitForExit(7000) }
        $process.Dispose()
    }
    if ($zip) { $zip.Dispose() }
    if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
}
