<#
.SYNOPSIS
    Builds the OpenBook installer for Windows (OpenBook-Setup-<version>.exe): OpenBook Desktop and OpenBook Server for Windows.

.DESCRIPTION
    Publishes the server (OpenBook.Web), the launcher (OpenBook.Desktop) and the server's setup helper for reaching it from
    outside (OpenBook.ServerSetup) self-contained for win-x64 into one folder (with
    the QuickBooks export helper in its QuickBooks folder, from tools/package-qb-export.ps1), adds
    openbook.install.json so that copy always runs as OpenBook Desktop (its commands too; openbook.install.server.json is
    what the installer puts in its place for "several people"), and runs Inno Setup's compiler
    (ISCC.exe, free: winget install JRSoftware.InnoSetup) on packaging/windows/OpenBook.iss. Without Inno Setup, or with
    -SkipInstaller, it stops after publishing; the folder runs as it is (start OpenBook.Desktop.exe).

.EXAMPLE
    powershell -File tools/package-desktop.ps1 -Version 1.2.0
#>
param(
    [string]$Version = '1.0.0',
    [string]$Out = 'artifacts/desktop',
    [switch]$SkipInstaller,
    # Cloudflare's connector even while cloudflared.json doesn't ship it: for trying it (the Installer workflow does).
    [switch]$WithConnector,
    # Only for trying updates: an installer with its own identity, so it never touches a real install.
    [string]$TestAppId
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = if ([IO.Path]::IsPathRooted($Out)) { $Out } else { Join-Path $root $Out }
$publish = Join-Path $out 'win-x64'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

Write-Host 'Publishing src/OpenBook.Web...'
dotnet publish (Join-Path $root 'src/OpenBook.Web') -c Release -r win-x64 --self-contained -o $publish -p:Version=$Version -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish src/OpenBook.Web failed.' }

# The launcher is published apart, then added: the files the server doesn't have, and of a library both have, the newer by
# assembly version. Published into the same folder, it put the runtime's own copy of a library over a newer one the server
# takes from a package (publish keeps whichever file is newer on disk), so the server failed to start:
# System.Diagnostics.DiagnosticSource 11.0 from OpenTelemetry was replaced by runtime 10.0.16's 10.0 (2026-12-08). Always
# keeping the server's copy broke it the other way (0.23.0 to 0.26.0): PDFsharp brings System.Drawing.Common 6.0, and
# Windows Forms needs 10.0. .NET takes a newer library than asked for, never an older one.
# The same for the server's setup helper for reaching it from outside (OpenBook.ServerSetup, L23), which the installer
# puts in for "several people" only.
function Get-AssemblyVersion([string]$Path) {
    if ([IO.Path]::GetExtension($Path) -ne '.dll') { return $null }
    try { [Reflection.AssemblyName]::GetAssemblyName($Path).Version } catch { $null }  # a native library
}

foreach ($project in 'OpenBook.Desktop', 'OpenBook.ServerSetup') {
    $launcher = Join-Path $out 'launcher'
    if (Test-Path $launcher) { Remove-Item $launcher -Recurse -Force }
    Write-Host "Publishing src/$project..."
    dotnet publish (Join-Path $root "src/$project") -c Release -r win-x64 --self-contained -o $launcher -p:Version=$Version -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish src/$project failed." }
    $launcherRoot = (Resolve-Path $launcher).Path.TrimEnd('\', '/')
    foreach ($file in Get-ChildItem $launcherRoot -Recurse -File) {
        $target = Join-Path $publish $file.FullName.Substring($launcherRoot.Length + 1)
        if (Test-Path $target) {
            $ours = Get-AssemblyVersion $target
            $theirs = Get-AssemblyVersion $file.FullName
            if (-not $theirs -or -not $ours -or $theirs -le $ours) { continue }
            Write-Host "  $($file.Name): $theirs instead of the server's $ours"
        }
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item $file.FullName $target -Force
    }
    Remove-Item $launcher -Recurse -Force
}

# Every program in the folder finds each library it lists, no older than it was built for.
foreach ($program in 'OpenBook.Web', 'OpenBook.Desktop', 'OpenBook.ServerSetup') {
    $deps = Get-Content (Join-Path $publish "$program.deps.json") -Raw | ConvertFrom-Json
    $checked = 0
    foreach ($library in $deps.targets.($deps.runtimeTarget.name).PSObject.Properties.Value) {
        if (-not $library.runtime) { continue }
        foreach ($entry in $library.runtime.PSObject.Properties) {
            if (-not $entry.Value.assemblyVersion) { continue }
            $name = Split-Path -Leaf $entry.Name
            $found = Get-AssemblyVersion (Join-Path $publish $name)
            if (-not $found) { throw "$program needs $name, which isn't in the package." }
            if ($found -lt [Version]$entry.Value.assemblyVersion) { throw "$program needs $name $($entry.Value.assemblyVersion), and the package has $found." }
            $checked++
        }
    }
    if ($checked -eq 0) { throw "$program.deps.json lists no libraries to check." }
}

# The QuickBooks Desktop export helper, offered on the import page and in the Start menu (QuickBooksHelper).
& (Join-Path $PSScriptRoot 'package-qb-export.ps1') -Version $Version -Out (Join-Path $publish 'QuickBooks')

# Cloudflare's connector for customers' links (L24; ConnectorService), for "several people" only: the version and the
# fingerprint of cloudflared.json, checked before it goes in, and its licence. Kept between builds. Shipped since
# 2026-12-16: it signs in to Cloudflare on its own (Cloudflared), so it needs no registration of OpenBook's. "ship": false
# leaves it out (14 MB less to download).
$connector = Get-Content (Join-Path $root 'packaging/windows/cloudflared.json') -Raw | ConvertFrom-Json
if ($connector.ship -or $WithConnector) {
    $kept = Join-Path $root "artifacts/cloudflared/$($connector.version)/cloudflared.exe"
    if (-not (Test-Path $kept) -or (Get-FileHash $kept -Algorithm SHA256).Hash -ne $connector.sha256) {
        Write-Host "Downloading cloudflared $($connector.version)..."
        New-Item -ItemType Directory -Path (Split-Path -Parent $kept) -Force | Out-Null
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest "https://github.com/cloudflare/cloudflared/releases/download/$($connector.version)/cloudflared-windows-amd64.exe" -OutFile $kept -UseBasicParsing
        if ((Get-FileHash $kept -Algorithm SHA256).Hash -ne $connector.sha256) { Remove-Item $kept; throw "cloudflared $($connector.version) isn't the file packaging/windows/cloudflared.json names." }
    }
    Copy-Item $kept (Join-Path $publish 'cloudflared.exe')
    Copy-Item (Join-Path $root 'packaging/windows/cloudflared-LICENSE.txt') $publish
}

# Read at startup (Installation.InstallFile): this copy is OpenBook Desktop.
Set-Content -Path (Join-Path $publish 'openbook.install.json') -Value '{ "Install": "Desktop" }' -Encoding ascii
# The same file when the installer is told several people will use it.
Set-Content -Path (Join-Path $publish 'openbook.install.server.json') -Value '{ "Install": "WindowsServer" }' -Encoding ascii
# Development settings don't belong in an install.
Remove-Item (Join-Path $publish 'appsettings.Development.json') -ErrorAction SilentlyContinue

if ($SkipInstaller) { Write-Host "Published to $publish"; return }

$iscc = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source }
if (-not $iscc) { Write-Warning "Inno Setup (ISCC.exe) not found: published to $publish without an installer."; return }

$defines = @("/DAppVersion=$Version", "/DSourceDir=$publish", "/O$out")
if ($TestAppId) { $defines += "/DAppIdGuid=$TestAppId", '/DTestBuild=1' }
& $iscc /Q @defines (Join-Path $root 'packaging\windows\OpenBook.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }
Write-Host "Installer: $(Join-Path $out "OpenBook-Setup-$Version.exe")"
