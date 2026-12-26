<#
.SYNOPSIS
    Fails when a NuGet package OpenBook uses, directly or through another, or a browser file it ships from elsewhere,
    has a licence the project can't take.

.DESCRIPTION
    OpenBook is AGPL-3.0-or-later, so every dependency must be under a permissive licence compatible with it (MIT,
    BSD, Apache-2.0 and the like; see CLAUDE.md). This reads every package the solution resolves (dotnet list package
    --include-transitive, so restore first) and the licence expression in each package's .nuspec. A package that gives
    its licence only as a file or a link can't be read automatically: it passes only once someone has read the licence
    and listed it in $Reviewed below, with what it is. PDFsharp-MigraDoc must stay at 6.2.4, its last MIT release (later
    ones are AGPL or commercial). A package in $TestsOnly may have the licence written there, but only while nothing outside
    tests/ uses it, directly or through another package: it never ships.

    Browser files from other projects (the barcode reader) are listed in tools/browser-files.json with their version,
    source, licence and SHA-256: each must be there, be what was listed, and come with its licence texts, and no .wasm
    under wwwroot may be missing from the list. Exits 1 when something fails, so the CI
    workflow stops.

.EXAMPLE
    powershell -File tools/check-licences.ps1
#>
param([string]$Solution = 'OpenBook.slnx')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# SPDX identifiers that may be used: permissive and compatible with the AGPL. Anything else fails until it's discussed.
$Allowed = @(
    'MIT', 'MIT-0', 'Apache-2.0', 'BSD-2-Clause', 'BSD-3-Clause', '0BSD', 'ISC', 'Zlib', 'PostgreSQL', 'BSL-1.0',
    'Unlicense', 'CC0-1.0', 'OFL-1.1'
)

# Packages whose .nuspec has no licence expression, read by hand: id → what the licence is and when it was checked.
$Reviewed = @{
    'xunit.abstractions' = 'Apache-2.0 (license.txt in the xunit repository; tests only), read 2026-11-11'
}

# Packages only the tests may use, with a licence outside $Allowed: id → the licence allowed and why. Decided by the
# project owner, one package at a time; nothing under src/ may come to depend on them.
$TestsOnly = @{
    'Deque.AxeCore.Commons' = @{ License = 'MPL-2.0'; Why = 'axe-core, the accessibility checker the browser tests run (decided 2026-11-13)' }
}

# Pins that must hold whatever a licence says.
$Pinned = @{
    'PDFsharp-MigraDoc' = '6.2.4'
}

function Test-Expression([string]$expression) {
    # "A OR B" passes when either does, "A AND B" when both do; "X WITH exception" counts as X.
    $text = $expression -replace '[()]', ' '
    foreach ($choice in ($text -split '\s+OR\s+')) {
        $all = $true
        foreach ($part in ($choice -split '\s+AND\s+')) {
            $id = (($part.Trim() -split '\s+WITH\s+')[0]).Trim().TrimEnd('+')
            if ($Allowed -notcontains $id) { $all = $false }
        }
        if ($all) { return $true }
    }
    return $false
}

