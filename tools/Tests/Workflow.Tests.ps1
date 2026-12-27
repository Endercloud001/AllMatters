$ErrorActionPreference = 'Stop'
$repoDir = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$shellExecutable = (Get-Process -Id $PID).Path
$fixtureRoot = Join-Path $repoDir ('.local/workflow-tests/' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixtureRoot -Force | Out-Null

function Assert($Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
function Write-FixtureFile([string]$Name, [string]$Text) {
    Set-Content -LiteralPath (Join-Path $script:fixture $Name) -Value $Text
}
function New-Fixture([string]$Name) {
    $script:fixture = Join-Path $fixtureRoot $Name
    New-Item -ItemType Directory -Path (Join-Path $fixture 'tools') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $fixture 'tools/Tests') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $fixture 'dist') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $fixture 'obj/resources') -Force | Out-Null
    Write-FixtureFile 'calls.txt' ''
    Write-FixtureFile 'failure.txt' ''
    Write-FixtureFile 'tools/Tests/Workflow.Tests.ps1' "'Fixture script tests passed'"
    Write-FixtureFile 'tools/ExportResources.ps1' @'
param($GodotPath)
$root = Split-Path -Parent $PSScriptRoot
Add-Content (Join-Path $root 'calls.txt') 'export'
if ((Get-Content (Join-Path $root 'failure.txt')) -eq 'export') { throw 'injected export failure' }
Set-Content (Join-Path $root 'obj/resources/AllMatters.pck') 'fixture pack'
'Resource export completed'
'@
}
function Run-Fixture {
    & $shellExecutable -NoProfile -File (Join-Path $fixture 'run.ps1') *> (Join-Path $fixture 'output.log')
    $script:code = $LASTEXITCODE
    $script:calls = @(Get-Content (Join-Path $fixture 'calls.txt') | Where-Object { $_ })
}

foreach ($scenario in @('whitespace', 'tests-public-beta', 'export', 'success', 'filtered')) {
    New-Fixture "check-$scenario"
    Copy-Item -LiteralPath (Join-Path $repoDir 'tools/Check.ps1') -Destination (Join-Path $fixture 'tools/Check.ps1')
    Write-FixtureFile 'failure.txt' $scenario
    Write-FixtureFile 'tools/Test.ps1' @'
param($Branch, [switch]$SkipResourceExport, [string]$Filter, [switch]$StrictDiagnostics)
$root = Split-Path -Parent $PSScriptRoot
if ((Get-Content (Join-Path $root 'failure.txt')) -eq 'filtered') {
    if ($Filter -ne 'Jigsaw presentation' -or !$StrictDiagnostics) { throw 'Expected strict targeted host tests.' }
} elseif ($Filter -or $StrictDiagnostics) { throw 'Default check must run the complete suite.' }
if (!$SkipResourceExport) { throw 'Check must reuse its exported resources' }
Add-Content (Join-Path $root 'calls.txt') "tests-$Branch"
if ((Get-Content (Join-Path $root 'failure.txt')) -eq "tests-$Branch") { throw 'injected test failure' }
'@
    Write-FixtureFile 'tools/Build.ps1' @'
param($Branch, [switch]$SkipResourceExport)
if (!$SkipResourceExport) { throw 'Check must reuse its exported resources' }
Add-Content (Join-Path (Split-Path -Parent $PSScriptRoot) 'calls.txt') "build-$Branch"
'@
    Write-FixtureFile 'run.ps1' @'
function global:git {
    $global:LASTEXITCODE = if ((Get-Content (Join-Path $PSScriptRoot 'failure.txt')) -eq 'whitespace') { 1 } else { 0 }
}
$options = @{}
if ((Get-Content (Join-Path $PSScriptRoot 'failure.txt')) -eq 'filtered') { $options.TestFilter = 'Jigsaw presentation' }
& (Join-Path $PSScriptRoot 'tools/Check.ps1') @options
exit $LASTEXITCODE
'@
    Run-Fixture
    Assert ($code -eq $(if ($scenario -in 'success', 'filtered') { 0 } else { 1 })) "Check must preserve $scenario exit status; see $fixture/output.log"
    $expected = if ($scenario -eq 'export') { 'export' } else { 'export,tests-public-beta,tests-public,build-public-beta,build-public' }
    Assert (($calls -join ',') -eq $expected) "Check must export once and continue independent branches after $scenario. Calls: $calls"
    if ($scenario -eq 'export') {
        Assert ((Get-Content (Join-Path $fixture 'output.log') -Raw).Contains('SKIP')) 'Resource failure must explicitly mark dependent steps skipped.'
    }
    "PASS: Check $scenario"
}

