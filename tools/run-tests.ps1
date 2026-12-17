<#
.SYNOPSIS
    Runs the test suites gently: fewer tests at once and at below-normal priority, so the computer stays usable.

.DESCRIPTION
    xUnit runs as many tests at once as there are processor cores, and the PostgreSQL suite makes the database server
    work as hard, which can freeze the machine. This caps the tests running at once (-Threads, default a quarter of
    the cores; 12 for PostgreSQL, whose tests spend most of their time waiting on the database server) and starts the
    run at below-normal priority (the test host inherits it). Exits 1 if any test failed, going by the results files
    as well as dotnet's exit code, if a batch didn't finish, and if no tests ran at all.

    Checkpoints (2026-12-01): the integration test classes run in -Batches batches (default 3), each its own
    dotnet test with a trx file, balanced by class time (tools/test-batches.ps1; a class the times file doesn't list
    goes to the lightest batch). After each batch its classes, counts and failed tests go in
    <Results>\<suite>.checkpoint.json. -Resume reads it and runs only the classes that never finished and those with
    a failed test; Domain.Tests run once, and again only if they failed. Each batch pays the template databases' setup
    (about a minute), so 3 is the default: two extra minutes on a whole run, and a stop costs at most a third of it.
    -Part n -Parts m runs one of m parts (CI runs 3 at once, each on its own machine, with its own checkpoint
    <suite>-part<n>.checkpoint.json); the parts come from tools\test-times.json (PostgreSQL: test-times.postgres.json)
    alone, so every machine agrees.
    -ResumeFrom <folder> (CI, on a re-run) resumes the newest checkpoint of the same suite and part found under the
    folder, unless it finished with every test passed; without one it starts afresh.
    -HangTimeout (CI: 15m) stops a test running longer and names it (dotnet test --blame-hang-timeout); its batch
    doesn't finish, so -Resume runs it again.

    The whole run (the build, the test host and what it starts, such as the headless browser) is also kept to
    -CpuPercent of the processors (default 85, so 20 of 24 threads stay busy at most and the last cores are left
    alone), and the default caps above are lowered by the same share (decided 2026-11-13, after a blue screen at the
    end of a full run). Two runs at once share the same processors, so together they stay within it too.

    -Postgres runs on the test-only server of tools/pgtest.ps1 (-Server Fast, the default since 2026-11-13: port
    5433, nothing waits for the disk, started here within the same processors and priority, and left running for
    the next run). Copying and dropping a database per test on an ordinary server, which flushes every write, took
    most of a full run's 45 minutes. -Server Env uses OPENBOOK_TEST_POSTGRES from .env or the environment instead.

    After each run the time each test class took goes in artifacts\test-times\<suite>.json, and the next run starts
    the slowest classes first (OPENBOOK_TEST_TIMES, read by SlowestFirst in the integration tests); without that file
    it uses tools\test-times.json (PostgreSQL: tools\test-times.postgres.json), kept in the repository for CI.

    -Changed runs only the test classes that run code changed since -Base (default master: committed, uncommitted
    and new files), going by the map tools/build-test-map.ps1 makes; see tools/changed-tests.ps1 for the rules. It
    runs everything when the change is too wide or the map can't tell. Run both full suites before pushing anyway.