Push-Location $root
try {
    $json = & dotnet list $Solution package --include-transitive --format json 2>$null
    if ($LASTEXITCODE -ne 0) { throw "dotnet list package failed: restore the solution first (dotnet restore)." }
    $listing = ($json -join "`n") | ConvertFrom-Json

    $cache = $env:NUGET_PACKAGES
    if (-not $cache) {
        $line = (& dotnet nuget locals global-packages --list) -join ''
        $cache = ($line -replace '^\s*global-packages:\s*', '').Trim()
    }

    $packages = @{}
    $usedBy = @{}
    foreach ($project in $listing.projects) {
        # The project's path from the checkout's root, with forward slashes (Windows PowerShell 5.1 has no GetRelativePath).
        $relative = ($project.path.Substring($root.Length) -replace '\\', '/').TrimStart('/')
        foreach ($framework in @($project.frameworks)) {
            foreach ($package in @($framework.topLevelPackages) + @($framework.transitivePackages)) {
                if (-not $package) { continue }
                $packages["$($package.id)|$($package.resolvedVersion)"] = $package
                if (-not $usedBy.ContainsKey($package.id)) { $usedBy[$package.id] = @() }
                $usedBy[$package.id] += $relative
            }
        }
    }

    $failures = @()
    $counts = @{}
    foreach ($key in ($packages.Keys | Sort-Object)) {
        $id, $version = $key -split '\|', 2
        if ($Pinned.ContainsKey($id) -and $version -ne $Pinned[$id]) {
            $failures += "$id $version`: must stay at $($Pinned[$id]) (the last release under a licence OpenBook can use)."
        }

        $nuspec = Join-Path $cache (Join-Path $id.ToLowerInvariant() (Join-Path $version.ToLowerInvariant() "$($id.ToLowerInvariant()).nuspec"))
        if (-not (Test-Path $nuspec)) { $failures += "$id $version`: not in the package cache ($nuspec); restore first."; continue }
        $document = New-Object System.Xml.XmlDocument
        $document.Load($nuspec)
        $license = $document.GetElementsByTagName('license') | Select-Object -First 1
        $expression = if ($license -and $license.GetAttribute('type') -eq 'expression') { $license.InnerText.Trim() } else { $null }

        if ($expression -and $TestsOnly.ContainsKey($id) -and $expression -eq $TestsOnly[$id].License) {
            $outside = @($usedBy[$id] | Where-Object { -not $_.StartsWith('tests/') } | Sort-Object -Unique)
            if ($outside.Count -eq 0) { $counts["$expression (tests only)"] = 1 + [int]$counts["$expression (tests only)"] }
            else { $failures += "$id $version`: $expression is allowed for the tests only, but $($outside -join ', ') uses it." }
        }
        elseif ($expression) {
            if (Test-Expression $expression) { $counts[$expression] = 1 + [int]$counts[$expression] }
            else { $failures += "$id $version`: $expression isn't on the list of licences OpenBook can use." }
        }
        elseif ($Reviewed.ContainsKey($id)) { $counts['reviewed by hand'] = 1 + [int]$counts['reviewed by hand'] }
        else {
            $url = ($document.GetElementsByTagName('licenseUrl') | Select-Object -First 1)
            $where = if ($license) { "a file in the package ($($license.InnerText.Trim()))" } elseif ($url) { $url.InnerText.Trim() } else { 'nowhere' }
            $failures += "$id $version`: its licence is given as $where. Read it, and if it's permissive, add the package to `$Reviewed in tools/check-licences.ps1."
        }
    }

    $web = Join-Path $root 'src/OpenBook.Web/wwwroot'
    $listed = @()
    foreach ($entry in (Get-Content (Join-Path $PSScriptRoot 'browser-files.json') -Raw -Encoding UTF8 | ConvertFrom-Json)) {
        $label = "$($entry.name) $($entry.version) (tools/browser-files.json)"
        if (Test-Expression $entry.licence) { $counts["$($entry.licence) (browser files)"] = 1 + [int]$counts["$($entry.licence) (browser files)"] }
        else { $failures += "$label`: $($entry.licence) isn't on the list of licences OpenBook can use." }
        $folder = Join-Path $root $entry.folder
        foreach ($file in $entry.files) {
            $path = Join-Path $folder $file.name
            $listed += [IO.Path]::GetFullPath($path)
            if (-not (Test-Path $path)) { $failures += "$label`: $($file.name) isn't there." }
            elseif ((Get-FileHash $path -Algorithm SHA256).Hash -ne $file.sha256) { $failures += "$label`: $($file.name) isn't the file that was listed (its SHA-256 differs)." }
        }
        foreach ($text in $entry.licenceFiles) {
            if (-not (Test-Path (Join-Path $folder $text))) { $failures += "$label`: its licence text $text isn't there." }
        }
    }
    foreach ($wasm in (Get-ChildItem $web -Filter '*.wasm' -Recurse)) {
        if ($listed -notcontains $wasm.FullName) { $failures += "$($wasm.Name) in wwwroot isn't listed in tools/browser-files.json." }
    }

    $summary = ($counts.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Value) $($_.Name)" }) -join ', '
    Write-Host "$($packages.Count) packages checked: $summary."
    if ($failures.Count -gt 0) {
        Write-Host ''
        Write-Host "$($failures.Count) package(s) can't be used as they are:"
        $failures | ForEach-Object { Write-Host "  $_" }
        if ($env:GITHUB_STEP_SUMMARY) {
            $lines = @("### Package licences", '') + ($failures | ForEach-Object { "- $_" })
            Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value $lines -Encoding utf8
        }
        exit 1
    }
    exit 0
}
finally {
    Pop-Location
}
