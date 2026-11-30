#Requires -Version 7
param([string]$Project = 'AllMatters.csproj')
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false) } catch { }

# Verify formatting of the C# blobs in the index, not the working tree. The index is
# materialized into a temporary project so partial staging stays untouched and the check
# never writes to the repository.
$repoRoot = (& git rev-parse --show-toplevel 2>$null)
if ($LASTEXITCODE -ne 0 -or !$repoRoot) { throw 'CheckStagedFormat must run inside a Git work tree.' }
$repoRoot = [IO.Path]::GetFullPath($repoRoot)
$formatTarget = if ([IO.Path]::IsPathRooted($Project)) { $Project } else { Join-Path $repoRoot $Project }
if (!(Test-Path -LiteralPath $formatTarget -PathType Leaf)) {
    throw "Cannot find the format project '$Project'; the staged C# scope is unknown."
}

$staged = @(& git -C $repoRoot -c core.quotepath=false diff --cached --name-only --diff-filter=ACMR -- '*.cs')
if ($LASTEXITCODE -ne 0) { throw 'Cannot list staged C# files.' }
$staged = @($staged | Where-Object { $_ })
if ($staged.Count -eq 0) {
    Write-Host 'No staged C# files.'
    exit 0
}

# Only files in the format project are checked. This keeps the previous scope: test and
# tooling sources are not formatted by the solution today and must not start failing here.
$itemJson = & dotnet msbuild $formatTarget -getItem:Compile -nologo -v:q 2>$null
if ($LASTEXITCODE -ne 0) { throw "Cannot evaluate '$Project' to determine the formatted C# files." }
$projectItems = @()
try {
    $projectItems = @((($itemJson -join "`n") | ConvertFrom-Json).Items.Compile |
        ForEach-Object { ([string]$_.Identity) -replace '\\', '/' })
} catch {
    throw "Cannot read the Compile items of '$Project': $_"
}
$projectSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($path in $projectItems) { [void]$projectSet.Add($path) }
$inScope = @($staged | Where-Object { $projectSet.Contains($_) })
$skipped = @($staged | Where-Object { !$projectSet.Contains($_) })
if ($skipped.Count -gt 0) {
    Write-Host ("Skipping {0} staged C# file(s) outside {1}." -f $skipped.Count, (Split-Path -Leaf $formatTarget))
}
if ($inScope.Count -eq 0) {
    Write-Host 'No staged C# files are in the format project.'
    exit 0
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('allmatters-staged-format-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
$failure = $null
try {
    $prefix = $tempRoot.Replace('\', '/') + '/'

    # The index's editorconfig and SDK pin are the rules and toolchain this commit targets.
    $configFiles = @(& git -C $repoRoot -c core.quotepath=false ls-files -- '.editorconfig' 'global.json')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot list tracked format configuration.' }
    foreach ($path in @($configFiles | Where-Object { $_ })) {
        & git -C $repoRoot checkout-index --prefix="$prefix" -- $path
        if ($LASTEXITCODE -ne 0) { throw "Cannot materialize '$path' from the index." }
    }

    # Index blobs for *.cs are LF-normalized by .gitattributes. Pin that in the copy so the
    # formatter does not demand CRLF that the repository could never commit.
    $editorConfig = Join-Path $tempRoot '.editorconfig'
    Add-Content -LiteralPath $editorConfig -Value @(
        '',
        '# The check above reads index content; *.cs is normalized to LF by .gitattributes.',
        '[*.cs]',
        'end_of_line = lf'
    )

    for ($start = 0; $start -lt $inScope.Count; $start += 100) {
        $chunk = @($inScope[$start..([Math]::Min($start + 99, $inScope.Count - 1))])
        & git -C $repoRoot checkout-index --prefix="$prefix" -- @chunk
        if ($LASTEXITCODE -ne 0) { throw 'Cannot materialize staged C# content from the index.' }
    }

    $checkProject = Join-Path $tempRoot 'StagedFormat.csproj'
    Set-Content -LiteralPath $checkProject -Encoding utf8NoBOM -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
'@

    $restore = & dotnet restore $checkProject --nologo --verbosity quiet 2>&1
    if ($LASTEXITCODE -ne 0) {
        $failure = "Cannot restore the staged-format check project:`n$($restore -join [Environment]::NewLine)"
    } else {
        $format = & dotnet format $checkProject --verify-no-changes --no-restore --verbosity minimal 2>&1
        if ($LASTEXITCODE -ne 0) {
            $details = (($format | ForEach-Object { "$_" }) -join [Environment]::NewLine)
            $details = $details.Replace($checkProject, $formatTarget).Replace($tempRoot, $repoRoot)
            $failure = @(
                "Staged C# content is not formatted ($($inScope.Count) file(s) checked).",
                $details,
                'Run dotnet format, then stage only the intended hunks; the hook does not modify the index or working tree.'
            ) -join [Environment]::NewLine
        }
    }
} finally {
    $resolvedTemp = [IO.Path]::GetFullPath($tempRoot)
    $tempBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if ($resolvedTemp.StartsWith($tempBase, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $resolvedTemp)) {
        Remove-Item -LiteralPath $resolvedTemp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
if ($failure) {
    Write-Host $failure
    exit 1
}
Write-Host "Staged C# formatting verified ($($inScope.Count) file(s))."
exit 0