.EXAMPLE
    powershell -File tools/run-tests.ps1                      # SQLite: every test project
    powershell -File tools/run-tests.ps1 -Postgres            # the integration suite on PostgreSQL (.env loaded)
    powershell -File tools/run-tests.ps1 -Postgres -EnvFile ..\..\..\.env    # from a worktree
    powershell -File tools/run-tests.ps1 -Filter "FullyQualifiedName~InviteTests" -Threads 2
    powershell -File tools/run-tests.ps1 -Postgres -Changed  # only the classes that run what changed since master
    powershell -File tools/run-tests.ps1 -Resume              # carry on from the checkpoint of a run that stopped
    powershell -File tools/run-tests.ps1 -Part 2 -Parts 3 -HangTimeout 15m    # as CI runs its second part
    dotnet build; then both suites at once, neither building (two builds at once lock each other's files):
    powershell -File tools/run-tests.ps1 -NoBuild    and, in a second window,    powershell -File tools/run-tests.ps1 -Postgres -NoBuild
#>
param(
    [switch]$Postgres,
    [switch]$NoBuild,
    [int]$Threads = 0,
    [string]$Filter,
    [string]$EnvFile,
    [ValidateSet('Fast', 'Env')][string]$Server = 'Fast',
    [switch]$Changed,
    [string]$Base = 'master',
    [ValidateRange(10, 100)][int]$CpuPercent = 85,
    [string]$Results = (Join-Path ([IO.Path]::GetTempPath()) 'openbook-test-results'),
    [switch]$Resume,
    [ValidateRange(1, 20)][int]$Batches = 3,
    [ValidateRange(1, 20)][int]$Part = 1,
    [ValidateRange(1, 20)][int]$Parts = 1,
    [string]$ResumeFrom,
    [string]$HangTimeout
)
if ($Part -gt $Parts) { throw "-Part $Part is more than -Parts $Parts." }

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$name = if ($Postgres) { 'postgres' } else { 'sqlite' }
$cores = [Environment]::ProcessorCount
$share = $CpuPercent / 100.0
# Processors the run may use: the first ones, leaving the rest free (at least one used, and one free when there are 4+).
$usable = [Math]::Max(1, [Math]::Min([int][Math]::Floor($cores * $share), $(if ($cores -ge 4) { $cores - 1 } else { $cores })))
if ($Threads -le 0) {
    $full = if ($Postgres) { [Math]::Min(12, $cores) } else { [Math]::Max(2, [int]($cores / 4)) }
    $Threads = [Math]::Max(2, [int][Math]::Floor($full * $share))
}
# Set on this process first: what it starts (the build, the test host, the test server) inherits both.
$self = [System.Diagnostics.Process]::GetCurrentProcess()
if ($usable -lt $cores) { $self.ProcessorAffinity = [IntPtr]([long][Math]::Pow(2, $usable) - 1) }
$self.PriorityClass = 'BelowNormal'

if ($Postgres) {
    # .env (gitignored) holds the connection strings: KEY="value" lines, never printed.
    # Without one, the variables may already be set (the CI workflow sets them).
    $envFile = if ($EnvFile) { $EnvFile } else { Join-Path $root '.env' }
    $lines = @()
    if (Test-Path $envFile) { $lines = Get-Content $envFile }
    elseif ($Server -eq 'Env' -and -not $env:OPENBOOK_TEST_POSTGRES) { throw "No .env beside the solution and OPENBOOK_TEST_POSTGRES isn't set: -Server Env needs it." }
    foreach ($line in $lines) {
        # Values may be in single or double quotes (they hold ';'), as a shell's ". ./.env" reads them.
        if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') {
            $value = $Matches[2]
            if ($value.Length -ge 2 -and ($value[0] -eq '"' -or $value[0] -eq "'") -and $value[-1] -eq $value[0]) { $value = $value.Substring(1, $value.Length - 2) }
            [Environment]::SetEnvironmentVariable($Matches[1], $value, 'Process')
        }
    }
    if ($Server -eq 'Fast') {
        & (Join-Path $PSScriptRoot 'pgtest.ps1') start -CpuPercent $CpuPercent | Write-Host
        $env:OPENBOOK_TEST_POSTGRES = (Get-Content (Join-Path $root 'artifacts\pgtest\connection.txt') -Raw).Trim()
        # Copying the template's files beats writing every block to the log (0.46 s a copy against 1.23 s) once
        # checkpoints cost nothing; on an ordinary server it's the other way round (LedgerDatabase.CopyStrategy).
        $env:OPENBOOK_TEST_PG_COPY = 'FILE_COPY'
    }
    $env:OPENBOOK_TEST_ALL_ON_POSTGRES = '1'
}


Add-Type -IgnoreWarnings -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class OpenBookProcessList
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public uint Size, Usage, Id;
        public IntPtr HeapId;
        public uint ModuleId, Threads, ParentId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    public sealed class Item
    {
        public int Id;
        public int ParentId;
        public string Name;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool First(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Next(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    /// <summary>What the given process started, and what that started, nearest first.</summary>
    public static Item[] Under(int root)
    {
        var all = new List<Item>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) return new Item[0];
        try
        {
            var entry = new Entry();
            entry.Size = (uint)Marshal.SizeOf(typeof(Entry));
            for (var more = First(snapshot, ref entry); more; more = Next(snapshot, ref entry))
                all.Add(new Item { Id = (int)entry.Id, ParentId = (int)entry.ParentId, Name = entry.File });
        }
        finally { CloseHandle(snapshot); }

        var found = new List<Item>();
        var seen = new HashSet<int> { root, 0 };
        var queue = new Queue<int>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            foreach (var item in all)
            {
                if (item.ParentId != parent || !seen.Add(item.Id)) continue;
                found.Add(item);
                queue.Enqueue(item.Id);
            }
        }
        return found.ToArray();
    }
}
'@

. (Join-Path $PSScriptRoot 'test-batches.ps1')
$null = New-Item -ItemType Directory -Force -Path $Results
$tag = if ($Parts -gt 1) { "$name-part$Part" } else { $name }
$checkpointFile = Join-Path $Results "$tag.checkpoint.json"

