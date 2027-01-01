param(
    [string]$Dotnet = 'dotnet',
    [string]$OutputDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\KeyboardKnob.Desktop\KeyboardKnob.Desktop.csproj'
[xml]$settings = Get-Content -LiteralPath $project -Raw
$version = [string]$settings.Project.PropertyGroup.Version
$tfm = [string]$settings.Project.PropertyGroup.TargetFramework
if ($version -notmatch '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})(?:-(preview|rc)\.([1-9][0-9]{0,4}))?$' -or !$tfm) {
    throw 'Expected X.Y.Z, X.Y.Z-preview.N, or X.Y.Z-rc.N and an explicit target framework.'
}
if ((1..3 | Where-Object { [int]$Matches[$_] -gt 65534 }) -or
    ($Matches.ContainsKey(5) -and [int]$Matches[5] -gt 32766)) { throw 'Project version is out of range.' }
$rid = 'win-x64'
$artifacts = [IO.Path]::GetFullPath($OutputDirectory)
$stage = Join-Path $artifacts ('package-' + [Guid]::NewGuid().ToString('N'))
$publish = Join-Path $stage 'publish'
$package = Join-Path $stage 'package'
$licenses = Join-Path $package 'licenses'
$archive = Join-Path $artifacts "KeyboardKnob-v$version-$rid.zip"
$stagedArchive = Join-Path $stage 'release.zip'

try {
    $null = New-Item -ItemType Directory -Force -Path $publish, $licenses
    & $Dotnet publish $project -c Release -r $rid --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $publish
    if ($LASTEXITCODE -ne 0) { throw "Publish failed: $LASTEXITCODE" }

    $projectDir = Split-Path $project -Parent
    $assets = Get-Content -LiteralPath (Join-Path $projectDir 'obj\project.assets.json') -Raw | ConvertFrom-Json
    $deps = Get-Content -LiteralPath (Join-Path $projectDir "bin\Release\$tfm\$rid\KeyboardKnob.Desktop.deps.json") -Raw | ConvertFrom-Json
    function Find-PackageFile($RelativePath, $File) {
        foreach ($base in $assets.packageFolders.PSObject.Properties.Name) {
            $candidate = Join-Path (Join-Path $base $RelativePath) $File
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
        }
        throw "Package notice not found: $RelativePath/$File"
    }
    function Copy-Notices($Name, $Files) {
        $prop = $assets.libraries.PSObject.Properties | Where-Object Name -Like "$Name/*" | Select-Object -First 1
        if (!$prop) { throw "Package not found: $Name" }
        foreach ($file in $Files) {
            Copy-Item -LiteralPath (Find-PackageFile $prop.Value.path $file) -Destination (Join-Path $licenses "$Name-$file")
        }
    }

    Copy-Notices 'Avalonia.Angle.Windows.Natives' @('LICENSE')
    Copy-Notices 'HarfBuzzSharp.NativeAssets.Win32' @('LICENSE.txt', 'THIRD-PARTY-NOTICES.txt')
    Copy-Notices 'SkiaSharp.NativeAssets.Win32' @('LICENSE.txt', 'THIRD-PARTY-NOTICES.txt')
    $runtime = $deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like "runtimepack.Microsoft.NETCore.App.Runtime.$rid/*" } | Select-Object -First 1
    if (!$runtime) { throw 'Could not identify the bundled .NET runtime.' }
    $runtimePath = $runtime.Substring('runtimepack.'.Length).ToLowerInvariant()
    foreach ($file in @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')) {
        Copy-Item -LiteralPath (Find-PackageFile $runtimePath $file) -Destination (Join-Path $licenses "dotnet-runtime-$file")
    }
    $avalonia = $assets.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'Avalonia/*' } | Select-Object -First 1
    if (!$avalonia) { throw 'Could not identify the Avalonia version.' }
    $avaloniaVersion = $avalonia.Split('/')[1]
    $upstream = [ordered]@{
        'Avalonia-LICENSE.txt' = "https://raw.githubusercontent.com/AvaloniaUI/Avalonia/$avaloniaVersion/licence.md"
        'MicroCom-LICENSE.txt' = 'https://raw.githubusercontent.com/kekekeks/MicroCom/master/LICENSE'
        'Tmds.DBus-LICENSE.txt' = 'https://raw.githubusercontent.com/tmds/Tmds.DBus/8cb04f66c330b64244e996ff68f685f27f7381a0/COPYING'
        'CsWinRT-LICENSE.txt' = 'https://raw.githubusercontent.com/microsoft/CsWinRT/master/LICENSE'
    }
    foreach ($entry in $upstream.GetEnumerator()) {
        Invoke-WebRequest -UseBasicParsing -Uri $entry.Value -OutFile (Join-Path $licenses $entry.Key)
    }

    Copy-Item -LiteralPath (Join-Path $publish 'KeyboardKnob.Desktop.exe') -Destination $package
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Knob-Diagnostics.cmd') -Destination $package
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Destination $package
    Compress-Archive -Path (Join-Path $package '*') -DestinationPath $stagedArchive
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $entries = [IO.Compression.ZipFile]::OpenRead($stagedArchive)
    try {
        if ($entries.Entries.FullName -notcontains 'KeyboardKnob.Desktop.exe' -or
            $entries.Entries.FullName -notcontains 'Knob-Diagnostics.cmd' -or
            ($entries.Entries.FullName | Where-Object { $_ -match '(?i)(^|[/\\])(data|profile\.json|language\.txt|presets\.json|theme\.json)([/\\]|$)' })) {
            throw 'Unexpected content in the portable archive.'
        }
    } finally { $entries.Dispose() }
    Move-Item -LiteralPath $stagedArchive -Destination $archive -Force
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$archive.sha256" -Value ("$hash  " + [IO.Path]::GetFileName($archive)) -Encoding ASCII
    Write-Output $archive
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
