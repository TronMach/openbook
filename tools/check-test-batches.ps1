<#
.SYNOPSIS
    Checks that the plans of tools/test-batches.ps1 give every test class to exactly one part and one batch.

.DESCRIPTION
    For 1 to 4 parts and 1 to 5 batches, from tools/test-times.json (or -TimesFile): every listed class is in exactly one
    batch's list and selected by exactly that batch's filter, a class the file doesn't list is selected by the
    catch-all batch alone, the classes that must share a batch (Get-TestGroup: the browser tests) share one, and the same
    times give the same plan twice. A resumed run's plan (finished classes left
    out, an unlisted failed class added) is checked the same way. Exits 1 on the first problem; CI runs it.
#>
param([string]$TimesFile = (Join-Path $PSScriptRoot 'test-times.json'))

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'test-batches.ps1')

$times = Read-TestTimes $TimesFile
$known = [string[]]@($times.Keys)
$unknown = 'OpenBook.Integration.Tests.NotInTheTimesFileTests'
$problems = @()

function Test-Plan($plan, [string[]]$expected, [string[]]$knownNames, [string]$label, [bool]$wantCatchAll) {
    $found = @()
    $catchAlls = @($plan | Where-Object CatchAll)
    if ($wantCatchAll -and $catchAlls.Count -ne 1) { $found += "${label}: $($catchAlls.Count) catch-all batches" }
    if (-not $wantCatchAll -and $catchAlls.Count -ne 0) { $found += "${label}: a catch-all batch where none was wanted" }
    $filters = @($plan | ForEach-Object { [pscustomobject]@{ Batch = $_; Filter = (Get-BatchFilter -Batch $_ -Known $knownNames) } })
    foreach ($class in $expected) {
        $lists = @($plan | Where-Object { $_.Classes -contains $class })
        if ($lists.Count -ne 1) { $found += "${label}: $class is in $($lists.Count) batch lists"; continue }
        $selected = @($filters | Where-Object { Test-BatchFilter -Filter $_.Filter -Class $class })
        if ($selected.Count -ne 1 -or $selected[0].Batch -ne $lists[0]) { $found += "${label}: $class is selected by $($selected.Count) batch filters, not just its own" }
    }
    $listed = @($plan | ForEach-Object { $_.Classes })
    if ($listed.Count -ne $expected.Count) { $found += "${label}: $($listed.Count) classes listed, $($expected.Count) expected" }
    if ($wantCatchAll) {
        $selected = @($filters | Where-Object { Test-BatchFilter -Filter $_.Filter -Class $unknown })
        if ($selected.Count -ne 1 -or -not $selected[0].Batch.CatchAll) { $found += "${label}: an unlisted class is selected by $($selected.Count) batches, not just the catch-all" }
    }
    return $found
}

foreach ($parts in 1..4) {
    foreach ($batches in 1..5) {
        $label = "$parts part(s), $batches batch(es)"
        $plan = @(New-TestPlan -Times $times -Parts $parts -Batches $batches)
        $problems += Test-Plan $plan $known $known $label $true
        $again = @(New-TestPlan -Times $times -Parts $parts -Batches $batches)
        if (($plan | ConvertTo-Json -Depth 4) -ne ($again | ConvertTo-Json -Depth 4)) { $problems += "${label}: the same times gave another plan" }
        if (@($plan | ForEach-Object Part | Sort-Object -Unique).Count -ne $parts) { $problems += "${label}: a part has no batch" }
        # Classes of one group (the browser tests) in one batch, or each batch with any of them starts their apps.
        foreach ($group in @($known | Group-Object { Get-TestGroup $_ } | Where-Object Count -gt 1)) {
            $holding = @($plan | Where-Object { $classes = $_.Classes; @($group.Group | Where-Object { $classes -contains $_ }).Count -gt 0 })
            if ($holding.Count -ne 1) { $problems += "${label}: the $($group.Count) classes of $($group.Name) are in $($holding.Count) batches" }
        }

        # A resumed part: its finished classes left out, an unlisted class that failed added, the catch-all still due.
        $part = $plan | Where-Object CatchAll | Select-Object -First 1
        $ofPart = @($plan | Where-Object Part -eq $part.Part | ForEach-Object { $_.Classes })
        $finished = @($ofPart | Select-Object -First ([int]($ofPart.Count / 2)))
        $rest = @{}
        foreach ($class in $ofPart) { if ($finished -notcontains $class) { $rest[$class] = $times[$class] } }
        $failedNew = 'OpenBook.Integration.Tests.NewFailedTests'
        $resumed = @(New-TestPlan -Times $rest -Batches $batches -Extra @($failedNew))
        $problems += Test-Plan $resumed (@($rest.Keys) + $failedNew) ($known + $failedNew) "$label, resumed" $true
        foreach ($class in $finished) {
            foreach ($batch in $resumed) { if (Test-BatchFilter -Filter (Get-BatchFilter -Batch $batch -Known ($known + $failedNew)) -Class $class) { $problems += "$label, resumed: finished $class runs again" } }
        }
    }
}

if ($problems.Count -gt 0) {
    Write-Host "$($problems.Count) problem(s) with the test batches:"
    $problems | Select-Object -First 30 | ForEach-Object { Write-Host "  $_" }
    exit 1
}
$plan = @(New-TestPlan -Times $times -Parts 3 -Batches 3)
Write-Host "Every one of $($known.Count) classes lands in exactly one part and one batch (1-4 parts, 1-5 batches, fresh and resumed). With 3 parts of 3 batches (test-seconds):"
foreach ($batch in $plan) { Write-Host ("  part {0} batch {1}: {2,3} classes, {3,6:N0} s{4}" -f $batch.Part, $batch.Batch, $batch.Classes.Count, $batch.Seconds, $(if ($batch.CatchAll) { ', plus any class not in the times file' } else { '' })) }
exit 0