# Slowest classes first: this computer's times from earlier runs, else the repository's (PostgreSQL has its own, as
# its classes take different times: tools/test-times.postgres.json).
$timesFile = Join-Path $root "artifacts\test-times\$name.json"
$repoTimes = Join-Path $PSScriptRoot $(if ($Postgres) { 'test-times.postgres.json' } else { 'test-times.json' })
$env:OPENBOOK_TEST_TIMES = if (Test-Path $timesFile) { $timesFile } else { $repoTimes }
# The batches come from the repository's times with this computer's on top (a filtered run saves only the classes it
# ran, so the local file alone would leave the rest unlisted); parts from the repository's alone, so every part (each
# on its own machine) agrees.
$planTimes = Read-TestTimes $repoTimes
if ($Parts -eq 1 -and (Test-Path $timesFile)) { $local = Read-TestTimes $timesFile; foreach ($key in $local.Keys) { $planTimes[$key] = $local[$key] } }

if ($Changed) {
    $selection = & (Join-Path $PSScriptRoot 'changed-tests.ps1') -Base $Base -Postgres:$Postgres
    if ($selection.Filter) {
        Write-Host "Changed since ${Base}: $($selection.Reason)"
        $Filter = if ($Filter) { "($($selection.Filter))&($Filter)" } else { $selection.Filter }
    }
    elseif ($selection.Nothing) { Write-Host "Changed since ${Base}: $($selection.Reason). No tests to run."; exit 0 }
    else { Write-Host "Changed since ${Base}: $($selection.Reason). Running everything." }
}
if (-not $Filter) { $Filter = '' }

$commit = try { [string](& git -C $root rev-parse --short HEAD 2>$null) } catch { '' }
function Get-ShortNames($list) { @($list | ForEach-Object { $_ -replace '^OpenBook\.Integration\.Tests\.', '' }) -join ', ' }

# -ResumeFrom (CI, on a re-run): the newest checkpoint of this suite and part under the folder (earlier attempts'
# artifacts), resumed unless it finished with every test passed, when the run starts afresh as asked.
if ($ResumeFrom) {
    $newest = @(Get-ChildItem -Path $ResumeFrom -Recurse -Filter "$tag.checkpoint.json" -ErrorAction SilentlyContinue |
        ForEach-Object { [pscustomobject]@{ File = $_.FullName; Saved = (Get-Content $_.FullName -Raw | ConvertFrom-Json) } } |
        Sort-Object { $_.Saved.updated } | Select-Object -Last 1)
    if ($newest.Count -eq 0) { Write-Host "No earlier checkpoint in $ResumeFrom, so the run starts afresh." }
    elseif ($newest[0].Saved.complete -and @($newest[0].Saved.failures | Where-Object { $_ }).Count -eq 0) {
        Write-Host "The earlier checkpoint ($($newest[0].File), $($newest[0].Saved.runId)) finished with every test passed, so the run starts afresh."
    }
    else {
        if ((Resolve-Path $newest[0].File).Path -ne [IO.Path]::GetFullPath($checkpointFile)) { Copy-Item -Path $newest[0].File -Destination $checkpointFile -Force }
        Write-Host "Resuming the earlier checkpoint $($newest[0].File) ($($newest[0].Saved.runId))."
        $Resume = $true
    }
}

