<#
.SYNOPSIS
    Prints each test class's time from a folder of trx files, slowest first (CI's "Class times" step).

.DESCRIPTION
    For each class: its test-seconds (each test from start to end, summed, as run-tests.ps1 saves them and
    tools/test-times.json holds them) and its span (first test's start to last test's end, which shows a class that
    runs long on its own). The lines at the end are in test-times.json's form, to refresh it from a CI run
    (docs/dev/testing.md). Prints nothing when the folder has no results; never fails the job.
#>
param([Parameter(Mandatory)][string]$Folder)

$classes = @{}
foreach ($file in @(Get-ChildItem -Path $Folder -Filter '*.trx' -ErrorAction SilentlyContinue)) {
    try {
        $document = New-Object System.Xml.XmlDocument
        $document.Load($file.FullName)
        $classOf = @{}
        foreach ($test in $document.GetElementsByTagName('UnitTest')) { $classOf[$test.id] = [string]$test.TestMethod.className }
        foreach ($item in $document.GetElementsByTagName('UnitTestResult')) {
            $class = $classOf[$item.testId]
            if (-not $class -or -not $item.startTime -or -not $item.endTime) { continue }
            $start = [DateTimeOffset]::Parse($item.startTime)
            $end = [DateTimeOffset]::Parse($item.endTime)
            if (-not $classes.ContainsKey($class)) { $classes[$class] = [pscustomobject]@{ Class = $class; Tests = 0; Seconds = 0.0; First = $start; Last = $end; File = $file.Name } }
            $entry = $classes[$class]
            $entry.Tests++
            $entry.Seconds += ($end - $start).TotalSeconds
            if ($start -lt $entry.First) { $entry.First = $start }
            if ($end -gt $entry.Last) { $entry.Last = $end }
        }
    }
    catch { Write-Host "Couldn't read $($file.Name): $($_.Exception.Message)" }
}
if ($classes.Count -eq 0) { Write-Host "No test results in $Folder."; exit 0 }

$sorted = @($classes.Values | Sort-Object -Property @{ Expression = 'Seconds'; Descending = $true }, @{ Expression = 'Class'; Descending = $false })
$total = ($sorted | Measure-Object -Property Seconds -Sum).Sum
Write-Host ("{0} classes, {1:N0} test-seconds. Slowest first: test-seconds, span (first start to last end) in seconds, tests, results file." -f $sorted.Count, $total)
foreach ($entry in $sorted) {
    Write-Host ("{0,8:N1} {1,8:N1} {2,5} {3} ({4})" -f $entry.Seconds, ($entry.Last - $entry.First).TotalSeconds, $entry.Tests, ($entry.Class -replace '^OpenBook\.Integration\.Tests\.', ''), $entry.File)
}
Write-Host ''
Write-Host 'For tools/test-times.json:'
foreach ($entry in ($sorted | Sort-Object Class)) { Write-Host ('  "{0}": {1},' -f $entry.Class, [Math]::Round($entry.Seconds)) }
exit 0
