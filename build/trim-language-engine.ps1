<#
.SYNOPSIS
    Removes the LanguageTool data WriteLite never uses: every language but Russian and English.

.DESCRIPTION
    The LanguageTool distribution carries dictionaries, taggers and rule files for about thirty
    languages — some 300 MB of the 380 MB it occupies. WriteLite checks Russian and English
    only, so the release keeps those two and drops the rest, together with the two test jars
    the distribution ships by accident.

    Only data is removed. The language classes stay on the class path, so LanguageTool still
    lists and initialises its registry exactly as before; a language whose data is gone simply
    cannot be checked, which nothing in WriteLite asks for. build-release.ps1 proves the
    trimmed engine still starts and still checks both languages before anything is packaged.

.PARAMETER EngineDir
    The LanguageTool directory to trim in place (…\ThirdParty\LanguageEngine\6.4).
#>
param(
    [Parameter(Mandatory)] [string] $EngineDir,
    [string[]] $Keep = @('ru', 'en')
)

$ErrorActionPreference = 'Stop'

# Read by LanguageTool's language identifier for every language at start-up, whatever is
# checked afterwards; without them the server does not start. A few kilobytes each.
$KeepFiles = @('common_words.txt')
$before = (Get-ChildItem $EngineDir -Recurse -File | Measure-Object Length -Sum).Sum

# rules\<lang> mixes the language's rule classes with its grammar XML: the classes are what
# the language registry links against, so only the data beside them goes. resource\<lang>
# is data only, apart from the odd class, which is kept the same way.
foreach ($area in @('resource', 'rules')) {
    $root = Join-Path $EngineDir "org\languagetool\$area"
    if (-not (Test-Path $root)) { continue }
    Get-ChildItem $root -Directory | Where-Object { $Keep -notcontains $_.Name } | ForEach-Object {
        Get-ChildItem $_.FullName -Recurse -File |
            Where-Object { $_.Extension -ne '.class' -and $KeepFiles -notcontains $_.Name } |
            Remove-Item -Force
    }
}

# Dictionaries and taggers for the dropped languages, and test-only jars.
$jars = @(
    'dutch-pos-dict.jar', 'languagetool-ga-dicts.jar', 'lucene-gosen-ipadic.jar', 'hanlp.jar',
    'catalan-pos-dict.jar', 'morfologik-ukrainian-lt.jar', 'portuguese-pos-dict.jar',
    'spanish-pos-dict.jar', 'morfologik-crh-lt.jar', 'german-pos-dict.jar', 'french-pos-dict.jar',
    'asturian-pos-dict.jar', 'junit.jar', 'languagetool-core-tests.jar'
)
foreach ($jar in $jars) {
    $path = Join-Path $EngineDir "libs\$jar"
    if (Test-Path $path) { Remove-Item $path -Force }
}

$after = (Get-ChildItem $EngineDir -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ('    language engine trimmed: {0:N0} MB -> {1:N0} MB' -f ($before / 1MB), ($after / 1MB))