# The checkpoint: what this run (and the runs it resumed) finished, so a run that stops can carry on where it was.
if ($Resume) {
    if (-not (Test-Path $checkpointFile)) {
        Write-Host "There's no checkpoint to resume ($checkpointFile). Run without -Resume to start afresh."
        exit 2
    }
    $saved = Get-Content $checkpointFile -Raw | ConvertFrom-Json
    $mismatch = @()
    if ($saved.suite -ne $name) { $mismatch += "the $($saved.suite) suite, not $name" }
    if ([int]$saved.part -ne $Part -or [int]$saved.parts -ne $Parts) { $mismatch += "part $($saved.part) of $($saved.parts), not $Part of $Parts" }
    if ([string]$saved.filter -ne $Filter) { $mismatch += "the filter '$($saved.filter)', not '$Filter'" }
    if ($mismatch.Count -gt 0) {
        Write-Host "The checkpoint $checkpointFile is for $($mismatch -join ' and '), so it can't be resumed. Run with the same options, or without -Resume to start afresh."
        exit 2
    }
    $state = @{
        version = 1; suite = $name; part = $Part; parts = $Parts; filter = $Filter; commit = [string]$saved.commit; started = [string]$saved.started
        known = [string[]]@($saved.known); classes = [string[]]@($saved.classes); catchAll = [bool]$saved.catchAll; catchAllDone = [bool]$saved.catchAllDone
        hasDomain = [bool]$saved.hasDomain; domain = $saved.domain; finished = @{}; failures = @($saved.failures | Where-Object { $_ }); batches = @($saved.batches | Where-Object { $_ }); complete = $false
    }
    foreach ($entry in @($saved.finished)) {
        if ($entry) { $state.finished[$entry.class] = [ordered]@{ class = [string]$entry.class; ran = [int]$entry.ran; failed = [int]$entry.failed; seconds = [double]$entry.seconds } }
    }
    # Notes about batches that didn't finish go: their classes run again now, and a new note is made if they stop again.
    $state.failures = @($state.failures | Where-Object { $_.scope -ne 'run' })
    if ($commit -and $state.commit -and $commit -ne $state.commit) { Write-Host "Note: the checkpoint was made at commit $($state.commit); this is $commit." }
}
else {
    $plan = @(New-TestPlan -Times $planTimes -Parts $Parts -Batches $Batches)
    $mine = @($plan | Where-Object Part -eq $Part)
    $state = @{
        version = 1; suite = $name; part = $Part; parts = $Parts; filter = $Filter; commit = [string]$commit; started = (Get-Date).ToUniversalTime().ToString('o')
        known = [string[]]@($planTimes.Keys | Sort-Object); classes = [string[]]@($mine | ForEach-Object { $_.Classes } | Sort-Object)
        catchAll = (@($mine | Where-Object CatchAll).Count -gt 0); catchAllDone = $false
        hasDomain = (-not $Postgres -and $Part -eq 1); domain = $null; finished = @{}; failures = @(); batches = @(); complete = $false
    }
}

function Save-Checkpoint {
    $copy = [ordered]@{}
    foreach ($key in ($state.Keys | Sort-Object)) { $copy[$key] = $state[$key] }
    $copy.finished = @($state.finished.Keys | Sort-Object | ForEach-Object { $state.finished[$_] })
    $copy.updated = (Get-Date).ToUniversalTime().ToString('o')
    $copy.runId = if ($env:GITHUB_RUN_ID) { "$($env:GITHUB_RUN_ID) attempt $($env:GITHUB_RUN_ATTEMPT)" } else { $env:COMPUTERNAME }
    Set-Content -Path $checkpointFile -Value (ConvertTo-Json -InputObject $copy -Depth 6) -Encoding utf8
}

# What's still to run: everything at first; on -Resume the classes that never finished, those with a failed test and,
# while it hasn't run to the end, the catch-all batch (classes the times file doesn't list).
$passed = @($state.finished.Values | Where-Object { $_.failed -eq 0 } | ForEach-Object { $_.class })
$failedClasses = @($state.finished.Values | Where-Object { $_.failed -gt 0 } | ForEach-Object { $_.class } | Sort-Object)
$catchAllDue = $state.catchAll -and -not $state.catchAllDone
$runDomain = $state.hasDomain -and ($null -eq $state.domain -or [int]$state.domain.failed -gt 0)
$known = [string[]]$state.known
if ($Resume) {
    $rest = @{}
    $partSeconds = 0.0
    foreach ($class in $state.classes) {
        $seconds = if ($planTimes.ContainsKey($class)) { [double]$planTimes[$class] } else { 1.0 }
        $partSeconds += [Math]::Max(1.0, $seconds)
        if ($passed -notcontains $class) { $rest[$class] = $seconds }
    }
    # An unlisted class that failed in the catch-all batch runs again by name.
    $extra = [string[]]@($failedClasses | Where-Object { $state.classes -notcontains $_ })
    $known = [string[]]@($known + $extra)
    $batchesToRun = @()
    if ($rest.Count + $extra.Count -gt 0 -or $catchAllDue) {
        $restSeconds = 0.0
        foreach ($value in $rest.Values) { $restSeconds += [Math]::Max(1.0, $value) }
        $count = [Math]::Max(1, [Math]::Min($Batches, [int][Math]::Ceiling($Batches * $restSeconds / [Math]::Max(1.0, $partSeconds))))
        $batchesToRun = @(New-TestPlan -Times $rest -Parts 1 -Batches $count -Extra $extra -CatchAll $catchAllDue)
    }
    $never = @($rest.Keys | Where-Object { -not $state.finished.ContainsKey($_) } | Sort-Object)
    Write-Host "Resuming $checkpointFile (started $($state.started)):"
    Write-Host "  skipping $($passed.Count) class(es) that finished and passed$(if ($state.hasDomain -and -not $runDomain) { ', and Domain.Tests' })"
    if ($failedClasses.Count) { Write-Host "  running again $($failedClasses.Count) with a failed test: $(Get-ShortNames $failedClasses)" }
    if ($never.Count) { Write-Host "  running $($never.Count) that never finished: $(Get-ShortNames $never)" }
    if ($catchAllDue) { Write-Host "  running any class the times file doesn't list (its batch never finished)" }
    if ($runDomain) { Write-Host '  running Domain.Tests again' }
    if ($batchesToRun.Count -eq 0 -and -not $runDomain) { Write-Host "  Nothing is left to run: the checkpoint's results stand." }
}
else {
    $batchesToRun = @($mine)
    Save-Checkpoint
}

