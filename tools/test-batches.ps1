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
    $entries = New-Object 'System.Collections.Generic.List[object]'
    foreach ($key in $Times.Keys) {
        if (-not $skipSet.Contains($key)) { $entries.Add([pscustomobject]@{ Name = [string]$key; Seconds = [Math]::Max(1.0, [double]$Times[$key]) }) }
    }
    foreach ($key in $Extra) {
        if (-not $Times.ContainsKey($key) -and -not $skipSet.Contains($key)) { $entries.Add([pscustomobject]@{ Name = $key; Seconds = 1.0 }) }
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
            $lists[$lightest].Add($entry.Name)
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
