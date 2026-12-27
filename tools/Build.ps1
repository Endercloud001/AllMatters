param(
    [ValidateSet('public', 'public-beta')][string]$Branch = 'public-beta',
    [string]$GameDataDir,
    [string]$GodotPath,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [switch]$SkipResourceExport
)
$ErrorActionPreference = 'Stop'
$repoDir = Split-Path -Parent $PSScriptRoot
$arguments = @('build', (Join-Path $repoDir 'AllMatters.csproj'), '-c', $Configuration, "-p:GameBranch=$Branch")
if ($GameDataDir) { $arguments += "-p:GameDataDir=$GameDataDir" }
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw "Build failed for $Branch (exit $LASTEXITCODE)." }
$pack = Join-Path $repoDir 'obj/resources/AllMatters.pck'
if (!$SkipResourceExport) {
    & (Join-Path $PSScriptRoot 'ExportResources.ps1') -GodotPath $GodotPath
}
if (!(Test-Path -LiteralPath $pack -PathType Leaf)) {
    throw 'No resource pack to reuse. Run without -SkipResourceExport first.'
}
$outputDir = Join-Path $repoDir "bin/$Branch/$Configuration/net9.0"
$packageDir = Join-Path $repoDir "dist/$Branch"
New-Item -ItemType Directory -Path $packageDir -Force | Out-Null
# Keep old layouts and stray symbols outside the three-file install directory.
$names = @('AllMatters.dll', 'AllMatters.json', 'AllMatters.pck')
$legacy = Join-Path $repoDir 'dist/AllMatters.pck'
$extras = @(Get-ChildItem -LiteralPath $packageDir -Force | Where-Object { $_.PSIsContainer -or $_.Name -cnotin $names })
if ($extras.Count -or (Test-Path -LiteralPath $legacy -PathType Leaf)) {
    $backup = New-Item -ItemType Directory -Path (Join-Path $repoDir ".local/previous-packages/$Branch-$([guid]::NewGuid())") -Force
    foreach ($item in $extras) {
        Move-Item -LiteralPath $item.FullName -Destination $backup.FullName
    }
    if (Test-Path -LiteralPath $legacy -PathType Leaf) {
        Move-Item -LiteralPath $legacy -Destination (Join-Path $backup.FullName 'legacy-root.pck')
    }
}
Copy-Item -LiteralPath (Join-Path $outputDir 'AllMatters.dll'), (Join-Path $outputDir 'AllMatters.json'), $pack -Destination $packageDir
Write-Output "Development build packaged at $packageDir"