# Runs dotnet with the given arguments at below-normal priority (and what it starts, as long as it runs). With a trx
# prefix, it also watches for the results file: some CI runs (2026-11-19, 2026-11-24) passed every test and then never
# ended, until the job's time limit, because something dotnet waits for at the end can stay. Once the results file is in,
# the run gets $EndMinutes more; then what's left of it is listed and stopped, and the results file decides.
$EndMinutes = 3
function Invoke-DotNet([string[]]$arguments, [string]$trxPrefix) {
    # Windows PowerShell joins the arguments with spaces, so quote any that contain one.
    $quoted = $arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
    $started = Get-Date
    $process = Start-Process -FilePath 'dotnet' -ArgumentList $quoted -WorkingDirectory $root -NoNewWindow -PassThru
    # Windows PowerShell only gives a -PassThru process an ExitCode if its handle was asked for while it ran.
    $null = $process.Handle
    $process.PriorityClass = 'BelowNormal'
    $lowered = @{}
    $finishedAt = $null
    $stopped = $false
    while (-not $process.WaitForExit(3000)) {
        if (-not $trxPrefix) { }
        elseif ($null -eq $finishedAt) {
            $done = @(Get-ChildItem -Path $Results -Filter "${trxPrefix}_*.trx" -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $started -and $_.Length -gt 0 })
            if ($done.Count -ge 1) { $finishedAt = Get-Date }
        }
        elseif (((Get-Date) - $finishedAt).TotalMinutes -ge $EndMinutes) {
            $note = "The tests finished $EndMinutes minutes ago but dotnet test didn't end, so it was stopped; the results file decides."
            Write-Host $note
            if ($env:GITHUB_ACTIONS) { Write-Host "::warning::$note" }
            # Only what started after the run did is stopped, so a process number used again can't make a stranger's one of ours.
            $left = @([OpenBookProcessList]::Under($process.Id))
            Write-Host "  still running: $($process.Id) dotnet test"
            foreach ($item in $left) { Write-Host "  still running: $($item.Id) (parent $($item.ParentId)) $($item.Name)" }
            # Nearest first, so nothing is left to start another.
            foreach ($id in @($process.Id) + @($left | ForEach-Object { $_.Id })) {
                try {
                    $rest = [System.Diagnostics.Process]::GetProcessById($id)
                    if ($rest.StartTime -ge $process.StartTime) { $rest.Kill() }
                }
                catch { }
            }
            $stopped = $true
            $null = $process.WaitForExit(30000)
            break
        }
        # The build's worker processes and the test host set their own priority back to normal (the processors limit
        # holds), so every few seconds anything this run started is put back to below normal while it lasts.
        try {
            foreach ($item in [OpenBookProcessList]::Under($process.Id)) {
                if ($lowered.ContainsKey($item.Id)) { continue }
                try {
                    $child = [System.Diagnostics.Process]::GetProcessById($item.Id)
                    if ($child.PriorityClass -eq 'Normal') { $child.PriorityClass = 'BelowNormal' }
                    $lowered[$item.Id] = $true
                }
                catch { }
            }
        }
        catch { }
    }
    [pscustomobject]@{ Code = $(if ($stopped) { 0 } else { $process.ExitCode }); Stopped = $stopped; Started = $started; Minutes = ((Get-Date) - $started).TotalMinutes }
}