foreach ($scenario in @('compile-failure', 'export', 'host-failure', 'host-throw', 'host-interrupt', 'fresh', 'reuse', 'missing-pack', 'missing-godot', 'engine', 'strict-engine', 'strict-metadata', 'strict-zero', 'missing-pass', 'last-copy-failure', 'last-copy-host-failure', 'pass-nonzero')) {
    New-Fixture "test-$scenario"
    Copy-Item -LiteralPath (Join-Path $repoDir 'tools/Test.ps1') -Destination (Join-Path $fixture 'tools/Test.ps1')
    foreach ($script in @('ReadTestLog.ps1', 'Check.ps1')) {
        if (Test-Path (Join-Path $repoDir "tools/$script")) {
            Copy-Item -LiteralPath (Join-Path $repoDir "tools/$script") -Destination (Join-Path $fixture "tools/$script")
        }
    }
    Write-FixtureFile 'failure.txt' $scenario
    New-Item -ItemType Directory -Path (Join-Path $fixture '.local/tests') -Force | Out-Null
    Write-FixtureFile '.local/tests/public-last.log' 'old public evidence'
    if ($scenario -like 'last-copy-*') {
        # Copy-Item treats a directory destination as a container. Block the resulting child too.
        New-Item -ItemType Directory -Path (Join-Path $fixture '.local/tests/public-beta-last.log/public-beta.log') -Force | Out-Null
    }
    if ($scenario -eq 'reuse') { Write-FixtureFile 'obj/resources/AllMatters.pck' 'existing fixture pack' }
    Write-FixtureFile 'godot.ps1' @'
Add-Content (Join-Path $PSScriptRoot 'calls.txt') 'godot'
$scenario = Get-Content (Join-Path $PSScriptRoot 'failure.txt')
if ($scenario -eq 'host-throw') { throw 'injected host invocation failure' }
if ($scenario -in @('engine', 'strict-engine')) { 'ERROR: injected engine failure' }
if ($scenario -eq 'strict-metadata') { '[ERROR] Attempting to register type Example, but it is not associated with any mod!' }
'TIMING init 1200ms host-to-first-case'
if ($scenario -eq 'host-interrupt') {
    'TIMING start Interrupted case'
    'System.Exception: host stopped inside the case'
    $global:LASTEXITCODE = 7
} elseif ($scenario -eq 'host-failure') {
    'TIMING start Failing case'
    'TIMING end fail 42ms Failing case'
    'System.Exception: injected behavior failure'
    $global:LASTEXITCODE = 7
} else {
    'TIMING start First case'
    'TIMING end pass 120ms First case'
    'TIMING start Slower case'
    'TIMING end pass 340ms Slower case'
    if ($scenario -eq 'strict-zero') { 'Passed 0 tests against fixture.' }
    elseif ($scenario -ne 'missing-pass') { 'Passed 2 tests against fixture.' }
    $global:LASTEXITCODE = if ($scenario -in @('pass-nonzero', 'last-copy-host-failure')) { 9 } else { 0 }
}
'@
    Write-FixtureFile 'tools/ReadLocalPaths.ps1' @'
$root = Split-Path -Parent $PSScriptRoot
@{ GodotPath = Join-Path $root $(if ((Get-Content (Join-Path $root 'failure.txt')) -eq 'missing-godot') { 'absent.ps1' } else { 'godot.ps1' }) }
'@
    Write-FixtureFile 'run.ps1' @'
function global:dotnet {
    Add-Content (Join-Path $PSScriptRoot 'calls.txt') 'compile'
    $global:LASTEXITCODE = if ((Get-Content (Join-Path $PSScriptRoot 'failure.txt')) -eq 'compile-failure') { 1 } else { 0 }
}
$reuse = (Get-Content (Join-Path $PSScriptRoot 'failure.txt')) -in @('reuse', 'missing-pack')
$strict = (Get-Content (Join-Path $PSScriptRoot 'failure.txt')) -like 'strict-*'
& (Join-Path $PSScriptRoot 'tools/Test.ps1') -Branch All -SkipResourceExport:$reuse -ArchiveName fixture -ArchivePath evidence -StrictDiagnostics:$strict
exit $LASTEXITCODE
'@
    Run-Fixture
    $expected = switch ($scenario) {
        'compile-failure' { 'compile' }
        'host-failure' { 'compile,export,godot' }
        'fresh' { 'compile,export,godot,compile,godot' }
        'reuse' { 'compile,godot,compile,godot' }
        'missing-pack' { '' }
        'missing-godot' { '' }
        'export' { 'compile,export' }
        'engine' { 'compile,export,godot,compile,godot' }
        default { 'compile,export,godot' }
    }
    $success = $scenario -in @('fresh', 'reuse', 'engine')
    Assert ($code -eq $(if ($success) { 0 } else { 1 })) "Test must preserve $scenario exit status; see $fixture/output.log"
    Assert (($calls -join ',') -eq $expected) "Test $scenario must compile before export and reuse only an existing pack. Calls: $calls"
    $archives = @(Get-ChildItem (Join-Path $fixture 'evidence') -Directory)
    Assert ($archives.Count -eq 1) 'Every invocation gets one distinct archive.'
    $report = Get-Content (Join-Path $archives[0].FullName 'summary.json') -Raw | ConvertFrom-Json
    Assert ($report.Success -eq $success -and $report.Targets.Count -eq $(if ($success) { 2 } else { 1 })) 'Unified summary includes only attempted targets and preserves failure.'
    Assert ($report.Targets[0].Command -match 'ArchiveName' -and (Test-Path $report.Targets[0].Source)) 'Summary records actual command and original archive path.'
    $first = $report.Targets[0]
    if ($scenario -in @('missing-pack', 'missing-godot')) {
        Assert ($null -eq $first.BuildMs -and $null -eq $first.ExportMs -and $null -eq $first.HostMs) 'A dependency failure records no fabricated segment duration.'
    } else {
        Assert ($null -ne $first.BuildMs) "Build duration must be recorded for $scenario."
    }
    if ($scenario -eq 'reuse') {
        Assert ($first.ExportReused -eq $true -and $null -eq $first.ExportMs) 'Explicit reuse must be recorded without an export duration.'
    } elseif ($scenario -notin @('compile-failure', 'export', 'missing-pack', 'missing-godot')) {
        Assert ($first.ExportReused -ne $true -and $null -ne $first.ExportMs) "An actual export must record its duration for $scenario."
    }
    Assert (($null -ne $first.HostMs) -eq [bool]$first.HostStarted) 'Host duration is recorded exactly when the host was invoked.'
    if ($success) {
        Assert ($report.Targets[1].ExportReused -eq $true -and $null -eq $report.Targets[1].ExportMs) 'A later branch must log export reuse instead of a fabricated duration.'
    }
    if ($scenario -in @('fresh', 'reuse', 'engine', 'strict-engine', 'strict-metadata', 'strict-zero', 'missing-pass', 'pass-nonzero', 'last-copy-failure', 'last-copy-host-failure')) {
        Assert ($first.InitializationMs -eq 1200 -and $first.CompletedCases -eq 2) "Initialization through the first case and both completions are recorded for $scenario."
        Assert ($first.SlowestCase -eq 'Slower case' -and $first.SlowestCaseMs -eq 340 -and !$first.Incomplete) "The slowest completed case is reported for $scenario."
    } elseif ($scenario -eq 'host-failure') {
        Assert ($first.CompletedCases -eq 1 -and $first.SlowestCase -eq 'Failing case' -and $first.SlowestCaseMs -eq 42 -and !$first.Incomplete) 'A failed case END keeps its real duration and pairs its START.'
    } elseif ($scenario -eq 'host-interrupt') {
        Assert ($first.CompletedCases -eq 0 -and $null -eq $first.SlowestCase -and $null -eq $first.SlowestCaseMs) 'An interrupted case must not receive a fabricated duration.'
        Assert ($first.LastUnpairedStart -eq 'Interrupted case' -and $first.Incomplete) 'A host interruption is reported as the last unpaired START.'
    } elseif ($scenario -eq 'host-throw') {
        Assert ($null -eq $first.InitializationMs -and $first.CompletedCases -eq 0 -and $null -eq $first.LastUnpairedStart -and !$first.Incomplete) 'A host that never starts a case has no case timing.'
    }
    if (!$success) {
        Assert (!(Test-Path (Join-Path $archives[0].FullName 'public.log'))) 'An unstarted second target must not acquire stale evidence.'
        Assert ((Get-Content (Join-Path $fixture '.local/tests/public-last.log')) -eq 'old public evidence') 'A failed first target leaves the old second-target last.log untouched.'
    }
    if ($scenario -in @('missing-pack', 'missing-godot', 'compile-failure', 'export')) {
        Assert (!$report.Targets[0].HostStarted -and $null -eq $report.Targets[0].HostExit) 'Preparation failures must never claim a host result.'
    }
    if ($scenario -like 'last-copy-*') {
        $target = $report.Targets[0]
        $expectedHostExit = if ($scenario -eq 'last-copy-host-failure') { 9 } else { 0 }
        Assert ($target.BuildExit -eq 0 -and $target.HostExit -eq $expectedHostExit -and $target.Passed -eq 2 -and $target.HostStarted) 'A failed last.log copy must retain the actual build and host results.'
        Assert ($target.Target -eq 'public-beta' -and $target.Command -match 'ArchiveName' -and (Test-Path $target.Source)) 'A failed compatibility copy must retain target, command and raw archive path.'
        Assert ($target.Success -eq ($expectedHostExit -eq 0)) 'Target success must reflect the host while the overall run preserves the copy failure.'
        Assert ((Get-Content (Join-Path $fixture 'output.log') -Raw) -match 'last.log update failed') 'Compatibility copy failure must be reported.'
        if ($expectedHostExit -ne 0) {
            Assert ($report.Failure -match 'Tests failed for public-beta \(exit 9\)') 'Compatibility copy failure must not replace the original host failure.'
        }
    }
    if ($scenario -eq 'fresh') {
        $original = Get-Content (Join-Path $archives[0].FullName 'summary.json') -Raw
        Run-Fixture
        Assert ($code -eq 0 -and @(Get-ChildItem (Join-Path $fixture 'evidence') -Directory).Count -eq 2) 'Repeated archive names create independent runs.'
        Assert ((Get-Content (Join-Path $archives[0].FullName 'summary.json') -Raw) -ceq $original) 'A repeated run must not overwrite previous evidence.'
    }
    if ($scenario -ne 'missing-pack' -and $scenario -notlike 'last-copy-*') {
        $summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path (Join-Path $fixture '.local/tests/public-beta-last.log')
        if ($scenario -eq 'compile-failure') {
            Assert ($summary.BuildExit -eq 1 -and $null -eq $summary.HostExit) 'Runner must log failed compilation without a host exit.'
        } elseif ($scenario -eq 'host-failure') {
            Assert ($summary.HostExit -eq 7 -and $summary.FirstException.Text -match 'injected behavior failure') 'Runner must preserve the actual host exit and assertion.'
        } elseif ($scenario -eq 'host-interrupt') {
            Assert ($summary.LastUnpairedStart -eq 'Interrupted case' -and $summary.Incomplete -and $summary.CompletedCases -eq 0) 'ReadTestLog must expose an interrupted case without a fabricated duration.'
        } elseif ($scenario -eq 'host-throw') {
            Assert ($null -ne $summary.HostMs -and $null -eq $summary.InitializationMs) 'Host time survives a failed invocation while case timing stays absent.'
        } elseif ($success) {
            Assert ($summary.HostExit -eq 0 -and $summary.Passed -eq 2) 'Runner must capture actual completed host output.'
        }
    }
    "PASS: Test $scenario"
}

