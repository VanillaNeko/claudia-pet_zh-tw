# Uninstall claudia-pet for the current user.
#
#   pwsh -NoProfile -File scripts\uninstall.ps1 [-KeepData]
#
# Removes the Claude Code plugin integration and any old desktop MCP entry (only claudia-pet's own entries;
# backups are made first), stops the pet, and deletes %LOCALAPPDATA%\Programs\claudia-pet.
# Settings and logs in %USERPROFILE%\.claudia are deleted too unless -KeepData is given.

param([switch]$KeepData)
$ErrorActionPreference = 'Stop'
$dst = Join-Path $env:LOCALAPPDATA 'Programs\claudia-pet'
$data = Join-Path $env:USERPROFILE '.claudia'
$exe = Join-Path $dst 'claudia-pet.exe'

if (Test-Path $exe) {
    $p = Start-Process -FilePath $exe -ArgumentList '--disconnect', 'all' -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "Claude integration could not be fully removed (exit $($p.ExitCode)). The installed files and data were kept." }
    Write-Host 'Claude integrations removed (new Claude Code sessions apply it).'
}
$running = @(Get-Process 'claudia-pet' -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -like "$dst\*" } catch { $false } })
foreach ($proc in $running) { Stop-Process -Id $proc.Id -Force }
if ($running) { $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue }

# The pet's WebView2 helpers (msedgewebview2.exe) exit a moment after the pet and keep files in the data folder
# locked until then: retry for a while instead of failing halfway through.
function Remove-Folder([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    for ($i = 1; ; $i++) {
        try { Remove-Item -LiteralPath $Path -Recurse -Force; Write-Host "removed $Path"; return }
        catch { if ($i -ge 20) { throw } ; Start-Sleep -Milliseconds 500 }
    }
}
Remove-Folder $dst
if (-not $KeepData) { Remove-Folder $data }