# Reads a batch's results file: the counts, each class's tests and time, the failed tests, and anything that stopped
# the run itself (a crash, or a test stopped by --blame-hang-timeout).
function Read-Results([string]$trxPrefix, [datetime]$since) {
    $result = [pscustomobject]@{ Found = $false; Ran = 0; Failed = 0; Classes = @{}; Failures = @(); Errors = @(); Stuck = @() }
    $files = @(Get-ChildItem -Path $Results -Filter "${trxPrefix}_*.trx" -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $since -and $_.Length -gt 0 })
    foreach ($file in $files) {
        $result.Found = $true
        $document = New-Object System.Xml.XmlDocument
        $document.Load($file.FullName)
        $summary = $document.DocumentElement.ResultSummary
        $counters = $summary.Counters
        $result.Failed += [int]$counters.failed + [int]$counters.error + [int]$counters.timeout + [int]$counters.aborted
        $result.Ran += [int]$counters.total
        foreach ($info in $document.GetElementsByTagName('RunInfo')) {
            if ($info.outcome -eq 'Error' -or $info.outcome -eq 'Failed') {
                $text = ($info.InnerText -split "`r?`n" | Where-Object { $_.Trim() }) -join ' '
                if ($text.Length -gt 600) { $text = $text.Substring(0, 600) + '...' }
                $result.Errors += $text
            }
        }
        $classOf = @{}
        foreach ($test in $document.GetElementsByTagName('UnitTest')) { $classOf[$test.id] = [string]$test.TestMethod.className }
        foreach ($item in $document.GetElementsByTagName('UnitTestResult')) {
            $class = $classOf[$item.testId]
            if (-not $class) { continue }
            if (-not $result.Classes.ContainsKey($class)) { $result.Classes[$class] = [ordered]@{ class = $class; ran = 0; failed = 0; seconds = 0.0 } }
            $entry = $result.Classes[$class]
            if ($item.outcome -ne 'NotExecuted') { $entry.ran++ }
            # From start to end, which includes each test's own database and app, not just its body.
            if ($item.startTime -and $item.endTime) {
                $entry.seconds += ([DateTimeOffset]::Parse($item.endTime) - [DateTimeOffset]::Parse($item.startTime)).TotalSeconds
            }
            if ($item.outcome -ne 'Passed' -and $item.outcome -ne 'NotExecuted') {
                $entry.failed++
                $message = $item.GetElementsByTagName('Message') | Select-Object -First 1
                $first = if ($message) { ($message.InnerText -split "`r?`n")[0] } else { $item.outcome }
                if ($first.Length -gt 300) { $first = $first.Substring(0, 300) + '...' }
                $result.Failures += [ordered]@{ class = $class; name = [string]$item.testName; message = $first }
            }
        }
    }
    # A test host stopped by --blame-hang-timeout (or a crash) leaves a sequence file naming the tests it was running.
    $seen = @{}
    foreach ($file in @(Get-ChildItem -Path $Results -Recurse -Filter 'Sequence_*.xml' -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $since })) {
        try {
            $document = New-Object System.Xml.XmlDocument
            $document.Load($file.FullName)
            foreach ($test in $document.GetElementsByTagName('Test')) {
                if ($test.Completed -ne 'False' -or $seen.ContainsKey($test.Name)) { continue }
                $seen[$test.Name] = $true
                $class = $test.Name.Substring(0, [Math]::Max(0, $test.Name.LastIndexOf('.')))
                $why = if ($HangTimeout) { "it was running when the test host was stopped: a test ran longer than $HangTimeout (--blame-hang-timeout), or the host crashed" } else { 'it was running when the test host crashed' }
                $result.Failures += [ordered]@{ class = $class; name = [string]$test.Name; message = $why }
                $result.Stuck += [string]$test.Name
            }
        }
        catch { }
    }
    return $result
}

# This batch's class times replace those of the same classes from earlier runs (a filtered run keeps the rest).
function Save-ClassTimes($classes) {
    if ($classes.Count -eq 0) { return }
    try {
        $times = [ordered]@{}
        if (Test-Path $timesFile) {
            (Get-Content $timesFile -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $times[$_.Name] = [double]$_.Value }
        }
        foreach ($entry in $classes.Values) { $times[$entry.class] = [Math]::Round($entry.seconds, 1) }
        $sorted = [ordered]@{}
        foreach ($key in ($times.Keys | Sort-Object)) { $sorted[$key] = $times[$key] }
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $timesFile)
        Set-Content -Path $timesFile -Value ($sorted | ConvertTo-Json) -Encoding utf8
    }
    catch { Write-Host "Couldn't save the class times ($timesFile): $($_.Exception.Message)" }
}

$hang = if ($HangTimeout) { @('--blame-hang-timeout', $HangTimeout, '--blame-hang-dump-type', 'none') } else { @() }
$integration = 'tests/OpenBook.Integration.Tests'
$domainProject = 'tests/OpenBook.Domain.Tests'
Write-Host "Running the $name tests$(if ($Parts -gt 1) { ", part $Part of $Parts" }): $($batchesToRun.Count) batch(es) of integration tests$(if ($runDomain) { ' and Domain.Tests' }), at most $Threads at once, on $usable of $cores processors, at below-normal priority. Results: $Results\$tag-*.trx (one per batch); checkpoint: $checkpointFile"

# One build first (a build server started earlier wouldn't keep to the processors, so this one uses none); the batches don't build.
if (-not $NoBuild -and ($batchesToRun.Count -gt 0 -or $runDomain)) {
    $projects = @()
    if ($batchesToRun.Count -gt 0) { $projects += $integration }
    if ($runDomain) { $projects += $domainProject }
    foreach ($project in $projects) {
        $build = Invoke-DotNet @('build', $project, '-nologo', '-v', 'q', '--disable-build-servers') ''
        if ($build.Code -ne 0) { Write-Host "The build of $project failed (exit code $($build.Code))."; exit 1 }
    }
}

