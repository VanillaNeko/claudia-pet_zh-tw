# Install claudia-pet for the current user (no admin rights needed).
#
#   pwsh -NoProfile -File scripts\install.ps1 [-Connect]
#
# Copies dist\claudia-pet to %LOCALAPPDATA%\Programs\claudia-pet (build first with scripts\build.ps1).
# Settings, logs and character files live in %USERPROFILE%\.claudia and are kept across reinstalls
# (not in AppData: Claude's Store/MSIX build redirects new AppData folders made by its child processes).
# -Connect also turns on both Claude integrations (Claude Code plugin + desktop MCP); without it,
# turn them on from the pet's right-click menu > 設定 > 接入 Claude.
# Nothing is added to Windows startup: Claude brings the pet up through those integrations.

param([switch]$Connect)
$ErrorActionPreference = 'Stop'
$src = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\dist\claudia-pet'))
$dst = Join-Path $env:LOCALAPPDATA 'Programs\claudia-pet'
if (-not (Test-Path (Join-Path $src 'claudia-pet.exe'))) { throw "dist\claudia-pet not found; run scripts\build.ps1 first" }
if ($Connect -and -not (Test-Path -LiteralPath (Join-Path $src '.claudia-pet-build-output') -PathType Leaf)) {
    throw 'Rebuild the package before using -Connect. The current package cannot report integration failures reliably.'
}

# stop a running copy from this location only, and wait until it has really exited (its files stay locked until then)
$running = @(Get-Process 'claudia-pet' -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -like "$dst\*" } catch { $false } })
foreach ($proc in $running) {
    Write-Host "stopping running claudia-pet ($($proc.Id))"
    Stop-Process -Id $proc.Id -Force
}
if ($running) { $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 500

New-Item -ItemType Directory -Force $dst | Out-Null
# /R /W: a locked file fails after about 10 s instead of robocopy's default of a million 30-second retries
robocopy $src $dst /MIR /R:10 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "copy failed (robocopy $LASTEXITCODE)" }
Get-ChildItem -LiteralPath $dst -Recurse -File | Unblock-File -ErrorAction SilentlyContinue
Write-Host "installed to $dst"

$exe = Join-Path $dst 'claudia-pet.exe'
if ($Connect) {
    $p = Start-Process -FilePath $exe -ArgumentList '--connect', 'all' -WindowStyle Hidden -PassThru -Wait
    $log = Join-Path $env:USERPROFILE '.claudia\windows.log'
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 2 -Encoding UTF8 }
    if ($p.ExitCode -ne 0) { throw "claudia-pet was copied to $dst, but Claude integration did not complete (exit $($p.ExitCode))." }
}
Start-Process -FilePath $exe
Write-Host 'claudia-pet started. Open Claude and she will sit in its window.'
