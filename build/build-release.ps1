<#
.SYNOPSIS
    Builds the WriteLite Windows release: publish, bundled Java runtime, installer,
    checksums and manifest.

.DESCRIPTION
    Produces, under -OutputRoot:

        staging\WriteLite-<version>\   the exact tree the installer packages
        dist\WriteLite-Setup.exe       the same file for every release (see the installer step)
        dist\payload.ini               what that setup downloads for this release
        dist\SHA256SUMS.txt
        dist\release-manifest.json

    Three things this script exists to get right.

    1. Self-contained publish. The previous release was self-contained (verified from
       its install log: coreclr.dll and hostfxr.dll are in the installed tree) and this
       keeps that: WriteLite targets net10.0-windows, .NET 10 is new, and requiring a
       user to find and install a Desktop Runtime before a text tool will open is a
       barrier the ~150 MB buys away on a payload that is already near a gigabyte.

    2. A bundled Java runtime. ThirdParty/LanguageEngine is LanguageTool 6.4, which is
       Java, and nothing in the repository ships a JVM. Without one the engine host
       throws java-not-found and the product silently drops to its own basic checking —
       which is what the shipped 1.0.0 installer did on every machine without a system
       Java. WriteLiteJavaResolver already looks in Runtime\Java first, so a jlink image
       goes there. jdk.httpserver is not part of java.se and LanguageTool's HTTPServer
       will not load without it.

    3. One version number. It is read back out of the published WriteLite.exe rather
       than passed in, so the installer cannot disagree with the assembly. Raise the
       version in Directory.Build.props and nowhere else.

.PARAMETER OutputRoot
    Where staging/ and dist/ are written. Defaults to a sibling of the repository, kept
    off the system drive because the staging tree is about 1.2 GB.

.PARAMETER SkipInstaller
    Publish and stage only; do not run ISCC.

.PARAMETER SkipTests
    Do not run the test suite first. The default is to refuse to build a release from a
    tree whose tests do not pass.
#>
[CmdletBinding()]
param(
    [string] $OutputRoot = 'E:\Programming\WriteLite-Build',
    [string] $JdkHome,
    [string] $InnoSetup,
    [switch] $SkipInstaller,
    [switch] $SkipTests,
    # Where the installer will be downloadable. WriteLite's «Проверить обновления» reads the
    # manifest from the site and downloads from this link, so it has to be filled in; {0} is
    # the version. The default is the repository's GitHub release asset.
    [string] $DownloadUrlFormat = 'https://github.com/MisterHarryX/writelite/releases/download/v{0}/WriteLite-Setup.exe',
    # Where the installer downloads its components from; {0} is the version.
    [string] $ComponentBaseUrlFormat = 'https://github.com/MisterHarryX/writelite/releases/download/v{0}/',
    # payload.json of the previous release (path or URL). Components whose content did not
    # change are then not re-packed or re-uploaded. Optional.
    [string] $PreviousPayload,
    # release-manifest.json of the previous release (URL). When its setup was built from the
    # same installer sources, that exact WriteLite-Setup.exe is reused. Optional.
    [string] $PreviousManifest,
    # Short «what's new» text shown under «Доступна версия …» in the app. Optional.
    [string] $Notes
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$RepoRoot = Split-Path -Parent $PSScriptRoot
$AppProject = Join-Path $RepoRoot 'src\WriteLite.App\WriteLite.App.csproj'
$TestProject = Join-Path $RepoRoot 'tests\WriteLite.Tests\WriteLite.Tests.csproj'
$IssFile = Join-Path $RepoRoot 'installer\WriteLite.iss'

function Step([string] $Text) {
    Write-Host ''
    Write-Host "==> $Text" -ForegroundColor Cyan
}

function Fail([string] $Text) {
    throw $Text
}

# ---------------------------------------------------------------- prerequisites

if (-not $JdkHome) {
    # jlink lives in a JDK, not a JRE. Prefer JAVA_HOME, then the usual Adoptium path.
    $candidates = @()
    if ($env:JAVA_HOME) { $candidates += $env:JAVA_HOME }
    $candidates += Get-ChildItem 'C:\Program Files\Eclipse Adoptium' -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like 'jdk-*' } |
        Sort-Object Name -Descending |
        ForEach-Object { $_.FullName }
    $JdkHome = $candidates | Where-Object { Test-Path (Join-Path $_ 'bin\jlink.exe') } | Select-Object -First 1
}
if (-not $JdkHome -or -not (Test-Path (Join-Path $JdkHome 'bin\jlink.exe'))) {
    Fail 'No JDK with jlink found. Pass -JdkHome, or set JAVA_HOME to a JDK 17+ installation.'
}
$Jlink = Join-Path $JdkHome 'bin\jlink.exe'

