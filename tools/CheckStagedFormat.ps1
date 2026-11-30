#Requires -Version 7
param([string]$Target)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false) } catch { }

# Verify the staged C# blobs against the index project, not the working tree. The index's
# solution/project and every tracked C# candidate are materialized into a temporary tree,
# the real formatter runs there, and only staged files are compared afterwards. The
# repository's index and working tree are never written.
$repoRoot = (& git rev-parse --show-toplevel 2>$null)
if ($LASTEXITCODE -ne 0 -or !$repoRoot) { throw 'CheckStagedFormat must run inside a Git work tree.' }
$repoRoot = [IO.Path]::GetFullPath($repoRoot)

$staged = @(& git -C $repoRoot -c core.quotepath=false diff --cached --name-only --diff-filter=ACMR -- '*.cs')
if ($LASTEXITCODE -ne 0) { throw 'Cannot list staged C# files.' }
$staged = @($staged | Where-Object { $_ })
if ($staged.Count -eq 0) {
    Write-Host 'No staged C# files.'
    exit 0
}

$tracked = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($path in @(& git -C $repoRoot -c core.quotepath=false ls-files)) {
    if ($path) { [void]$tracked.Add($path) }
}
if (!$Target) {
    foreach ($candidate in @('AllMatters.sln', 'AllMatters.csproj')) {
        if ($tracked.Contains($candidate)) { $Target = $candidate; break }
    }
}
if (!$Target -or !$tracked.Contains($Target)) {
    throw "Cannot find the solution or project to format in the index: '$Target'."
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('allmatters-staged-format-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
$failure = $null
try {
    $prefix = $tempRoot.Replace('\', '/') + '/'
    $indexFiles = [Collections.Generic.List[string]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $patterns = @(
        '*.cs', '.editorconfig', '*.editorconfig', 'global.json',
        '*.sln', '*.csproj', '*.props', '*.targets', 'AllMatters.json',
        'NuGet.config', 'nuget.config', 'Directory.Build.*', 'Directory.Packages.*'
    )
    foreach ($pattern in $patterns) {
        foreach ($path in @(& git -C $repoRoot -c core.quotepath=false ls-files -- $pattern)) {
            if ($path -and $seen.Add($path)) { $indexFiles.Add($path) }
        }
    }
    if ($seen.Add($Target)) { $indexFiles.Add($Target) }

    for ($start = 0; $start -lt $indexFiles.Count; $start += 100) {
        $chunk = @($indexFiles[$start..([Math]::Min($start + 99, $indexFiles.Count - 1))])
        & git -C $repoRoot checkout-index --prefix="$prefix" -- @chunk
        if ($LASTEXITCODE -ne 0) { throw 'Cannot materialize the index tree for the format check.' }
    }

    # The formatter needs the same local configuration as the repository. Make every path
    # absolute so the copy is independent of the temporary directory.
    $localProps = Join-Path $repoRoot 'Paths.local.props'
    if (Test-Path -LiteralPath $localProps -PathType Leaf) {
        $xml = [xml](Get-Content -LiteralPath $localProps -Raw)
        $repoPrefix = $repoRoot.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
        foreach ($group in @($xml.Project.PropertyGroup)) {
            foreach ($node in @($group.ChildNodes)) {
                if ($node.NodeType -ne 'Element') { continue }
                $value = [string]$node.InnerText
                if (!$value) { continue }
                if ($value.Contains('$(MSBuildThisFileDirectory)')) {
                    $value = $value.Replace('$(MSBuildThisFileDirectory)', $repoPrefix)
                } elseif (![IO.Path]::IsPathRooted($value) -and !$value.Contains('$(')) {
                    $value = Join-Path $repoRoot $value
                }
                $node.InnerText = $value
            }
        }
        $xml.Save((Join-Path $tempRoot 'Paths.local.props'))
    }

    # Index blobs for *.cs are LF-normalized by .gitattributes. Pin that here so the
    # formatter does not demand CRLF that the repository could never commit.
    $editorConfig = Join-Path $tempRoot '.editorconfig'
    Add-Content -LiteralPath $editorConfig -Value @(
        '',
        '# The check reads index content; *.cs is normalized to LF by .gitattributes.',
        '[*.cs]',
        'end_of_line = lf'
    )

    $before = @{}
    foreach ($path in $staged) {
        $tempFile = Join-Path $tempRoot $path
        if (!(Test-Path -LiteralPath $tempFile -PathType Leaf)) {
            throw "Cannot materialize staged C# file '$path' from the index."
        }
        $before[$path] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([IO.File]::ReadAllBytes($tempFile)))
    }

    $tempTarget = Join-Path $tempRoot $Target
    $restore = & dotnet restore $tempTarget --nologo --verbosity quiet 2>&1
    if ($LASTEXITCODE -ne 0) {
        $failure = "Cannot restore the index format target '$Target':`n$($restore -join [Environment]::NewLine)"
    } else {
        $format = & dotnet format $tempTarget --no-restore --verbosity minimal 2>&1
        if ($LASTEXITCODE -ne 0) {
            $details = (($format | ForEach-Object { "$_" }) -join [Environment]::NewLine).Replace($tempRoot, $repoRoot)
            $failure = "Cannot format the index format target '$Target':`n$details"
        } else {
            $changed = @()
            foreach ($path in $staged) {
                $tempFile = Join-Path $tempRoot $path
                if (!(Test-Path -LiteralPath $tempFile -PathType Leaf)) {
                    $changed += $path
                    continue
                }
                $after = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([IO.File]::ReadAllBytes($tempFile)))
                if ($after -ne $before[$path]) { $changed += $path }
            }
            if ($changed.Count -gt 0) {
                $failure = @(
                    "Staged C# content is not formatted ($($changed.Count) file(s) changed):",
                    ($changed | ForEach-Object { '  ' + $_ }),
                    "Run dotnet format $Target, then stage only the intended hunks; the hook did not modify the index or working tree."
                ) -join [Environment]::NewLine
            }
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
Write-Host "Staged C# formatting verified against $Target ($($staged.Count) staged C# file(s) considered)."
exit 0
