param(
    [Parameter(Mandatory)] [string]$PreviousArchive,
    [Parameter(Mandatory)] [string]$CandidateArchive,
    [string]$Dotnet = 'dotnet',
    [string]$ProfileSource,
    [string]$RestoreRunningPreview
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$smoke = Join-Path $repo 'tests\KeyboardKnob.Smoke\KeyboardKnob.Smoke.csproj'
$settings = @('profile.json', 'presets.json', 'theme.json', 'language.txt')
$versioned = @('profile.json', 'presets.json', 'theme.json')
$root = Join-Path ([IO.Path]::GetTempPath()) ('keyboard-knob-upgrade-' + [guid]::NewGuid().ToString('N'))
$old = Join-Path $root 'old'
$candidate = Join-Path $root 'candidate'
$baseline = Join-Path $root 'baseline'
$runningPreview = $null
$restorePreview = $false
$previewVisible = $false
$children = [Collections.Generic.List[Diagnostics.Process]]::new()

function Copy-Settings([string]$from, [string]$to) {
    $null = New-Item -ItemType Directory -Force -Path $to
    foreach ($name in $settings) {
        $file = Join-Path $from $name
        if (Test-Path -LiteralPath $file -PathType Leaf) { Copy-Item -LiteralPath $file -Destination $to }
    }
}

function Get-SettingsHashes([string]$folder) {
    $hashes = @{}
    foreach ($name in $settings) {
        $file = Join-Path $folder $name
        if (Test-Path -LiteralPath $file -PathType Leaf) { $hashes[$name] = (Get-FileHash -LiteralPath $file).Hash }
    }
    return $hashes
}

function Assert-Unchanged([hashtable]$expected, [string]$folder, [string]$context) {
    $actual = Get-SettingsHashes $folder
    if ($expected.Count -ne $actual.Count) { throw "$context changed the settings file set." }
    foreach ($name in $expected.Keys) {
        if ($actual[$name] -cne $expected[$name]) { throw "$context changed $name." }
    }
}

function Start-TestCopy([string]$folder, [bool]$background) {
    $exe = Join-Path $folder 'KeyboardKnob.Desktop.exe'
    $options = @{ FilePath = $exe; WorkingDirectory = $folder; PassThru = $true }
    if ($background) { $options.ArgumentList = '--background' }
    $child = Start-Process @options
    $children.Add($child)
    return $child
}

function Wait-Ready($process, [string]$folder) {
    $statusPath = Join-Path $folder 'data\background-status.json'
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if ($process.HasExited) { throw "Test process exited early: PID $($process.Id), code $($process.ExitCode)." }
        if (Test-Path -LiteralPath $statusPath) {
            $status = Get-Content -LiteralPath $statusPath -Raw | ConvertFrom-Json
            if ($status.ProcessId -eq $process.Id) {
                if ($status.State -notin @('Active', 'ActiveConsumer', 'ActiveVideo', 'ActiveConsumerVideo')) {
                    throw "Test profile did not become active: $($status.State)."
                }
                return
            }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Test process did not load the profile: PID $($process.Id)."
}

function Stop-Gracefully($process, [bool]$checkExitCode = $true) {
    if ($process.HasExited) { return }
    $exit = [Threading.EventWaitHandle]::OpenExisting('Local\KeyboardKnob.Configurator.Exit')
    try { $null = $exit.Set() } finally { $exit.Dispose() }
    if (!$process.WaitForExit(7000) -or ($checkExitCode -and $process.ExitCode -ne 0)) {
        throw 'Keyboard Knob did not exit cleanly.'
    }
}

try {
    & (Join-Path $PSScriptRoot 'Test-Portable.ps1') -Archive $PreviousArchive
    & (Join-Path $PSScriptRoot 'Test-Portable.ps1') -Archive $CandidateArchive
    & $Dotnet build $smoke -c Release
    if ($LASTEXITCODE -ne 0) { throw "Fixture runner build failed: $LASTEXITCODE" }
    $null = New-Item -ItemType Directory -Force -Path $baseline
    Expand-Archive -LiteralPath $PreviousArchive -DestinationPath $old
    Expand-Archive -LiteralPath $CandidateArchive -DestinationPath $candidate

    if ($ProfileSource) {
        $sourceHashes = Get-SettingsHashes $ProfileSource
        if (!$sourceHashes.ContainsKey('profile.json')) { throw 'The supplied settings folder does not contain a profile.' }
        Copy-Settings $ProfileSource $baseline
    } else {
        @'
{"Target":{"ProcessName":"Spotify","Label":"Spotify"},"Signals":{"Press":{"VirtualKey":133,"ScanCode":0,"Extended":0,"Device":""},"Counterclockwise":{"VirtualKey":134,"ScanCode":0,"Extended":0,"Device":""},"Clockwise":{"VirtualKey":135,"ScanCode":0,"Extended":0,"Device":""}},"Actions":{"SinglePress":{"Kind":1},"DoublePress":{"Kind":2},"LongPress":{"Kind":3},"TurnLeft":{"Kind":5},"TurnRight":{"Kind":4}}}
'@ | Set-Content -LiteralPath (Join-Path $baseline 'profile.json') -Encoding Ascii
    }
    if (!(Test-Path -LiteralPath (Join-Path $baseline 'presets.json'))) {
        '[{"Id":"c0c6220d-a3e0-47b6-a277-5231ae10e8be","Name":"Upgrade fixture","Actions":{"SinglePress":{"Kind":1},"LongPress":{"Kind":3}}}]' |
            Set-Content -LiteralPath (Join-Path $baseline 'presets.json') -Encoding Ascii
    }
    if (!(Test-Path -LiteralPath (Join-Path $baseline 'theme.json'))) {
        '{"Theme":4,"Accent":"#A63469","Font":1}' | Set-Content -LiteralPath (Join-Path $baseline 'theme.json') -Encoding Ascii
    }
    if (!(Test-Path -LiteralPath (Join-Path $baseline 'language.txt'))) {
        'ru' | Set-Content -LiteralPath (Join-Path $baseline 'language.txt') -Encoding Ascii
    }
    Copy-Settings $baseline (Join-Path $old 'data')
    Copy-Settings $baseline (Join-Path $candidate 'data')
    $baselineHashes = Get-SettingsHashes $baseline
    $null = New-Item -Path (Join-Path $candidate 'upgrade-fixture.marker') -ItemType File

    $existing = @(Get-Process -Name KeyboardKnob.Desktop -ErrorAction SilentlyContinue)
    if ($existing.Count -gt 0) {
        if (!$RestoreRunningPreview -or $existing.Count -ne 1 -or
            $existing[0].Path -ine [IO.Path]::GetFullPath($RestoreRunningPreview)) {
            throw 'Unexpected live app. No running instance was changed.'
        }
        $runningPreview = $existing[0]
        $previewVisible = $runningPreview.MainWindowHandle -ne 0
        $restorePreview = $true
        Stop-Gracefully $runningPreview $false
    }

    $oldProcess = Start-TestCopy $old $true
    Wait-Ready $oldProcess $old
    $candidateProcess = Start-TestCopy $candidate $false
    if (!$oldProcess.WaitForExit(9000) -or $oldProcess.ExitCode -ne 0) { throw 'Candidate did not replace the old tray process.' }
    Wait-Ready $candidateProcess $candidate
    Assert-Unchanged $baselineHashes (Join-Path $candidate 'data') 'Candidate startup'
    Write-Output 'PASS: v0.4.4 handed off the tray to the candidate and startup preserved the settings bytes.'
    Stop-Gracefully $candidateProcess

    & $Dotnet run --project $smoke -c Release --no-build -- --roundtrip-upgrade-fixture $candidate
    if ($LASTEXITCODE -ne 0) { throw "Could not round-trip the candidate settings: $LASTEXITCODE" }
    foreach ($name in $versioned) {
        $backup = Join-Path $candidate "data\$name.bak"
        if ((Get-FileHash -LiteralPath $backup).Hash -cne $baselineHashes[$name]) { throw "Candidate did not preserve the previous $name in its backup." }
    }
    $candidateHashes = Get-SettingsHashes (Join-Path $candidate 'data')

    Copy-Item -LiteralPath (Join-Path $old 'KeyboardKnob.Desktop.exe') -Destination (Join-Path $candidate 'KeyboardKnob.Desktop.exe') -Force
    $rollback = Start-TestCopy $candidate $true
    Wait-Ready $rollback $candidate
    Assert-Unchanged $candidateHashes (Join-Path $candidate 'data') 'Rollback startup'
    Stop-Gracefully $rollback
    if ($ProfileSource) { Assert-Unchanged $sourceHashes $ProfileSource 'Source directory' }
    Write-Output 'PASS: the real v0.4.4 executable loaded candidate-written settings after rollback; source files were not edited.'
} finally {
    foreach ($child in $children) {
        if (!$child.HasExited) {
            try { Stop-Gracefully $child }
            catch { if (!$child.HasExited) { $child.Kill(); $null = $child.WaitForExit(7000) } }
        }
        $child.Dispose()
    }
    if ($restorePreview -and $runningPreview.HasExited) {
        $command = '"' + $RestoreRunningPreview + '"' + $(if (!$previewVisible) { ' --background' } else { '' })
        $resume = Invoke-CimMethod Win32_Process -MethodName Create -Arguments @{
            CommandLine = $command
            CurrentDirectory = Split-Path -Parent $RestoreRunningPreview
        }
        if ($resume.ReturnValue -ne 0) { Write-Warning "Could not restart the previous preview: $($resume.ReturnValue)." }
        else { Write-Output "Restored the original preview (PID $($resume.ProcessId))." }
    }
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
