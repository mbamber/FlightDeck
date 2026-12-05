param([switch]$Package)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'The Windows x64 .NET Framework compiler is required.' }
New-Item -ItemType Directory -Force -Path (Join-Path $root 'dist') | Out-Null
& $compiler /nologo /target:exe /platform:x64 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /out:"$root\dist\GenerateArtwork.exe" "$root\src\IconArtwork.cs" "$root\tools\GenerateArtwork.cs"
if ($LASTEXITCODE -ne 0) { throw 'Artwork compilation failed.' }
& "$root\dist\GenerateArtwork.exe" "$root\assets"
if ($LASTEXITCODE -ne 0) { throw 'Artwork generation failed.' }
$sources = @(Get-ChildItem -LiteralPath "$root\src" -Filter '*.cs' | ForEach-Object { $_.FullName })
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Core.dll /win32icon:"$root\assets\FlightDeck.ico" /win32manifest:"$root\app.manifest" /out:"$root\dist\FlightDeck.exe" $sources
if ($LASTEXITCODE -ne 0) { throw 'Application compilation failed. Exit any running copy of FlightDeck and retry.' }
& $compiler /nologo /target:exe /platform:x64 /main:FlightDeck.Tests /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Core.dll /out:"$root\dist\FlightDeck.Tests.exe" $sources "$root\tests\Tests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
& "$root\dist\FlightDeck.Tests.exe"
if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
if ($Package) {
    $files = @("$root\dist\FlightDeck.exe", "$root\README.md", "$root\LICENSE", "$root\CHANGELOG.md", "$root\CONTRIBUTING.md", "$root\assets")
    Compress-Archive -LiteralPath $files -DestinationPath "$root\dist\FlightDeck-portable.zip" -Force
}
