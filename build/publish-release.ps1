<#
.SYNOPSIS
    Publishes a public WriteLite release in one command: build, verify, tag, GitHub release.

.DESCRIPTION
    The whole release, in order, stopping at the first failure:

      1. Reads the version from Directory.Build.props (raise it there first).
      2. Refuses to run on a dirty tree or a version that is already released.
      3. build-release.ps1: tests, publish, trimmed language engine, staging, download
         components (only those that changed since the previous release are packed),
         payload.ini, the online installer (the previous release's WriteLite-Setup.exe, byte
         for byte, unless the installer's own sources changed), release-manifest.json.
      4. test-installer.ps1: installs the build from a local server, compares every file with
         staging, checks that a repeat install downloads nothing, uninstalls.
      5. Tags vX.Y.Z, pushes the branch and the tag.
      6. Creates the GitHub release with the installer, the changed components, payload.json,
         payload.ini, release-manifest.json and SHA256SUMS.txt.

    Nothing else has to be touched. The website reads release-manifest.json from the latest
    GitHub release (src/lib/release.ts in WriteLite.Web) and refreshes within ten minutes; the
    app's «Проверить обновления» reads the site's /release-manifest.json and runs the online
    installer, which reads payload.ini from the latest release and downloads only the components
    whose content changed. https://github.com/<repo>/releases/latest/download/WriteLite-Setup.exe
    is a permanent download link.

.EXAMPLE
    .\build\publish-release.ps1 -Notes "Что нового: …"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Notes,
    [string] $Repository = 'MisterHarryX/writelite',
    [string] $OutputRoot = 'E:\Programming\WriteLite-Release',
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

function Step([string] $Text) { Write-Host ''; Write-Host "==> $Text" -ForegroundColor Cyan }
function Fail([string] $Message) { Write-Host ''; Write-Host "ERROR: $Message" -ForegroundColor Red; exit 1 }

Step 'Checking the tree and the version'
[xml] $props = Get-Content (Join-Path $RepoRoot 'Directory.Build.props')
$Version = ($props.Project.PropertyGroup | ForEach-Object { $_.WriteLiteVersion } | Where-Object { $_ } | Select-Object -First 1)
if (-not $Version) { Fail 'No <WriteLiteVersion> in Directory.Build.props.' }
$Tag = "v$Version"
Write-Host "    version $Version"

if (git status --porcelain) { Fail 'The working tree has uncommitted changes. Commit them first.' }
if (git tag --list $Tag) { Fail "Tag $Tag already exists. Raise the version in Directory.Build.props." }
gh auth status 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) { Fail 'GitHub CLI is not signed in (gh auth login).' }

# The previous release's payload, so unchanged components are reused instead of re-uploaded.
$previousTag = (gh release list -R $Repository --limit 1 --json tagName --jq '.[0].tagName' 2>$null)
$previousPayload = $null
$previousManifest = $null
if ($previousTag) {
    $previousPayload = "https://github.com/$Repository/releases/download/$previousTag/payload.json"
    $previousManifest = "https://github.com/$Repository/releases/download/$previousTag/release-manifest.json"
    Write-Host "    previous release $previousTag"
}

Step 'Building'
$buildArgs = @{ OutputRoot = $OutputRoot; Notes = $Notes }
if ($SkipTests) { $buildArgs.SkipTests = $true }
if ($previousPayload) { $buildArgs.PreviousPayload = $previousPayload }
if ($previousManifest) { $buildArgs.PreviousManifest = $previousManifest }
& (Join-Path $PSScriptRoot 'build-release.ps1') @buildArgs
if ($LASTEXITCODE -ne 0) { Fail 'build-release.ps1 failed.' }

$Staging = Join-Path $OutputRoot "staging\WriteLite-$Version"
$PayloadDir = Join-Path $OutputRoot "payload-$Version"
$Dist = Join-Path $OutputRoot 'dist'

Step 'Installing the build end to end'
& (Join-Path $PSScriptRoot 'test-installer.ps1') -Staging $Staging -PayloadDir $PayloadDir -Version $Version
if ($LASTEXITCODE -ne 0) { Fail 'test-installer.ps1 failed; nothing was published.' }

Step "Tagging $Tag and pushing"
$branch = git rev-parse --abbrev-ref HEAD
git tag -a $Tag -m "WriteLite $Version"
git push origin $branch
git push origin $Tag
if ($LASTEXITCODE -ne 0) { Fail 'git push failed.' }

Step 'Creating the GitHub release'
$assets = @(
    (Join-Path $Dist 'WriteLite-Setup.exe'),
    (Join-Path $Dist 'payload.ini'),
    (Join-Path $Dist 'release-manifest.json'),
    (Join-Path $Dist 'SHA256SUMS.txt'),
    (Join-Path $PayloadDir 'payload.json')
)
# Only the components this release packed; reused ones stay on the release that shipped them.
$assets += Get-ChildItem $PayloadDir -Filter "WriteLite-$Version-*.zip" | ForEach-Object FullName

$notesFile = Join-Path $OutputRoot "release-notes-$Version.md"
$body = @"
$Notes

### Установка
Скачайте **WriteLite-Setup.exe** и запустите. Установщик загрузит компоненты последнего выпуска и проверит каждый по SHA-256; при обновлении скачиваются только изменившиеся части. Постоянная ссылка на установщик: https://github.com/$Repository/releases/latest/download/WriteLite-Setup.exe

© 2026 Ставицкий Сергей Сергеевич. Исходный код — Apache License 2.0; пользовательское соглашение — docs/legal/EULA.ru.md.
"@
[System.IO.File]::WriteAllText($notesFile, $body, (New-Object System.Text.UTF8Encoding $false))

# Draft first, each asset uploaded on its own with retries, published last (upload-release.ps1):
# one dropped connection in a single `gh release create` used to delete the whole draft.
$ordered = @($assets | Where-Object { $_ -like '*.zip' }) + @($assets | Where-Object { $_ -notlike '*.zip' -and $_ -notlike '*release-manifest.json' }) + @($assets | Where-Object { $_ -like '*release-manifest.json' })
try {
    & (Join-Path $PSScriptRoot 'upload-release.ps1') -Tag $Tag -Title "WriteLite $Version" -NotesFile $notesFile -Assets $ordered -Repository $Repository
} catch { Fail $_.Exception.Message }

Write-Host ''
Write-Host "Published WriteLite $Version." -ForegroundColor Green
Write-Host "  https://github.com/$Repository/releases/tag/$Tag"
Write-Host '  The website and the in-app update check pick it up within 10 minutes.'