# Parameter rejection must happen before preparation or writes outside the archive parent.
foreach ($name in @('../escape', 'trailing.', 'bad/name')) {
    & $shellExecutable -NoProfile -File (Join-Path $repoDir 'tools/Test.ps1') -ArchiveName $name -ArchivePath (Join-Path $fixture 'rejected') *> (Join-Path $fixture 'rejected.log')
    Assert ($LASTEXITCODE -ne 0 -and !(Test-Path (Join-Path $fixture 'rejected'))) 'Invalid archive names must be rejected before creating a run.'
}
"PASS: Archive name rejects traversal and ambiguous names"

Write-FixtureFile 'tools/ReadTestLog.ps1' "throw 'injected summary failure'"
Run-Fixture
$output = Get-Content (Join-Path $fixture 'output.log') -Raw
Assert ($code -ne 0 -and $output -match 'Tests failed for public-beta \(exit 9\)') 'A failed summary must not replace the original nonzero host failure.'
Assert ($output -match 'injected summary failure') 'A summary failure still reports its own diagnostic.'
"PASS: Summary failure preserves original runner failure"

New-Fixture 'test-log-summary'
$testLog = Join-Path $fixture 'host.log'
Write-FixtureFile 'host.log' @'
Testing public : 0.107.1 [isolated/sts2.dll]
Test build exit: 0
[ERROR] Attempting to register type Example, but it is not associated with any mod!
PASS: An earlier case
ERROR: The InputMap action "example" doesn't exist.
System.Exception: Input was not routed.
Host exit: 1
'@
$summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path $testLog
Assert ($summary.Target -eq 'public' -and $summary.Version -eq '0.107.1') 'Summary must identify the actual target version.'
Assert ($summary.BuildExit -eq 0 -and $summary.HostExit -eq 1 -and $null -eq $summary.Passed) 'Partial passes cannot turn an incomplete run into success.'
Assert ($summary.FirstException.Line -eq 6 -and $summary.FirstException.Text -match 'Input was not routed') 'Summary must preserve assertion source location.'
Assert ($summary.EngineErrors -eq 1 -and $summary.ModMetadataErrors -eq 1) 'Summary must report engine errors and known host metadata noise separately.'
Assert ($summary.Source -eq $testLog) 'Summary must point to the original full log.'
Write-FixtureFile 'host.log' @'
Testing public-beta : 0.111.0 [isolated/sts2.dll]
Test build exit: 1
Preparation failed: compile failure
'@
$summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path $testLog
Assert ($summary.BuildExit -eq 1 -and $null -eq $summary.HostExit -and $null -eq $summary.Passed) 'Compile failure must remain preparation failure, with no host result.'
Write-FixtureFile 'host.log' @'
Testing public-beta : 0.111.0 [isolated/sts2.dll]
Test build exit: 0
Passed 31 tests against 0.1.0.0.
Host exit: 0
'@
$summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path $testLog
Assert ($summary.Passed -eq 31 -and $summary.HostExit -eq 0) 'Completed host run must retain its pass count and exit code.'
Assert ($LASTEXITCODE -eq 0) 'A completed run with at most one unassociated-mod hint exits clean.'