# Each batch is its own dotnet test, so each pays the template databases' setup (about a minute) once; what a batch
# finished goes in the checkpoint as soon as it ends.
$jobs = @()
if ($runDomain) { $jobs += [pscustomobject]@{ Label = 'Domain.Tests'; Project = $domainProject; Filter = $Filter; Prefix = "$tag-domain"; Batch = $null } }
$number = 0
foreach ($batch in $batchesToRun) {
    $number++
    $own = Get-BatchFilter -Batch $batch -Known $known
    $combined = if ($own -and $Filter) { "($Filter)&($own)" } elseif ($own) { $own } else { $Filter }
    $what = "$($batch.Classes.Count) class(es)$(if ($batch.CatchAll) { ' and any the times file doesn''t list' })$(if (-not $Filter) { ", about $([Math]::Round($batch.Seconds / 60)) test-minutes" })"
    $jobs += [pscustomobject]@{ Label = "Batch $number of $($batchesToRun.Count) ($what)"; Project = $integration; Filter = $combined; Prefix = "$tag-batch$number"; Batch = $batch }
}
$thisRun = 0
$stoppedBatches = @()
$monitorSince = Get-Date
foreach ($job in $jobs) {
    Write-Host ''
    Write-Host "$($job.Label)..."
    $arguments = @('test', $job.Project, '--no-build', '-nologo', '-v', 'q', '--logger', "trx;LogFilePrefix=$($job.Prefix)", '--results-directory', $Results)
    if ($job.Filter) { $arguments += @('--filter', $job.Filter) }
    $arguments += $hang
    $arguments += @('--', "xUnit.MaxParallelThreads=$Threads")
    $run = Invoke-DotNet $arguments $job.Prefix
    $outcome = Read-Results $job.Prefix $run.Started
    $thisRun += $outcome.Ran

    # A batch finished when its results file is in, nothing stopped the run itself, and dotnet's exit code fits the results.
    $note = ''
    if (-not $outcome.Found) { $note = "dotnet test ended (exit code $($run.Code)) without a results file" }
    elseif ($outcome.Errors.Count -gt 0) { $note = $outcome.Errors -join ' | ' }
    if ($outcome.Stuck.Count -gt 0) { $note = "$(if ($note) { "$note. " })Still running when it stopped: $($outcome.Stuck -join ', ')" }
    elseif ($run.Code -ne 0 -and $outcome.Failed -eq 0) { $note = "dotnet test ended with exit code $($run.Code) and no failed test" }

    # Failures of the classes that ran replace those they had before; a class that ran again and passed loses its old ones.
    $isDomain = $null -eq $job.Batch
    $ranClasses = @($outcome.Classes.Keys)
    $state.failures = @($state.failures | Where-Object { $ranClasses -notcontains $_.class -and -not ($isDomain -and -not $note -and $_.scope -eq 'domain') })
    foreach ($failure in $outcome.Failures) { $failure.scope = $(if ($isDomain) { 'domain' } else { 'integration' }); $state.failures += $failure }
    if ($note) {
        $stoppedBatches += "$($job.Label): $note"
        $state.failures += [ordered]@{ class = ''; scope = 'run'; name = "$($job.Label) didn't finish"; message = $note }
    }
    elseif ($isDomain) { $state.domain = [ordered]@{ ran = $outcome.Ran; failed = $outcome.Failed } }
    else {
        foreach ($class in $job.Batch.Classes) { $state.finished[$class] = [ordered]@{ class = $class; ran = 0; failed = 0; seconds = 0.0 } }
        foreach ($entry in $outcome.Classes.Values) { $state.finished[$entry.class] = $entry }
        if ($job.Batch.CatchAll) { $state.catchAllDone = $true }
    }
    $state.batches += [ordered]@{ label = $job.Label; started = $run.Started.ToUniversalTime().ToString('o'); minutes = [Math]::Round($run.Minutes, 1); ran = $outcome.Ran; failed = $outcome.Failed; finished = (-not $note); note = $note }
    Save-Checkpoint
    if (-not $isDomain) { Save-ClassTimes $outcome.Classes }
    # Classes the times file doesn't list all land in the catch-all batch, which then runs long (on 2026-12-01, 46 of them
    # made one CI part take 40 minutes against 11 and 22): say so, so tools/test-times.json gets refreshed.
    if ($job.Batch -and $job.Batch.CatchAll) {
        $unlisted = @($outcome.Classes.Values | Where-Object { $_.ran -gt 0 -and -not $planTimes.ContainsKey($_.class) })
        if ($unlisted.Count -gt 0) {
            $seconds = [Math]::Round(($unlisted | ForEach-Object { $_.seconds } | Measure-Object -Sum).Sum)
            $warning = "$($unlisted.Count) test class(es) aren't in tools/$(Split-Path $repoTimes -Leaf), so they all ran in one batch ($seconds test-seconds): $(Get-ShortNames ($unlisted | ForEach-Object { $_.class } | Sort-Object)). Add their times (from artifacts\test-times\$name.json, or a CI run's checkpoints) so the batches and parts stay even."
            Write-Host $warning
            if ($env:GITHUB_ACTIONS) { Write-Host "::warning::$warning" }
        }
    }
    Write-Host ("{0} {1} in {2:N1} minutes: {3} test(s), {4} failed.{5}" -f $job.Label, $(if ($note) { "didn't finish" } else { 'finished' }), $run.Minutes, $outcome.Ran, $outcome.Failed, $(if ($note) { " $note" } else { '' }))
}

