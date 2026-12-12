<#
.SYNOPSIS
    Updates OpenBook Server for Windows from a published release to the installer given, with books in it, and checks
    nothing was lost.

.DESCRIPTION
    Only for a computer that can be thrown away: CI (.github/workflows/installer.yml) or a virtual machine. Like
    tools/test-server-install.ps1 it needs administrator rights and refuses to start where OpenBook is already there.

    It installs the old release, fills its company with a year of demo books, notes the audit trail's fingerprint and the
    balances, runs the new installer over it as an administrator would for an update, then checks that the service runs
    the new version, the same password signs in, the books agree and the audit trail up to the fingerprint is unchanged.
    It uninstalls at the end.

.EXAMPLE
    powershell -File tools/test-server-upgrade.ps1 -Old OpenBook-Setup-0.22.0.exe -New artifacts/desktop/OpenBook-Setup-99.0.0.exe -Version 99.0.0
#>
param(
    [Parameter(Mandatory)][string]$Old,
    [Parameter(Mandatory)][string]$New,
    [Parameter(Mandatory)][string]$Version,
    [string]$Logs = (Join-Path ([IO.Path]::GetTempPath()) 'openbook-upgrade-test')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$Old = (Resolve-Path $Old).Path
$New = (Resolve-Path $New).Path
$data = Join-Path $env:ProgramData 'OpenBook'
$program = Join-Path $env:ProgramFiles 'OpenBook Server'
$exe = Join-Path $program 'OpenBook.Web.exe'
$base = 'http://localhost:5190'
New-Item -ItemType Directory -Force $Logs | Out-Null

function Assert([bool]$condition, [string]$what) {
    if (-not $condition) { throw "FAILED: $what" }
    Write-Host "ok: $what"
}

function Invoke-Setup([string]$installer, [string]$name) {
    $log = Join-Path $Logs "$name.log"
    $p = Start-Process $installer -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/ALLUSERS', "/LOG=`"$log`"" -PassThru
    # Windows PowerShell forgets the exit code unless the handle was asked for while it ran.
    $null = $p.Handle
    if (-not $p.WaitForExit(900000)) { $p.Kill(); throw "FAILED: the installer ($name) didn't finish in 15 minutes. $log" }
    if ($p.ExitCode -ne 0) { Get-Content $log -Tail 40 | Write-Host }
    Assert ($p.ExitCode -eq 0) "$name finished"
}

function Wait-Healthy {
    for ($i = 0; $i -lt 90; $i++) {
        try { if ((Invoke-WebRequest "$base/healthz" -UseBasicParsing -TimeoutSec 10).Content -match 'ok') { return } } catch { }
        Start-Sleep 2
    }
    throw 'FAILED: OpenBook Server didn''t answer in three minutes.'
}

# Runs one of the program's commands from outside its folder, as an administrator would, and returns what it wrote.
function Invoke-OpenBook([string[]]$arguments) {
    Push-Location $env:SystemRoot
    try {
        $ErrorActionPreference = 'Continue'
        $out = & $exe @arguments 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = 'Stop'; Pop-Location }
    Write-Host $out
    return @{ Out = $out; Code = $code }
}

function Connect([string]$password) {
    $page = Invoke-WebRequest "$base/login" -UseBasicParsing -SessionVariable web
    $token = [Net.WebUtility]::HtmlDecode([regex]::Match($page.Content, 'name="__RequestVerificationToken" value="([^"]+)"').Groups[1].Value)
    $done = Invoke-WebRequest "$base/login" -Method Post -WebSession $web -UseBasicParsing -Body @{
        '_handler' = 'login'; '__RequestVerificationToken' = $token; 'Input.Username' = 'owner'; 'Input.Password' = $password }
    Assert ($done.Content -match 'Demo Trading Co') 'the owner signs in with their password'
    return $web
}

function Get-Balances($web) {
    $page = (Invoke-WebRequest "$base/reports/trial-balance" -WebSession $web -UseBasicParsing).Content
    # The report's figures, without the page's dates and tokens.
    return (([regex]::Matches($page, '>\s*-?\(?[\d,]+\.\d\d\)?\s*<') | ForEach-Object { $_.Value -replace '[\s<>]', '' }) -join ' ')
}

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this as administrator, on a computer that can be thrown away.'
}
foreach ($there in $data, $program) {
    if (Test-Path $there) { throw "$there is already there: this only runs on a computer without OpenBook." }
}

# The release, with books in it.
Invoke-Setup $Old 'old-install'
Wait-Healthy
Stop-Service OpenBook
$password = "test-$([Guid]::NewGuid().ToString('N'))"
$made = Invoke-OpenBook @('make-demo', '--OpenBook:Install=Server', "--ConnectionStrings:OpenBook=Data Source=$(Join-Path $data 'openbook.db')", '--years', '1', '--invoices', '40', '--password', $password)
Assert ($made.Code -eq 0) 'the old release made a demo company'
Start-Service OpenBook
Wait-Healthy
$web = Connect $password
$balances = Get-Balances $web
Assert ($balances.Length -gt 100) 'the trial balance has figures'
$audit = Invoke-OpenBook @('verify-audit')
$head = [regex]::Match($audit.Out, 'up to position ([\d,]+)')
$hash = [regex]::Match($audit.Out, 'Latest fingerprint: ([0-9a-fA-F]{16,})')
Assert ($audit.Code -eq 0 -and $head.Success -and $hash.Success) 'the audit trail is chained'
$fingerprint = "$($head.Groups[1].Value -replace ',', ''):$($hash.Groups[1].Value)"
$oldVersion = (Get-Item $exe).VersionInfo.ProductVersion

# The update: the new installer over it, as Settings > System > Updates tells an administrator to.
Invoke-Setup $New 'update'
Assert ((Get-CimInstance Win32_Service -Filter "Name='OpenBook'").State -eq 'Running') 'the service runs after the update'
Wait-Healthy
$newVersion = (Get-Item $exe).VersionInfo.ProductVersion
Assert ($newVersion -like "$Version*") "the program is now $Version (was $oldVersion)"
$web = Connect $password
$system = (Invoke-WebRequest "$base/settings/system" -WebSession $web -UseBasicParsing).Content
Assert ($system -match [regex]::Escape($Version)) 'Settings > System shows the new version'
Assert ((Get-Balances $web) -eq $balances) 'the trial balance is the same'
$check = (Invoke-WebRequest "$base/accountant/check" -WebSession $web -UseBasicParsing).Content
Assert ($check -match 'The books agree') 'the books check says the books agree'
$audit = Invoke-OpenBook @('verify-audit', '--fingerprint', $fingerprint)
Assert ($audit.Code -eq 0 -and $audit.Out -match 'still has the fingerprint') 'the audit trail up to the update is unchanged'

$p = Start-Process (Join-Path $program 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru
$null = $p.WaitForExit(300000)
for ($i = 0; $i -lt 60 -and (Test-Path $program); $i++) { Start-Sleep 2 }
Assert (-not (Get-Service OpenBook -ErrorAction SilentlyContinue)) 'uninstalling takes the service away'

Write-Host 'Everything passed.'