Write-FixtureFile 'host.log' @'
Testing public-beta : 0.111.0 [isolated/sts2.dll]
Test build exit: 0
Host exit: 0
'@
$summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path $testLog
Assert ($null -eq $summary.Passed) 'A run with no pass line has an empty pass count.'
Assert ($LASTEXITCODE -ne 0) 'An empty pass count fails the smoke gate.'

Write-FixtureFile 'host.log' @'
Testing public-beta : 0.111.0 [isolated/sts2.dll]
Test build exit: 0
[ERROR] Attempting to register type A, but it is not associated with any mod!
[ERROR] Attempting to register type B, but it is not associated with any mod!
Passed 31 tests against 0.1.0.0.
Host exit: 0
'@
$summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path $testLog
Assert ($summary.Passed -eq 31 -and $summary.ModMetadataErrors -eq 2) 'More than one unassociated-mod hint is counted.'
Assert ($LASTEXITCODE -ne 0) 'More than one unassociated-mod hint fails the smoke gate.'
"PASS: Test log summary keeps preparation, behavior, diagnostics and version separate"

Write-FixtureFile 'host.log' @'
Testing public-beta : 0.111.0 [isolated/sts2.dll]
TIMING build 1200ms
TIMING export 3400ms
TIMING host 5600ms
TIMING init 900ms host-to-first-case
TIMING start Fast case
TIMING end pass 100ms Fast case
TIMING start Slow case
TIMING end pass 250ms Slow case
Passed 2 tests against 0.1.0.0.
Host exit: 0
'@
$summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path $testLog
Assert ($summary.BuildMs -eq 1200 -and $summary.ExportMs -eq 3400 -and $null -eq $summary.ExportReused -and $summary.HostMs -eq 5600) 'Build, export and host durations are parsed from the log.'
Assert ($summary.InitializationMs -eq 900 -and $summary.CompletedCases -eq 2) 'Initialization through the first case and both completions are counted.'
Assert ($summary.SlowestCase -eq 'Slow case' -and $summary.SlowestCaseMs -eq 250 -and $null -eq $summary.LastUnpairedStart -and !$summary.Incomplete) 'The slowest completed case is reported and every START is paired.'
Assert ($LASTEXITCODE -eq 0) 'A timed completed run still passes the smoke gate.'

Write-FixtureFile 'host.log' @'
Testing public-beta : 0.111.0 [isolated/sts2.dll]
TIMING build 1200ms
TIMING export reused
TIMING host 5600ms
TIMING init 900ms host-to-first-case
TIMING start Interrupted case
Host exit: 1
'@
$summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path $testLog
Assert ($summary.ExportReused -eq $true -and $null -eq $summary.ExportMs) 'Resource reuse is reported without an export duration.'
Assert ($summary.CompletedCases -eq 0 -and $null -eq $summary.SlowestCase -and $null -eq $summary.SlowestCaseMs) 'An interrupted case is never given a fabricated duration.'
Assert ($summary.LastUnpairedStart -eq 'Interrupted case' -and $summary.Incomplete -and $null -eq $summary.Passed) 'An interrupted host is incomplete at its last unpaired START.'

Write-FixtureFile 'host.log' @'
Testing public-beta : 0.111.0 [isolated/sts2.dll]
TIMING host 5600ms
TIMING start Failing case
TIMING end fail 42ms Failing case
System.Exception: injected behavior failure
Host exit: 1
'@
$summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path $testLog
Assert ($summary.CompletedCases -eq 1 -and $summary.SlowestCase -eq 'Failing case' -and $summary.SlowestCaseMs -eq 42 -and !$summary.Incomplete) 'A failed END records its real duration and pairs its START.'

Write-FixtureFile 'host.log' @'
Testing public-beta : 0.111.0 [isolated/sts2.dll]
Test build exit: 0
Passed 31 tests against 0.1.0.0.
Host exit: 0
'@
$summary = & (Join-Path $repoDir 'tools/ReadTestLog.ps1') -Path $testLog
Assert ($null -eq $summary.BuildMs -and $null -eq $summary.ExportMs -and $null -eq $summary.HostMs -and $null -eq $summary.InitializationMs) 'A legacy log without timing lines stays readable.'
Assert ($null -eq $summary.LastUnpairedStart -and !$summary.Incomplete -and $summary.Passed -eq 31) 'A legacy log keeps its pass count and reports no false interruption.'
"PASS: Test log timing keeps segments, slowest completed item and interruption separate"