# The whole run, the batches of earlier runs of this checkpoint included.
$passedNow = @($state.finished.Values | Where-Object { $_.failed -eq 0 } | ForEach-Object { $_.class })
$unfinished = @($state.classes | Where-Object { -not $state.finished.ContainsKey($_) })
if ($state.catchAll -and -not $state.catchAllDone) { $unfinished += '(classes the times file doesn''t list)' }
if ($state.hasDomain -and $null -eq $state.domain) { $unfinished += 'Domain.Tests' }
$failures = @($state.failures)
$total = 0
foreach ($entry in $state.finished.Values) { $total += [int]$entry.ran }
if ($state.domain) { $total += [int]$state.domain.ran }
$state.complete = ($unfinished.Count -eq 0)
Save-Checkpoint

Write-Host ''
Write-Host "${tag}: $total test(s) in finished batches ($thisRun in this run), $(@($failures | Where-Object scope -ne 'run').Count) failed, $($unfinished.Count) class(es) still to finish. Checkpoint: $checkpointFile"
if ($failures.Count -gt 0) {
    Write-Host "$($failures.Count) problem(s):"
    foreach ($failure in $failures) { Write-Host "  $($failure.name)"; Write-Host "      $($failure.message)" }
}
if ($unfinished.Count -gt 0) {
    Write-Host "Never finished: $(Get-ShortNames $unfinished)"
    Write-Host "Run again with -Resume to run only those and the failed classes."
}
# What the test host's monitor (HostMonitor in the integration tests) saw go wrong during this run: the process standing
# still, long GC pauses, a starved thread pool, swapping, and requests a test's client gave up on. A test that fails with
# a cancelled request usually failed because of what's here, not because of its page.
$monitored = @()
if ($failures.Count -gt 0 -or $unfinished.Count -gt 0) {
    $monitorFolder = if ($env:OPENBOOK_TEST_MONITOR -and (Test-Path -PathType Container $env:OPENBOOK_TEST_MONITOR)) { $env:OPENBOOK_TEST_MONITOR } else { Join-Path (Join-Path $root 'artifacts') 'test-monitor' }
    $monitored = @(Get-ChildItem -Path $monitorFolder -Filter '*.log' -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $monitorSince } |
        ForEach-Object { Get-Content $_.FullName } | Where-Object { $_ -match ' (SLOW|GAVE UP)' } | Select-Object -Last 30)
    if ($monitored.Count -gt 0) {
        Write-Host ''
        Write-Host "The test host's monitor ($monitorFolder), last $($monitored.Count) warning(s):"
        $monitored | ForEach-Object { Write-Host "  $_" }
    }
}
if ($env:GITHUB_STEP_SUMMARY -and ($failures.Count -gt 0 -or $unfinished.Count -gt 0)) {
    $summary = @("### ${tag}: $($failures.Count) problem(s), $($unfinished.Count) class(es) never finished", '')
    $summary += $failures | ForEach-Object { "- ``$($_.name)``: $($_.message -replace '\|', '\|')" }
    if ($unfinished.Count -gt 0) { $summary += @('', "Never finished: $(Get-ShortNames $unfinished). Re-run the failed job: it resumes from the checkpoint.") }
    if ($monitored.Count -gt 0) { $summary += @('', "What the test host's monitor saw (last $($monitored.Count) warnings):", '', '```') + $monitored + @('```') }
    Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value $summary -Encoding utf8
}
if ($failures.Count -gt 0 -or $unfinished.Count -gt 0) { exit 1 }
if ($total -eq 0) { Write-Host 'No tests ran.'; exit 1 }
exit 0