if (-not $SkipInstaller) {
    if (-not $InnoSetup) {
        $InnoSetup = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
        ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if (-not $InnoSetup -or -not (Test-Path $InnoSetup)) {
        Fail 'Inno Setup 6 (ISCC.exe) not found. Pass -InnoSetup, or use -SkipInstaller.'
    }
}

# ------------------------------------------------------------------------ tests

if (-not $SkipTests) {
    Step 'Running the test suite'
    & dotnet test $TestProject -c Release --nologo
    if ($LASTEXITCODE -ne 0) { Fail 'Tests failed; not building a release from this tree.' }
}

# ---------------------------------------------------------------------- publish

$Publish = Join-Path $OutputRoot 'publish'
if (Test-Path $Publish) { Remove-Item $Publish -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Publish | Out-Null

Step 'Publishing WriteLite (self-contained, win-x64)'
& dotnet publish $AppProject `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishReadyToRun=false `
    -p:PublishSingleFile=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $Publish `
    --nologo
if ($LASTEXITCODE -ne 0) { Fail 'dotnet publish failed.' }

$Exe = Join-Path $Publish 'WriteLite.exe'
if (-not (Test-Path $Exe)) { Fail "Publish produced no WriteLite.exe in $Publish" }

# The single source of the version: whatever the build actually stamped.
$Version = (Get-Item $Exe).VersionInfo.ProductVersion
if (-not $Version) { Fail 'WriteLite.exe carries no ProductVersion.' }
$Version = ($Version -split '\+')[0].Trim()
Write-Host "    version from binary: $Version"

# ------------------------------------------------------------- bundled runtime

Step 'Building the bundled Java runtime (jlink)'
$JavaOut = Join-Path $Publish 'Runtime\Java'
if (Test-Path $JavaOut) { Remove-Item $JavaOut -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Split-Path $JavaOut) | Out-Null

# java.se is the whole SE API; the four jdk.* modules are the ones LanguageTool needs
# that java.se does not carry. jdk.httpserver in particular: without it the server
# fails at startup with NoClassDefFoundError: com/sun/net/httpserver/HttpHandler.
& $Jlink `
    --add-modules java.se,jdk.httpserver,jdk.unsupported,jdk.crypto.ec,jdk.localedata,jdk.zipfs `
    --include-locales=en,ru `
    --strip-debug --no-header-files --no-man-pages --compress zip-6 `
    --output $JavaOut
if ($LASTEXITCODE -ne 0) { Fail 'jlink failed.' }

foreach ($launcher in @('java.exe', 'javaw.exe')) {
    if (-not (Test-Path (Join-Path $JavaOut "bin\$launcher"))) {
        Fail "jlink image is missing bin\$launcher"
    }
}

# The runtime's own licence has to travel with it.
$JdkLicense = Join-Path $JdkHome 'legal'
if (Test-Path $JdkLicense) {
    Copy-Item $JdkLicense (Join-Path $JavaOut 'legal') -Recurse -Force -ErrorAction SilentlyContinue
}

# --------------------------------------------------- prove the engine can start

Step 'Trimming the language engine to Russian and English'
$EngineDir = Join-Path $Publish 'ThirdParty\LanguageEngine\6.4'
if (-not (Test-Path (Join-Path $EngineDir 'languagetool-server.jar'))) {
    Fail "Published tree has no language engine at $EngineDir"
}
& (Join-Path $PSScriptRoot 'trim-language-engine.ps1') -EngineDir $EngineDir

Step 'Verifying LanguageTool starts under the bundled runtime'
$probePort = 18999
$probe = Start-Process -FilePath (Join-Path $JavaOut 'bin\java.exe') `
    -ArgumentList @('-Xmx512m', '-cp', "$EngineDir\languagetool-server.jar;$EngineDir\libs\*",
                    'org.languagetool.server.HTTPServer', '--port', "$probePort") `
    -WorkingDirectory $EngineDir -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $OutputRoot 'engine-probe-out.log') `
    -RedirectStandardError  (Join-Path $OutputRoot 'engine-probe-err.log')
try {
    $ready = $false
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 500
        try {
            if ((Invoke-WebRequest "http://127.0.0.1:$probePort/v2/languages" -UseBasicParsing -TimeoutSec 3).StatusCode -eq 200) {
                $ready = $true; break
            }
        } catch { }
        if ($probe.HasExited) { break }
    }
    if (-not $ready) {
        Fail "LanguageTool did not start under the bundled runtime. See engine-probe-err.log."
    }
    Write-Host '    engine answered on /v2/languages'

    # And still checks both languages after the trim: a missing dictionary only shows up here.
    foreach ($case in @(@('ru-RU', 'Я пошол домой.'), @('en-US', 'He go to the shcool.'))) {
        $answer = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$probePort/v2/check" `
            -Body @{ language = $case[0]; text = $case[1] } -TimeoutSec 90
        if (-not $answer.matches -or $answer.matches.Count -eq 0) {
            Fail "LanguageTool found nothing in a known-bad $($case[0]) sentence after trimming."
        }
        Write-Host "    $($case[0]) check: $($answer.matches.Count) finding(s)"
    }
} finally {
    if (-not $probe.HasExited) { Stop-Process -Id $probe.Id -Force -ErrorAction SilentlyContinue }
}

# ---------------------------------------------------------------------- staging

Step 'Staging the installer payload'
$Staging = Join-Path $OutputRoot "staging\WriteLite-$Version"
if (Test-Path $Staging) { Remove-Item $Staging -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Staging | Out-Null
Copy-Item (Join-Path $Publish '*') $Staging -Recurse -Force

# Nothing a user installs should carry symbols, logs or developer leftovers.
Get-ChildItem $Staging -Recurse -Include '*.pdb', '*.log', '*.xml.bak', '*.pid' -File -ErrorAction SilentlyContinue |
    Remove-Item -Force -ErrorAction SilentlyContinue

$leftovers = Get-ChildItem $Staging -Recurse -Include '*.pdb' -File -ErrorAction SilentlyContinue
if ($leftovers) { Fail "Staging still contains $($leftovers.Count) .pdb file(s)." }

$stageStats = Get-ChildItem $Staging -Recurse -File | Measure-Object Length -Sum
Write-Host ('    staged {0:N1} MB in {1} files' -f ($stageStats.Sum / 1MB), $stageStats.Count)

if ($SkipInstaller) {
    Write-Host ''
    Write-Host "Staging tree ready: $Staging" -ForegroundColor Green
    return
}

# ------------------------------------------------------------ download components

Step 'Packing download components'
$Dist = Join-Path $OutputRoot 'dist'
$PayloadDir = Join-Path $OutputRoot "payload-$Version"
New-Item -ItemType Directory -Force -Path $Dist, $PayloadDir | Out-Null
$BaseUrl = $ComponentBaseUrlFormat -f $Version

$packArgs = @(
    (Join-Path $PSScriptRoot 'pack_components.py'),
    '--staging', $Staging,
    '--out', $PayloadDir,
    '--version', $Version,
    '--base-url', $BaseUrl
)
# Components unchanged since the previous release are not re-uploaded: the new payload
# points at the archive the previous release already published.
if ($PreviousPayload) { $packArgs += @('--previous', $PreviousPayload) }
& python -I @packArgs
if ($LASTEXITCODE -ne 0) { Fail 'Packing components failed.' }

# -------------------------------------------------------------------- installer

# WriteLite-Setup.exe carries nothing release-specific (it reads payload.ini at run time),
# so it is the same file from release to release and SmartScreen's reputation for it can
# accumulate. Compiling it again would give different bytes (Inno Setup stamps the build
# time), so it is compiled only when what it is built from changes, and otherwise reused:
# from the local cache, or from the previous release, which records its source id.
function Get-SetupSourceId {
    $inputs = @(Get-Item (Join-Path $RepoRoot 'installer\WriteLite.iss'), (Join-Path $RepoRoot 'installer\EULA.ru.txt'),
        (Join-Path $RepoRoot 'assets\WriteLite.ico'))
    $inputs += Get-ChildItem (Join-Path $RepoRoot 'installer\assets') -File | Sort-Object Name
    $lines = foreach ($file in $inputs) {
        $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
        if ($file.Extension -in '.iss', '.txt') {
            # Line endings depend on the checkout, not on the content.
            $text = [System.Text.Encoding]::UTF8.GetString($bytes).Replace("`r`n", "`n")
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
        }
        $hash = [System.BitConverter]::ToString([System.Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-', '')
        "$($file.Name) $hash"
    }
    $lines += "iscc $((Get-Item $InnoSetup).VersionInfo.FileVersion)"
    $joined = [System.Text.Encoding]::UTF8.GetBytes(($lines -join "`n"))
    return [System.BitConverter]::ToString([System.Security.Cryptography.SHA256]::Create().ComputeHash($joined)).Replace('-', '').Substring(0, 16).ToLowerInvariant()
}

$SetupName = 'WriteLite-Setup.exe'
$Setup = Join-Path $Dist $SetupName
$SetupVersion = [regex]::Match((Get-Content $IssFile -Raw), '#define\s+SetupVersion\s+"([^"]+)"').Groups[1].Value
$SetupSourceId = Get-SetupSourceId
$SetupCache = Join-Path $OutputRoot "setup\$SetupSourceId"
$CachedSetup = Join-Path $SetupCache $SetupName
New-Item -ItemType Directory -Force -Path $SetupCache | Out-Null

Step "Online installer (setup $SetupVersion, source $SetupSourceId)"
if (Test-Path $CachedSetup) {
    Write-Host "    reusing $CachedSetup"
}
elseif ($PreviousManifest) {
    try {
        $previous = Invoke-RestMethod -Uri $PreviousManifest -TimeoutSec 60
        $prevSetup = @($previous.artifacts | Where-Object { $_.kind -eq 'installer' }) | Select-Object -First 1
        if ($prevSetup -and $prevSetup.PSObject.Properties['setupSourceId'] -and $prevSetup.setupSourceId -eq $SetupSourceId) {
            $partial = "$CachedSetup.part"
            Invoke-WebRequest -Uri $prevSetup.url -OutFile $partial -UseBasicParsing -TimeoutSec 300
            if ((Get-FileHash $partial -Algorithm SHA256).Hash.ToLowerInvariant() -ne $prevSetup.sha256) {
                Remove-Item $partial -Force
                Write-Host '    the previous release''s setup does not match its manifest; compiling'
            }
            else {
                Move-Item $partial $CachedSetup -Force
                Write-Host "    reusing the setup of release $($previous.version)"
            }
        }
        else {
            Write-Host '    installer sources changed since the previous release; compiling a new setup'
        }
    }
    catch {
        Write-Host "    previous manifest unavailable ($($_.Exception.Message)); compiling"
    }
}

if (-not (Test-Path $CachedSetup)) {
    & $InnoSetup /Q `
        "/DOutDir=$SetupCache" `
        "/DAssetsDir=$(Join-Path $RepoRoot 'installer\assets')" `
        $IssFile
    if ($LASTEXITCODE -ne 0) { Fail 'ISCC failed.' }
    if (-not (Test-Path $CachedSetup)) { Fail "Installer not produced: $CachedSetup" }
    Write-Host "    compiled $CachedSetup"
}
Copy-Item $CachedSetup $Setup -Force
Copy-Item (Join-Path $PayloadDir 'payload.ini') (Join-Path $Dist 'payload.ini') -Force

# --------------------------------------------------------- checksums + manifest

Step 'Computing checksums'
$setupItem = Get-Item $Setup
$setupHash = (Get-FileHash $Setup -Algorithm SHA256).Hash.ToLowerInvariant()
$payload = Get-Content (Join-Path $PayloadDir 'payload.json') -Raw -Encoding UTF8 | ConvertFrom-Json

$sums = @("$setupHash  $SetupName", "$((Get-FileHash (Join-Path $Dist 'payload.ini') -Algorithm SHA256).Hash.ToLowerInvariant())  payload.ini")
foreach ($component in $payload.components) {
    $sums += "$($component.sha256)  $($component.file)"
}
$sums | Set-Content (Join-Path $Dist 'SHA256SUMS.txt') -Encoding ascii

$manifest = [ordered]@{
    schemaVersion = 2
    product       = 'WriteLite'
    version       = $Version
    channel       = 'stable'
    platform      = 'windows'
    architecture  = 'x64'
    buildDate     = (Get-Date -Format 'yyyy-MM-dd')
    minimumOs     = 'Windows 10 (x64)'
    offline       = $true
    codeSigned    = $false
    copyright     = '© 2026 Ставицкий Сергей Сергеевич'
    license       = 'Apache-2.0'
    installedSizeBytes = [int64]$payload.installedBytes
    downloadSizeBytes  = [int64]$payload.downloadBytes
    components    = [ordered]@{
        languageModel  = 'WriteLite-Qwen-0.6B-GEC-1.0.1'
        modelRuntime   = 'llama.cpp (GGUF, CPU only)'
        languageEngine = 'LanguageTool 6.4 (ru, en)'
        javaRuntime    = "OpenJDK $((Get-Item (Join-Path $JavaOut 'bin\java.exe')).VersionInfo.ProductVersion) (jlink, bundled)"
        spelling       = 'Hunspell ru_RU / en_US'
        dotnet         = 'self-contained .NET 10 (no runtime install required)'
    }
    downloads     = @($payload.components | ForEach-Object {
        [ordered]@{
            id = $_.id; title = $_.title; release = $_.release
            sizeBytes = [int64]$_.sizeBytes; installedBytes = [int64]$_.installedBytes
            sha256 = $_.sha256; url = $_.url
        }
    })
    notes         = $Notes
    artifacts     = @(
        [ordered]@{
            kind      = 'installer'
            name      = $SetupName
            sizeBytes = [int64]$setupItem.Length
            sha256    = $setupHash
            url       = ($DownloadUrlFormat -f $Version)
            setupVersion  = $SetupVersion
            setupSourceId = $SetupSourceId
        }
    )
}
# UTF-8 *without* a BOM: the website reads this file with JSON.parse, which throws on
# a leading BOM. Written through .NET so the encoding is not up to the host.
[System.IO.File]::WriteAllText(
    (Join-Path $Dist 'release-manifest.json'),
    ($manifest | ConvertTo-Json -Depth 6),
    (New-Object System.Text.UTF8Encoding $false))

foreach ($component in $payload.components) {
    $local = Join-Path $PayloadDir $component.file
    $state = if (Test-Path $local) { 'new' } else { "reused from $($component.release)" }
    Write-Host ('    {0,-10} {1,8:N1} MB  {2}' -f $component.id, ($component.sizeBytes / 1MB), $state)
}

Write-Host ''
Write-Host 'Release build complete.' -ForegroundColor Green
Write-Host ('  {0}' -f $Setup)
Write-Host ('  {0:N0} bytes ({1:N1} MB)' -f $setupItem.Length, ($setupItem.Length / 1MB))
Write-Host ("  sha256 {0}" -f $setupHash)