foreach ($scenario in @('fresh', 'reuse', 'missing-pack')) {
    New-Fixture "build-$scenario"
    Copy-Item -LiteralPath (Join-Path $repoDir 'tools/Build.ps1') -Destination (Join-Path $fixture 'tools/Build.ps1')
    Write-FixtureFile 'failure.txt' $scenario
    Write-FixtureFile 'LICENSE' 'fixture license'
    Write-FixtureFile 'THIRD_PARTY_NOTICES.md' 'fixture notices'
    if ($scenario -eq 'reuse') {
        Write-FixtureFile 'obj/resources/AllMatters.pck' 'existing fixture pack'
        New-Item -ItemType Directory -Path (Join-Path $fixture 'dist/public-beta/AllMatters') | Out-Null
        Write-FixtureFile 'dist/AllMatters.pck' 'legacy pack'
        Write-FixtureFile 'dist/public-beta/AllMatters.pdb' 'old symbols'
        Write-FixtureFile 'dist/public-beta/AllMatters/AllMatters.dll' 'old dll'
        Write-FixtureFile 'dist/public-beta/AllMatters/LICENSE' 'previous build license'
        Write-FixtureFile 'dist/public-beta/AllMatters/THIRD_PARTY_NOTICES.md' 'previous build notices'
    }
    Write-FixtureFile 'run.ps1' @'
function global:dotnet {
    Add-Content (Join-Path $PSScriptRoot 'calls.txt') 'compile'
    $target = ($args | Where-Object { $_ -like '-p:GameBranch=*' }).Split('=')[1]
    $output = Join-Path $PSScriptRoot "bin/$target/Debug/net9.0"
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    Set-Content (Join-Path $output 'AllMatters.dll') 'fixture assembly'
    Set-Content (Join-Path $output 'AllMatters.json') 'fixture manifest'
    $global:LASTEXITCODE = 0
}
$reuse = (Get-Content (Join-Path $PSScriptRoot 'failure.txt')) -in @('reuse', 'missing-pack')
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'tools/Build.ps1') -Branch public-beta -SkipResourceExport:$reuse
if (!$reuse) { & (Join-Path $PSScriptRoot 'tools/Build.ps1') -Branch public -SkipResourceExport }
exit $LASTEXITCODE
'@
    Run-Fixture
    Assert ($code -eq $(if ($scenario -eq 'missing-pack') { 1 } else { 0 })) "Build must preserve $scenario exit status; see $fixture/output.log"
    $expected = if ($scenario -eq 'fresh') { 'compile,export,compile' } else { 'compile' }
    Assert (($calls -join ',') -eq $expected) "Build $scenario must obey explicit resource reuse. Calls: $calls"
    $package = Join-Path $fixture 'dist/public-beta'
    Assert ((Test-Path (Join-Path $package 'AllMatters.pck')) -eq ($scenario -ne 'missing-pack')) 'Build must package only a successful or explicitly reused export.'
    if ($scenario -ne 'missing-pack') {
        $branches = if ($scenario -eq 'fresh') { 'public,public-beta' } else { 'public-beta' }
        $items = Get-ChildItem -LiteralPath (Join-Path $fixture 'dist') -Force | Sort-Object Name
        Assert (($items.Name -join ',') -ceq $branches) 'Only the requested branch directories belong in dist.'
        foreach ($item in $items) {
            $files = (Get-ChildItem -LiteralPath $item.FullName -Force | Sort-Object Name).Name -join ','
            Assert ($files -ceq 'AllMatters.dll,AllMatters.json,AllMatters.pck') "Unexpected package contents: $files"
        }
    }
    "PASS: Build $scenario"
}

New-Fixture 'check-placeholder'
Copy-Item -LiteralPath (Join-Path $repoDir 'tools/Check.ps1') -Destination (Join-Path $fixture 'tools/Check.ps1')
New-Item -ItemType Directory -Path (Join-Path $fixture 'src/Features') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $fixture 'src/Tests') -Force | Out-Null
Write-FixtureFile 'src/Features/Real.cs' 'namespace X; public class Real { }'
Write-FixtureFile 'src/Tests/TestPlaceholder.cs' '// Placeholder is allowed inside the test project'
Write-FixtureFile 'tools/Test.ps1' 'param($Branch, [switch]$SkipResourceExport)'
Write-FixtureFile 'tools/Build.ps1' 'param($Branch, [switch]$SkipResourceExport)'
Write-FixtureFile 'run.ps1' @'
function global:git { $global:LASTEXITCODE = 0 }
& (Join-Path $PSScriptRoot 'tools/Check.ps1')
exit $LASTEXITCODE
'@
Run-Fixture
Assert ($code -eq 0) "Production sources without placeholder markers must pass the placeholder check; see $fixture/output.log"
Assert ((Get-Content (Join-Path $fixture 'output.log') -Raw) -match 'Placeholder scan\s+PASS') 'A clean tree reports the placeholder scan as PASS.'
"PASS: Check placeholder clean"

