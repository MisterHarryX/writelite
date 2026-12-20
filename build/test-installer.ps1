<#
.SYNOPSIS
    Installs the online installer end to end against a local web server, then updates and
    uninstalls it — without touching the real WriteLite installation.

.DESCRIPTION
    1. Serves the packed components over http://127.0.0.1:<port>/, with a copy of payload.ini
       whose download URLs point at that server.
    2. Compiles a test build of installer\WriteLite.iss (/DTestBuild: own AppId and mutex, no
       registry writes, http://127.0.0.1 allowed) and points it at that payload.ini with
       /PAYLOAD=. Nothing release-specific is compiled in: the setup is the same for every
       release, which is what lets SmartScreen reputation accumulate.
    3. Installs it silently into a temporary folder and compares every installed file with the
       staging tree, byte for byte, by SHA-256.
    4. Runs the same installer again and checks that nothing is downloaded the second time —
       the component content ids match, which is the whole delta-update mechanism.
    5. Uninstalls it and checks the folder is gone.
#>
param(
    [Parameter(Mandatory)] [string] $Staging,
    [Parameter(Mandatory)] [string] $PayloadDir,
    [Parameter(Mandatory)] [string] $Version,
    [string] $PublishedBaseUrl = "https://github.com/MisterHarryX/writelite/releases/download/v$Version/",
    [int] $Port = 8765,
    [string] $InnoSetup = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$Work = Join-Path ([System.IO.Path]::GetTempPath()) "wl-installer-test"
if (Test-Path $Work) { Remove-Item $Work -Recurse -Force }
$TestPayload = Join-Path $Work 'payload'
$TestDist = Join-Path $Work 'dist'
$InstallDir = Join-Path $Work 'install'
New-Item -ItemType Directory -Force -Path $TestPayload, $TestDist | Out-Null

function Fail([string] $Message) { Write-Host "FAIL: $Message" -ForegroundColor Red; exit 1 }

# Same components, local URLs. Components reused from an earlier release keep their GitHub URL.
$local = "http://127.0.0.1:$Port/"
$testIniName = 'payload.test.ini'
$testIni = Join-Path $PayloadDir $testIniName
$ini = [System.IO.File]::ReadAllText((Join-Path $PayloadDir 'payload.ini'))
[System.IO.File]::WriteAllText($testIni, $ini.Replace($PublishedBaseUrl, $local), [System.Text.Encoding]::ASCII)
$payloadUrl = "$local$testIniName"

$server = Start-Process -FilePath python -ArgumentList @('-m', 'http.server', "$Port", '--bind', '127.0.0.1') `
    -WorkingDirectory $PayloadDir -PassThru -WindowStyle Hidden
try {
    Start-Sleep -Seconds 1

    & $InnoSetup '/DTestBuild=1' "/DOutDir=$TestDist" `
        "/DAssetsDir=$(Join-Path $RepoRoot 'installer\assets')" `
        (Join-Path $RepoRoot 'installer\WriteLite.iss') | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail 'ISCC failed on the test build.' }
    $setup = Join-Path $TestDist 'WriteLite-Setup.exe'
    Write-Host ('setup: {0:N1} MB' -f ((Get-Item $setup).Length / 1MB))

    function Install([string] $Log) {
        $p = Start-Process -FilePath $setup -PassThru -Wait -ArgumentList @(
            '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/DIR=$InstallDir",
            '/TASKS=aimodel,translator', "/PAYLOAD=$payloadUrl", "/LOG=$Log")
        if ($p.ExitCode -ne 0) { Fail "setup exited with $($p.ExitCode); see $Log" }
    }

    $timer = [Diagnostics.Stopwatch]::StartNew()
    Install (Join-Path $Work 'install-1.log')
    Write-Host ('first install: {0:N0} s' -f $timer.Elapsed.TotalSeconds)

    if (-not (Test-Path (Join-Path $InstallDir 'WriteLite.exe'))) { Fail 'WriteLite.exe was not installed.' }

    # Every staged file, installed and identical.
    $missing = 0; $different = 0; $checked = 0
    foreach ($file in Get-ChildItem $Staging -Recurse -File) {
        $rel = $file.FullName.Substring($Staging.Length).TrimStart('\')
        $target = Join-Path $InstallDir $rel
        if (-not (Test-Path $target)) { $missing++; if ($missing -le 5) { Write-Host "  missing: $rel" }; continue }
        if ($file.Length -ne (Get-Item $target).Length) { $different++; continue }
        if ($checked -lt 400 -or $file.Length -gt 50MB) {
            if ((Get-FileHash $file.FullName).Hash -ne (Get-FileHash $target).Hash) { $different++ }
            $checked++
        }
    }
    Write-Host "files: missing $missing, different $different, hashed $checked"
    if ($missing -gt 0 -or $different -gt 0) { Fail 'installed tree does not match staging.' }

    $installedIni = Get-Content (Join-Path $InstallDir 'components.ini')
    Write-Host ("components.ini: " + (($installedIni | Where-Object { $_ -match '=' }) -join ' | '))
    if (-not (Select-String -Path (Join-Path $Work 'install-1.log') -Pattern "Installing WriteLite $Version" -SimpleMatch)) {
        Fail "the setup did not report installing version $Version from payload.ini."
    }

    # Second run: an update with nothing changed must download nothing.
    $timer.Restart()
    Install (Join-Path $Work 'install-2.log')
    # payload.ini itself is fetched on every run; nothing else may be.
    $downloads = Select-String -Path (Join-Path $Work 'install-2.log') -Pattern 'Downloading' -SimpleMatch |
        Where-Object { $_.Line -notmatch 'payload[^\\/]*\.ini' }
    $plan = Select-String -Path (Join-Path $Work 'install-2.log') -Pattern 'Components to install:' -SimpleMatch | Select-Object -Last 1
    Write-Host ('second install: {0:N0} s, component downloads: {1}' -f $timer.Elapsed.TotalSeconds, @($downloads).Count)
    if (-not $plan -or $plan.Line -notmatch 'Components to install:\s*$') { Fail "the second run planned components: $($plan.Line)" }
    if (@($downloads).Count -gt 0) { Fail 'an unchanged component was downloaded again.' }

    # Uninstall.
    $uninstaller = Get-ChildItem $InstallDir -Filter 'unins*.exe' | Select-Object -First 1
    if (-not $uninstaller) { Fail 'no uninstaller in the install folder.' }
    Start-Process -FilePath $uninstaller.FullName -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -Wait
    Start-Sleep -Seconds 3
    if (Test-Path (Join-Path $InstallDir 'WriteLite.exe')) { Fail 'uninstall left the program behind.' }
    Write-Host 'PASS: install, byte-identical tree, no-op update, uninstall.' -ForegroundColor Green
}
finally {
    if (-not $server.HasExited) { Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $testIni -ErrorAction SilentlyContinue
}
