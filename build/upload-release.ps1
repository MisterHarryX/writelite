<#
.SYNOPSIS
    Uploads a release to GitHub so that a dropped connection cannot lose it.

.DESCRIPTION
    `gh release create` with many large assets uploads them in one go; when one upload fails and
    is retried, GitHub answers «ReleaseAsset.name already exists» and gh deletes the whole draft.
    This creates the release as a draft first, uploads each asset on its own with --clobber and
    up to five attempts, and publishes the release only when every asset is there.
#>
param(
    [Parameter(Mandatory)] [string] $Tag,
    [Parameter(Mandatory)] [string] $Title,
    [Parameter(Mandatory)] [string] $NotesFile,
    [Parameter(Mandatory)] [string[]] $Assets,
    [string] $Repository = 'MisterHarryX/writelite'
)

$ErrorActionPreference = 'Continue'

$existing = @(gh api "repos/$Repository/releases" --jq '.[].tag_name') -contains $Tag
if (-not $existing) {
    gh release create $Tag -R $Repository --title $Title --notes-file $NotesFile --draft --verify-tag | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not create the draft release $Tag." }
}

foreach ($asset in $Assets) {
    $name = Split-Path $asset -Leaf
    $done = $false
    for ($attempt = 1; $attempt -le 5 -and -not $done; $attempt++) {
        gh release upload $Tag $asset -R $Repository --clobber 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0) { $done = $true } else { Start-Sleep -Seconds (10 * $attempt) }
    }
    if (-not $done) { throw "Upload of $name failed five times; the release stays a draft." }
    Write-Host ('    uploaded {0} ({1:N1} MB)' -f $name, ((Get-Item $asset).Length / 1MB))
}

gh release edit $Tag -R $Repository --draft=false --latest | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not publish the release $Tag." }
Write-Host "    published https://github.com/$Repository/releases/tag/$Tag"