foreach ($case in @(@('Placeholder', 'src/Features/Stub.cs'), @('In a real implementation', 'src/Features/Stub.cs'), @('TODO: Implement', 'src/Features/Stub.cs'), @('Placeholder', 'src/TestsFoo/Stub.cs'))) {
    $marker, $stubPath = $case
    New-Fixture "check-placeholder-$($marker.Substring(0, 4))-$(Split-Path (Split-Path $stubPath) -Leaf)"
    Copy-Item -LiteralPath (Join-Path $repoDir 'tools/Check.ps1') -Destination (Join-Path $fixture 'tools/Check.ps1')
    New-Item -ItemType Directory -Path (Join-Path $fixture (Split-Path $stubPath)) -Force | Out-Null
    Write-FixtureFile $stubPath "// $marker"
    Write-FixtureFile 'tools/Test.ps1' 'param($Branch, [switch]$SkipResourceExport)'
    Write-FixtureFile 'tools/Build.ps1' 'param($Branch, [switch]$SkipResourceExport)'
    Write-FixtureFile 'run.ps1' @'
function global:git { $global:LASTEXITCODE = 0 }
& (Join-Path $PSScriptRoot 'tools/Check.ps1')
exit $LASTEXITCODE
'@
    Run-Fixture
    Assert ($code -ne 0) "A production source $stubPath containing '$marker' must fail the placeholder check; see $fixture/output.log"
    Assert ((Get-Content (Join-Path $fixture 'output.log') -Raw) -match 'Placeholder scan\s+FAIL') "The placeholder scan reports FAIL for '$marker'."
    "PASS: Check placeholder rejects '$marker' in $stubPath"
}
# Use the installed Husky runner and the repository task definitions; replace only the
# task executables so filtering and failure propagation need no game dependencies.
New-Fixture 'pre-commit-filtering'
New-Item -ItemType Directory -Path (Join-Path $fixture '.husky/_') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $repoDir '.husky/pre-commit') -Destination (Join-Path $fixture '.husky/pre-commit')
Copy-Item -LiteralPath (Join-Path $repoDir '.husky/_/husky.sh') -Destination (Join-Path $fixture '.husky/_/husky.sh')
$tasks = Get-Content (Join-Path $repoDir '.husky/task-runner.json') -Raw | ConvertFrom-Json
foreach ($task in $tasks.tasks) {
    $task.command = $shellExecutable
    $task.args = @('-NoProfile', '-File', 'record-task.ps1', $task.name)
}
Write-FixtureFile '.husky/task-runner.json' ($tasks | ConvertTo-Json -Depth 6)
Write-FixtureFile 'record-task.ps1' @'
param($TaskName)
Add-Content (Join-Path $PSScriptRoot 'calls.txt') $TaskName
if ($TaskName -eq 'verify-format' -and (Get-Content (Join-Path $PSScriptRoot 'failure.txt')) -eq 'format') { exit 7 }
'@
# The push hook sets repository-local environment variables in linked worktrees.
# Keep the fixture's git init and hooks away from the real repository.
function Invoke-GitFixture([string]$Directory, [scriptblock]$Test) {
    $repositoryEnvironment = @{}
    $variables = git rev-parse --local-env-vars
    Assert ($LASTEXITCODE -eq 0 -and 'GIT_DIR' -in $variables) 'Cannot isolate Git environment.'
    Push-Location -LiteralPath $Directory
    try {
        foreach ($name in $variables) {
            $value = [Environment]::GetEnvironmentVariable($name, 'Process')
            if ($null -ne $value) {
                $repositoryEnvironment[$name] = $value
                Remove-Item -LiteralPath "Env:$name"
            }
        }
        & git init --quiet
        Assert ($LASTEXITCODE -eq 0) 'Hook fixture must initialize its own repository.'
        $top = git rev-parse --show-toplevel
        Assert ($LASTEXITCODE -eq 0 -and [IO.Path]::GetFullPath($top) -eq [IO.Path]::GetFullPath($Directory)) 'Git fixture must own its worktree.'
        & $Test
    } finally {
        Pop-Location
        foreach ($name in $repositoryEnvironment.Keys) {
            [Environment]::SetEnvironmentVariable($name, $repositoryEnvironment[$name], 'Process')
        }
    }
}

Invoke-GitFixture $fixture {
    & git config core.hooksPath .husky
    Assert ($LASTEXITCODE -eq 0) 'Hook fixture must select its own Husky configuration.'
    foreach ($scenario in @('empty', 'docs', 'tools', 'csharp', 'format-failure')) {
        Write-FixtureFile 'calls.txt' ''
        Write-FixtureFile 'failure.txt' $(if ($scenario -eq 'format-failure') { 'format' } else { '' })
        if ($scenario -eq 'docs') { Write-FixtureFile 'README.md' 'docs'; & git add -- README.md }
        if ($scenario -eq 'tools') { Write-FixtureFile 'tools/example.ps1' '# tools'; & git add -- tools/example.ps1 }
        if ($scenario -eq 'csharp') {
            Write-FixtureFile 'Example.cs' 'class Example {}'
            & git add -- Example.cs
        }
        & git hook run pre-commit *> (Join-Path $fixture "$scenario.log")
        $hookExit = $LASTEXITCODE
        $hookCalls = @(Get-Content (Join-Path $fixture 'calls.txt') | Where-Object { $_ })
        $expected = switch ($scenario) {
            'csharp' { 'verify-format' }
            'format-failure' { 'verify-format' }
            default { '' }
        }
        Assert (($hookCalls -join ',') -eq $expected) "Husky $scenario must run only matching tasks in order; see $fixture/$scenario.log"
        Assert (($hookExit -eq 0) -eq ($scenario -ne 'format-failure')) "Husky must preserve formatter failure; see $fixture/$scenario.log"
        "PASS: pre-commit $scenario"
    }
}

# Exercise the real pre-commit path end to end: the installed Husky runner, the real
# task-runner entry and tools/CheckStagedFormat.ps1. Only the PowerShell executable is
# substituted; the task arguments and the check script are the repository versions.
$stagedRoot = Join-Path $fixtureRoot 'staged-format'
$stagedFixture = Join-Path $stagedRoot 'repo'
$script:stagedHookTimings = [Collections.Generic.List[string]]::new()
New-Item -ItemType Directory -Path $stagedFixture -Force | Out-Null

