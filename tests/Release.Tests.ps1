$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$publisher = Join-Path $root 'tools/Publish-Release.ps1'
$artifacts = Join-Path $root 'dist'
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $artifacts 'FlightDeck.exe')).FileVersion
$tag = 'v' + ($version -replace '\.0$','')
$global:FlightDeckReleaseMockScenario = ''
$global:FlightDeckReleaseMockCalls = @()
# Shadow the CLI: no network or release mutations are possible.
function gh {
    $global:FlightDeckReleaseMockCalls += ,@($args)
    $global:LASTEXITCODE = 0
    switch ($args[1]) {
        'view' {
            if ($global:FlightDeckReleaseMockScenario -eq 'new') { $global:LASTEXITCODE = 1; return }
            if ($global:FlightDeckReleaseMockScenario -eq 'published') { return '{"isDraft":false}' }
            return '{"isDraft":true}'
        }
        'upload' { if ($global:FlightDeckReleaseMockScenario -eq 'upload-fails') { $global:LASTEXITCODE = 1 } }
    }
}
function Check([bool]$condition,[string]$message) { if (-not $condition) { throw $message } }
foreach ($scenario in @('new','draft','published','upload-fails')) {
    $global:FlightDeckReleaseMockScenario = $scenario; $global:FlightDeckReleaseMockCalls = @(); $failed = $false
    try { & $publisher -Tag $tag -Repository example/FlightDeck -ArtifactDirectory $artifacts } catch { $failed = $true }
    $verbs = @($global:FlightDeckReleaseMockCalls | ForEach-Object { $_[1] })
    switch ($scenario) {
        'new' { Check (-not $failed -and ($verbs -join ',') -eq 'view,create,upload,edit') 'New release sequence failed' }
        'draft' { Check (-not $failed -and ($verbs -join ',') -eq 'view,upload,edit') 'Draft retry failed' }
        'published' { Check ($failed -and ($verbs -join ',') -eq 'view') 'Published release was not protected' }
        'upload-fails' { Check ($failed -and ($verbs -join ',') -eq 'view,upload') 'Failed upload must not publish' }
    }
}
foreach ($invalid in @('main','v999.999.999')) {
    $failed=$false; $global:FlightDeckReleaseMockCalls=@()
    try { & $publisher -Tag $invalid -Repository example/FlightDeck -ArtifactDirectory $artifacts } catch { $failed=$true }
    Check ($failed -and $global:FlightDeckReleaseMockCalls.Count -eq 0) 'Invalid release version reached GitHub'
}
$global:LASTEXITCODE=0
Write-Output 'Six release safety scenarios passed (mock CLI; no network).'
