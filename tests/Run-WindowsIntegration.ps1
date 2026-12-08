param([switch]$SystemTaskFixture,[switch]$SmbFixture,[switch]$ClientAclFixture)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Join-Path ([IO.Path]::GetTempPath()) ('LenovoBIOSManager-Integration-' + [guid]::NewGuid().ToString('N'))
$source = Join-Path $root 'source'
New-Item -ItemType Directory -Path $source -ErrorAction Stop | Out-Null
try {
    Set-Content -LiteralPath (Join-Path $source 'fixture.txt') -Value 'Disposable nonbootable WIM fixture.'
    $wim = Join-Path $root 'fixture.wim'
    $dism = Join-Path $env:SystemRoot 'System32\dism.exe'
    & $dism /Capture-Image "/ImageFile:$wim" "/CaptureDir:$source" /Name:IntegrationFixture /Compress:fast /CheckIntegrity /Quiet
    if ($LASTEXITCODE -ne 0) { throw "DISM fixture capture failed: $LASTEXITCODE" }
    $fixtureArgs = @($wim)
    if ($SystemTaskFixture) {
        if ($env:GITHUB_ACTIONS -ne 'true') { throw 'SYSTEM task fixture is restricted to CI.' }
        $fixtureArgs += '--system-task-fixture'
    }
    if ($SmbFixture) {
        if ($env:GITHUB_ACTIONS -ne 'true') { throw 'SMB fixture is restricted to the disposable CI runner.' }
        $fixtureArgs += '--smb-fixture'
    }
    if ($ClientAclFixture) {
        if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Client ACL fixture is restricted to the disposable CI runner.' }
        $fixtureArgs += '--client-acl-fixture'
    }
    & dotnet run --project (Join-Path $PSScriptRoot 'Windows.Integration\Windows.Integration.csproj') -c Release -- @fixtureArgs
    if ($LASTEXITCODE -ne 0) { throw "Windows integration failed: $LASTEXITCODE" }
} finally {
    $log = Join-Path $root 'BcdIntegration.log'
    if (Test-Path -LiteralPath $log) {
        Write-Host 'Offline BCD command log:'
        Get-Content -LiteralPath $log
    }
    Remove-Item -LiteralPath $root -Recurse -Force
}