function Get-StagedIndexSnapshot { ((git ls-files -s) -join "`n") }
function Get-StagedWorktreeSnapshot {
    $parts = @()
    foreach ($file in @(Get-ChildItem -LiteralPath $stagedFixture -Recurse -File -Force |
        Where-Object { $_.FullName -notmatch '[\\/]\.git[\\/]' } | Sort-Object FullName)) {
        $parts += ($file.FullName + '=' + (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)
    }
    return ($parts -join "`n")
}
function Write-StagedFile([string]$Relative, [string]$Text) {
    $path = Join-Path $stagedFixture $Relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
    [IO.File]::WriteAllText($path, $Text.TrimEnd("`r", "`n") + "`n", [Text.UTF8Encoding]::new($false))
}
function Invoke-StagedHook([string]$Name) {
    $log = Join-Path $stagedRoot "$Name.log"
    $clock = [Diagnostics.Stopwatch]::StartNew()
    & git hook run pre-commit *> $log
    $clock.Stop()
    $script:stagedHookTimings.Add(("{0}={1}ms" -f $Name, $clock.ElapsedMilliseconds))
    return @{ Exit = $LASTEXITCODE; Output = (Get-Content -LiteralPath $log -Raw); Ms = $clock.ElapsedMilliseconds }
}
function Reset-StagedFixture {
    $resolved = [IO.Path]::GetFullPath($stagedFixture)
    Assert ($resolved.StartsWith([IO.Path]::GetFullPath($stagedRoot), [StringComparison]::OrdinalIgnoreCase)) 'Staged-format fixture reset must stay inside its own directory.'
    Push-Location $stagedFixture
    try {
        & git reset --hard --quiet HEAD
        Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must reset to its baseline.'
        & git clean -fdq
        Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must clean untracked files.'
    } finally { Pop-Location }
}
function Assert-StagedUnchanged([string]$Label, [string]$Index, [string]$Worktree) {
    Assert ((Get-StagedIndexSnapshot) -ceq $Index) "$Label must not change the index."
    Assert ((Get-StagedWorktreeSnapshot) -ceq $Worktree) "$Label must not rewrite the working tree."
}

Invoke-GitFixture $stagedFixture {
    & git config user.email 'fixture@example.invalid'
    & git config user.name 'Staged format fixture'
    & git config core.hooksPath .husky
    Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must select its own Husky configuration.'
    foreach ($item in @('.husky', '.editorconfig', '.gitattributes', 'global.json')) {
        Copy-Item -LiteralPath (Join-Path $repoDir $item) -Destination (Join-Path $stagedFixture $item) -Recurse -Force
    }
    New-Item -ItemType Directory -Path (Join-Path $stagedFixture 'tools') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $repoDir 'tools/CheckStagedFormat.ps1') -Destination (Join-Path $stagedFixture 'tools/CheckStagedFormat.ps1') -Force
    $stagedTasks = Get-Content (Join-Path $repoDir '.husky/task-runner.json') -Raw | ConvertFrom-Json
    foreach ($task in $stagedTasks.tasks) { $task.command = $shellExecutable }
    [IO.File]::WriteAllText((Join-Path $stagedFixture '.husky/task-runner.json'), ($stagedTasks | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))

    $projectWithRemove = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="src/**/*.cs" />
    <Compile Remove="src/Tests/**/*.cs" />
    <Compile Remove="src/Opposite.cs" />
  </ItemGroup>
</Project>
'@
    $projectWithoutRemove = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="src/**/*.cs" />
    <Compile Remove="src/Tests/**/*.cs" />
  </ItemGroup>
</Project>
'@
    Write-StagedFile 'AllMatters.csproj' $projectWithRemove
    Write-StagedFile 'src/A.cs' @'
namespace Fixture;

public class A
{
    public int Value;
}
'@
    Write-StagedFile 'src/B.cs' @'
namespace Fixture;

public class B
{
    public int Value;
}
'@
    Write-StagedFile 'src/Opposite.cs' @'
namespace Fixture;

public class Opposite
{
    public int Value;
}
'@
    Write-StagedFile 'src/Tests/Excluded.cs' @'
namespace Fixture;

internal class Excluded
{
    public int Value;
}
'@
    Write-StagedFile 'docs/Note.md' 'baseline'
    & dotnet new sln -n AllMatters --force 2>&1 | Out-Null
    Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must create its solution.'
    & dotnet sln AllMatters.sln add AllMatters.csproj 2>&1 | Out-Null
    Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must add its project to the solution.'
    & git add -A
    Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must stage its baseline.'
    & git commit --quiet --no-verify -m baseline
    Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must create a baseline commit.'

    # Positive: only A and B are staged, both keep unstaged edits, and A is partially staged.
    Write-StagedFile 'src/A.cs' @'
namespace Fixture;

public class A
{
    public int Value;

    public void Staged()
    {
        Value = 1;
    }
}
'@
    & git add -- src/A.cs
    Write-StagedFile 'src/A.cs' @'
namespace Fixture;

public class A
{
    public int Value;

    public void Staged()
    {
        Value = 1;
    }

    public  void  Unstaged( )
    {
        Value=2;
    }
}
'@
    Write-StagedFile 'src/B.cs' @'
namespace Fixture;

public class B
{
    public int Value;

    public void Staged()
    {
        Value = 1;
    }
}
'@
    & git add -- src/B.cs
    Write-StagedFile 'src/B.cs' @'
namespace Fixture;

public class B
{
    public int Value;

    public void Staged()
    {
        Value = 1;
    }

    public  void  Unstaged( )
    {
        Value=2;
    }
}
'@
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'partial-pass'
    Assert ($result.Exit -eq 0) "Formatted staged content with unformatted unstaged edits must pass; log: $stagedRoot/partial-pass.log"
    Assert ($result.Output -match 'Staged C# formatting verified') 'A passing hook must verify staged content.'
    Assert-StagedUnchanged 'A passing hook' $index $work
    Assert (((git diff --name-only) -join ',') -eq 'src/A.cs,src/B.cs') 'Unstaged edits must stay unstaged.'
    'PASS: staged format preserves partial staging'

    # Negative: the index is unformatted while the working tree is formatted.
    Reset-StagedFixture
    Write-StagedFile 'src/A.cs' @'
namespace Fixture;

public class A
{
    public int Value;

    public  void  Staged( )
    {
        Value=1;
    }
}
'@
    & git add -- src/A.cs
    Write-StagedFile 'src/A.cs' @'
namespace Fixture;

public class A
{
    public int Value;

    public void Staged()
    {
        Value = 1;
    }
}
'@
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'index-fail'
    Assert ($result.Exit -ne 0) "Unformatted staged content must fail even when the working tree is formatted; log: $stagedRoot/index-fail.log"
    Assert ($result.Output -match 'not formatted') 'A failing hook must identify unformatted staged content.'
    Assert-StagedUnchanged 'A failing hook' $index $work
    Assert (((git diff --name-only) -join ',') -eq 'src/A.cs') 'A formatted working-tree edit must stay unstaged.'
    'PASS: staged format checks the index, not the working tree'

    # Positive and negative: a staged path containing a space.
    Reset-StagedFixture
    Write-StagedFile 'src/With Space/Spaced.cs' @'
namespace Fixture;

public class Spaced
{
    public  int  Value ;
}
'@
    & git add -- 'src/With Space/Spaced.cs'
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'space-fail'
    Assert ($result.Exit -ne 0) "An unformatted staged file with spaces must fail; log: $stagedRoot/space-fail.log"
    Assert-StagedUnchanged 'A spaced-path failure' $index $work
    Write-StagedFile 'src/With Space/Spaced.cs' @'
namespace Fixture;

public class Spaced
{
    public int Value;
}
'@
    & git add -- 'src/With Space/Spaced.cs'
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'space-pass'
    Assert ($result.Exit -eq 0) "A formatted staged file with spaces must pass; log: $stagedRoot/space-pass.log"
    Assert-StagedUnchanged 'A spaced-path pass' $index $work
    'PASS: staged format handles paths with spaces'

    # A staged deletion has no index blob and must not fail.
    Reset-StagedFixture
    & git rm --quiet -- src/B.cs
    Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must stage the deletion.'
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'delete'
    Assert ($result.Exit -eq 0) "A staged C# deletion must pass; log: $stagedRoot/delete.log"
    Assert-StagedUnchanged 'A deletion-only hook' $index $work
    'PASS: staged format skips deletions'

    # No staged C# at all.
    Reset-StagedFixture
    Write-StagedFile 'docs/Note.md' 'changed'
    & git add -- docs/Note.md
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'no-csharp'
    Assert ($result.Exit -eq 0) "A commit without staged C# must pass; log: $stagedRoot/no-csharp.log"
    Assert-StagedUnchanged 'A no-C# hook' $index $work
    'PASS: staged format allows commits without C#'

    # Scope: the index project removes test sources, matching the previous dotnet format scope.
    Reset-StagedFixture
    Write-StagedFile 'src/Tests/Excluded.cs' @'
namespace Fixture;

internal class Excluded
{
    public  int  Value ;
}
'@
    & git add -- src/Tests/Excluded.cs
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'out-of-scope'
    Assert ($result.Exit -eq 0) "Staged sources outside the format project keep the previous scope; log: $stagedRoot/out-of-scope.log"
    Assert ($result.Output -match 'verified against AllMatters.sln') 'The solution still verifies staged C# outside its projects.'
    Assert-StagedUnchanged 'A scoped hook' $index $work
    'PASS: staged format preserves the dotnet format scope'

    # A staged new file whose working-tree copy is deleted must still be checked.
    Reset-StagedFixture
    Write-StagedFile 'src/Gone.cs' @'
namespace Fixture;

public class Gone
{
    public  int  Value ;
}
'@
    & git add -- src/Gone.cs
    Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must stage the new file.'
    Remove-Item -LiteralPath (Join-Path $stagedFixture 'src/Gone.cs') -Force
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'staged-deleted'
    Assert ($result.Exit -ne 0) "A staged bad file deleted from the working tree must fail; log: $stagedRoot/staged-deleted.log"
    Assert ($result.Output -match 'src/Gone\.cs') 'The failure must name the staged file that no longer exists in the working tree.'
    Assert-StagedUnchanged 'A staged-deletion check' $index $work
    'PASS: staged content is checked after the working-tree file is removed'

    # The index project excludes Opposite while the unstaged working-tree project includes it.
    Reset-StagedFixture
    Write-StagedFile 'AllMatters.csproj' $projectWithoutRemove
    Write-StagedFile 'src/Opposite.cs' @'
namespace Fixture;

public class Opposite
{
    public  int  Value ;
}
'@
    & git add -- src/Opposite.cs
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'index-excludes'
    Assert ($result.Exit -eq 0) "The index project's exclusion must keep the unstaged working-tree include from failing; log: $stagedRoot/index-excludes.log"
    Assert-StagedUnchanged 'An index-excludes check' $index $work
    'PASS: an unstaged project include does not widen the index scope'

    # The index project includes Opposite while the unstaged working-tree project excludes it.
    Reset-StagedFixture
    Write-StagedFile 'AllMatters.csproj' $projectWithoutRemove
    & git add -- AllMatters.csproj
    Assert ($LASTEXITCODE -eq 0) 'Staged-format fixture must stage the project include.'
    Write-StagedFile 'AllMatters.csproj' $projectWithRemove
    Write-StagedFile 'src/Opposite.cs' @'
namespace Fixture;

public class Opposite
{
    public  int  Value ;
}
'@
    & git add -- src/Opposite.cs
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'index-includes'
    Assert ($result.Exit -ne 0) "The index project's include must fail even when the working-tree project excludes the file; log: $stagedRoot/index-includes.log"
    Assert ($result.Output -match 'src/Opposite\.cs') 'The failure must name the file included by the index project.'
    Assert-StagedUnchanged 'An index-includes check' $index $work
    'PASS: an unstaged project exclusion does not narrow the index scope'

    # Only A is staged; B has a completely unstaged unformatted change.
    Reset-StagedFixture
    Write-StagedFile 'src/A.cs' @'
namespace Fixture;

public class A
{
    public int Value;

    public void Staged()
    {
        Value = 1;
    }
}
'@
    & git add -- src/A.cs
    Write-StagedFile 'src/B.cs' @'
namespace Fixture;

public class B
{
    public int Value;

    public  void  Unstaged( )
    {
        Value=2;
    }
}
'@
    $index = Get-StagedIndexSnapshot
    $work = Get-StagedWorktreeSnapshot
    $result = Invoke-StagedHook 'a-staged-b-unstaged'
    Assert ($result.Exit -eq 0) "A fully unstaged file must not be checked or rejected; log: $stagedRoot/a-staged-b-unstaged.log"
    Assert-StagedUnchanged 'An A-staged/B-unstaged check' $index $work
    Assert (((git diff --name-only) -join ',') -eq 'src/B.cs') 'The unstaged B edit must stay unstaged.'
    'PASS: a fully unstaged file is ignored'

    "Staged format hook timings: $($script:stagedHookTimings -join '; ')"
}

$requiresRoot = if ($env:ALLMATTERS_REQUIRES_ROOT) { $env:ALLMATTERS_REQUIRES_ROOT } else { Join-Path $repoDir 'tools' }
foreach ($name in @('Test.ps1', 'Check.ps1')) {
    $ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $requiresRoot $name), [ref]$null, [ref]$null)
    # Verifies the #Requires declaration only, not the 5.1 runtime refusal.
    $required = $ast.ScriptRequirements.RequiredPSVersion
    Assert ($null -ne $required -and $required.Major -ge 7) "$name must declare #Requires -Version 7 so Windows PowerShell 5.1 refuses to run it."
    "PASS: $name requires PowerShell 7"
}
"Workflow tests passed. Logs: $fixtureRoot"
exit 0
