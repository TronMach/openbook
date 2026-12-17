<#
.SYNOPSIS
    On a CI runner only: says whether Windows Defender scans files as they're written, and leaves the folders the build
    and the tests write out of it (the checkout, the runner's and the system's temporary folders, the NuGet cache, .NET).

.DESCRIPTION
    Every test copies a template database and writes a company's files, and the build writes thousands of files: on a
    Windows runner with real-time protection on, each is scanned. The runner is thrown away after the job. Never run
    this on a computer of your own. Never fails the job (the workflow step has continue-on-error too).
#>
if (-not $env:GITHUB_ACTIONS) { Write-Host 'Only for a CI runner.'; exit 0 }
try {
    $status = Get-MpComputerStatus
    $preference = Get-MpPreference
    Write-Host "Defender: real-time protection $($status.RealTimeProtectionEnabled), on-access $($status.OnAccessProtectionEnabled); excluded already: $(@($preference.ExclusionPath) -join ', ')"
    $folders = @($env:GITHUB_WORKSPACE, $env:RUNNER_TEMP, $env:TEMP, (Join-Path $env:USERPROFILE '.nuget'), $env:DOTNET_ROOT, $env:PGBIN) | Where-Object { $_ }
    Add-MpPreference -ExclusionPath $folders
    Write-Host "Excluded now: $(@((Get-MpPreference).ExclusionPath) -join ', ')"
}
catch { Write-Host "Couldn't read or change Defender's settings: $($_.Exception.Message)" }
exit 0
