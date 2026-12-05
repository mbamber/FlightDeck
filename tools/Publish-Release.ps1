param(
    [Parameter(Mandatory=$true)][string]$Tag,
    [Parameter(Mandatory=$true)][string]$Repository,
    [string]$ArtifactDirectory = 'dist',
    [switch]$ValidateOnly
)
$ErrorActionPreference = 'Stop'
if ($Tag -notmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
    throw 'Release tags must use vMAJOR.MINOR.PATCH, for example v0.1.0.'
}
$exe = Join-Path $ArtifactDirectory 'FlightDeck.exe'
$zip = Join-Path $ArtifactDirectory 'FlightDeck-portable.zip'
foreach ($file in @($exe, $zip)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing release asset: $file" }
}
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path -LiteralPath $exe).Path).FileVersion
if ($version -ne ($Tag.Substring(1) + '.0')) {
    throw "Executable version $version does not match release tag $Tag. Update src/AssemblyInfo.cs before tagging."
}
if ($ValidateOnly) { Write-Output "Release inputs validated for $Tag."; return }
# A failed upload leaves a resumable draft, never a published release with missing assets.
$existing = & gh release view $Tag --repo $Repository --json isDraft 2>$null
if ($LASTEXITCODE -eq 0) {
    if (-not (($existing | ConvertFrom-Json).isDraft)) {
        throw "Release $Tag is already published; use a new version rather than replacing published binaries."
    }
} else {
    & gh release create $Tag --repo $Repository --verify-tag --draft --title "FlightDeck $Tag" --generate-notes
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the draft release.' }
}
& gh release upload $Tag $exe $zip --repo $Repository --clobber
if ($LASTEXITCODE -ne 0) { throw 'Asset upload failed; the release remains a draft. Rerun the job to retry.' }
& gh release edit $Tag --repo $Repository --draft=false
if ($LASTEXITCODE -ne 0) { throw 'Could not publish the completed draft release.' }
