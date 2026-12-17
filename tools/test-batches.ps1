<#
.SYNOPSIS
    Splits the integration test classes into parts and batches by their times (dot-sourced by run-tests.ps1 and
    check-test-batches.ps1).

.DESCRIPTION
    New-TestPlan gives each class to one part and, inside it, to one batch, longest first onto the lightest (so the
    parts and batches take about as long), the same way every time for the same times file: classes in order of time,
    then name (ordinal). A class the times file doesn't list goes to the catch-all batch: the lightest batch of the
    lightest part, whose filter names the classes it must not run rather than those it must, so a new class is never
    left out. Every class shorter than a second counts as one, so the quick ones spread out too.

    The browser test classes (namespace OpenBook.Integration.Tests.Browser) go as one, to one batch: they share an
    xUnit collection, so they run one at a time whatever batch they're in, and each batch with any of them starts that
    collection's apps (the accessibility crawl's year of made-up history among them) and a browser for itself. Since
    they run one at a time while the rest run three at once (CI's -Threads), the group counts twice its seconds
    (Get-TestWeight), so its part gets less else and doesn't end last. Measured on CI (2026-12-17): a batch of other
    classes finishes in about its test-seconds / 2.2 (three at once on four cores), the browser group in its own.

    Get-BatchFilter turns a batch into a dotnet test filter on fully qualified names (a class's name followed by a
    dot, so FooTests never matches FooTestsMore).
#>

function New-StringSet([string[]]$Items) {
    $set = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    foreach ($item in $Items) { $null = $set.Add($item) }
    return , $set
}

function New-TestPlan {
    param(
        # Class (fully qualified name) => seconds.
        [Parameter(Mandatory)][hashtable]$Times,
        [int]$Parts = 1,
        [int]$Batches = 3,
        # Classes left out of the plan (the ones a resumed run has already finished).
        [string[]]$Skip = @(),
        # Classes run whether listed or not (an unlisted class that failed in an earlier catch-all batch).
        [string[]]$Extra = @(),
        # Whether the catch-all batch is still wanted (false once it has run to the end).
        [bool]$CatchAll = $true
    )
    $skipSet = New-StringSet $Skip
    # Classes that must share a batch go as one entry (Get-TestGroup), its time the sum of theirs (Get-TestWeight).
    $groups = New-Object 'System.Collections.Generic.Dictionary[string,object]' ([StringComparer]::Ordinal)
    $add = {
        param([string]$Class, [double]$Seconds)
        $group = Get-TestGroup $Class
        if (-not $groups.ContainsKey($group)) { $groups[$group] = [pscustomobject]@{ Name = $group; Seconds = 0.0; Members = (New-Object 'System.Collections.Generic.List[string]') } }
        $groups[$group].Seconds += $Seconds * (Get-TestWeight $group)
        $groups[$group].Members.Add($Class)
    }
    foreach ($key in $Times.Keys) {
        if (-not $skipSet.Contains($key)) { & $add ([string]$key) ([Math]::Max(1.0, [double]$Times[$key])) }
    }
    foreach ($key in $Extra) {
        if (-not $Times.ContainsKey($key) -and -not $skipSet.Contains($key)) { & $add $key 1.0 }
    }
    $entries = New-Object 'System.Collections.Generic.List[object]'
    foreach ($entry in $groups.Values) {
        $entry.Members.Sort([StringComparer]::Ordinal)
        $entries.Add($entry)
    }
    $entries.Sort([Comparison[object]] {
        param($a, $b)
        $byTime = $b.Seconds.CompareTo($a.Seconds)
        if ($byTime -ne 0) { return $byTime }
        return [string]::CompareOrdinal($a.Name, $b.Name)
    })

    # Longest first onto the lightest (ties: the lowest number).
    $partLoad = New-Object double[] $Parts
    $partClasses = @(for ($p = 0; $p -lt $Parts; $p++) { , (New-Object 'System.Collections.Generic.List[object]') })
    foreach ($entry in $entries) {
        $lightest = 0
        for ($p = 1; $p -lt $Parts; $p++) { if ($partLoad[$p] -lt $partLoad[$lightest]) { $lightest = $p } }
        $partLoad[$lightest] += $entry.Seconds
        $partClasses[$lightest].Add($entry)
    }
    $catchAllPart = 0
    for ($p = 1; $p -lt $Parts; $p++) { if ($partLoad[$p] -lt $partLoad[$catchAllPart]) { $catchAllPart = $p } }

    $plan = @()
    for ($p = 0; $p -lt $Parts; $p++) {
        $hasCatchAll = $CatchAll -and $p -eq $catchAllPart
        $count = [Math]::Min($Batches, $partClasses[$p].Count)
        if ($count -eq 0) { if ($hasCatchAll) { $count = 1 } else { continue } }
        $load = New-Object double[] $count
        $lists = @(for ($b = 0; $b -lt $count; $b++) { , (New-Object 'System.Collections.Generic.List[string]') })
        foreach ($entry in $partClasses[$p]) {
            $lightest = 0
            for ($b = 1; $b -lt $count; $b++) { if ($load[$b] -lt $load[$lightest]) { $lightest = $b } }
            $load[$lightest] += $entry.Seconds
            foreach ($member in $entry.Members) { $lists[$lightest].Add($member) }
        }
        $catchAllBatch = -1
        if ($hasCatchAll) {
            $catchAllBatch = 0
            for ($b = 1; $b -lt $count; $b++) { if ($load[$b] -lt $load[$catchAllBatch]) { $catchAllBatch = $b } }
        }
        for ($b = 0; $b -lt $count; $b++) {
            $plan += [pscustomobject]@{
                Part     = $p + 1
                Batch    = $b + 1
                Classes  = [string[]]$lists[$b].ToArray()
                Seconds  = [Math]::Round($load[$b], 1)
                CatchAll = ($b -eq $catchAllBatch)
            }
        }
    }
    return $plan
}

# The entry a class goes in when parts and batches are made: the browser test classes all go in one (see above).
function Get-TestGroup([string]$Class) {
    if ($Class.StartsWith('OpenBook.Integration.Tests.Browser.', [StringComparison]::Ordinal)) { return 'OpenBook.Integration.Tests.Browser.*' }
    return $Class
}

# How much a group's seconds count for when parts and batches are balanced: the browser group's tests run one at a
# time, so they take about twice as long on the clock as the same seconds of other tests at three at once (CI: 2.2).
function Get-TestWeight([string]$Group) {
    if ($Group -eq 'OpenBook.Integration.Tests.Browser.*') { return 2.0 }
    return 1.0
}

function Get-BatchFilter {
    param(
        [Parameter(Mandatory)]$Batch,
        # Every class the times file lists (and any extras), for the catch-all batch's exclusions.
        [Parameter(Mandatory)][string[]]$Known
    )
    if ($Batch.CatchAll) {
        $own = New-StringSet $Batch.Classes
        $others = @($Known | Where-Object { -not $own.Contains($_) } | Sort-Object -Unique)
        if ($others.Count -eq 0) { return '' }
        return ($others | ForEach-Object { "FullyQualifiedName!~$_." }) -join '&'
    }
    return ($Batch.Classes | ForEach-Object { "FullyQualifiedName~$_." }) -join '|'
}

# Whether a filter from Get-BatchFilter selects a test of the given class (for the checks; the real matching is dotnet's).
function Test-BatchFilter {
    param([string]$Filter, [string]$Class)
    if ($Filter -eq '') { return $true }
    $name = "$Class.SomeTest"
    if ($Filter.Contains('!~')) {
        foreach ($part in $Filter -split '&') { if ($name.Contains($part.Substring('FullyQualifiedName!~'.Length))) { return $false } }
        return $true
    }
    foreach ($part in $Filter -split '\|') { if ($name.Contains($part.Substring('FullyQualifiedName~'.Length))) { return $true } }
    return $false
}

function Read-TestTimes([string]$Path) {
    $times = @{}
    (Get-Content $Path -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $times[$_.Name] = [double]$_.Value }
    return $times
}
