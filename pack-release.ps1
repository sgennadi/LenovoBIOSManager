$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
[xml]$props = Get-Content -LiteralPath 'Directory.Build.props' -Raw
$version = [string]$props.Project.PropertyGroup.Version
if ($version -notmatch '^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(-(preview|rc)\.[1-9][0-9]{0,8})?$') { throw 'Invalid version' }
$root = (Get-Location).Path
$files = [ordered]@{
    'GUI/LenovoBIOSManager.exe' = 'out/GUI/LenovoBIOSManager.exe'
    'CLI/LenovoBIOSManager.Cli.exe' = 'out/CLI/LenovoBIOSManager.Cli.exe'
    'CLI/WinPE/LenovoBIOSManager.WinPE.exe' = 'out/CLI/WinPE/LenovoBIOSManager.WinPE.exe'
    'README.md' = 'README.md'
    'LICENSE' = 'LICENSE'
}
$config = 'out/CLI/WinPE/LenovoBIOSManager.WinPE.exe.config'
if (Test-Path -LiteralPath $config -PathType Leaf) { $files['CLI/WinPE/LenovoBIOSManager.WinPE.exe.config'] = $config }
$null = New-Item -ItemType Directory -Path 'out/release' -Force
$name = "LenovoBIOSManager-$version-win-x64.zip"
$zipPath = Join-Path $root "out/release/$name"
$stream = [IO.File]::Open($zipPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try {
    $archive = [IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
    try {
        foreach ($entry in $files.GetEnumerator()) {
            $source = Join-Path $root $entry.Value
            if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing $source" }
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$source,$entry.Key)
        }
    } finally { $archive.Dispose() }
} finally { $stream.Dispose() }
$sha = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
& .\out\CLI\LenovoBIOSManager.Cli.exe app-package-check $zipPath $version $sha --silent
if ($LASTEXITCODE -ne 0) { throw 'Package verification failed' }
[IO.File]::WriteAllText("$zipPath.sha256","$sha  $name"+[Environment]::NewLine)
