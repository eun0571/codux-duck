param(
    [ValidateSet('Enable', 'Disable', 'Status')][string]$Action = 'Status',
    [switch]$Silent
)
$ErrorActionPreference = 'Stop'
if ($Action -eq 'Enable') {
    & (Join-Path $PSScriptRoot 'build.ps1') -Check
}
$installerArguments = @((Join-Path $PSScriptRoot 'install.py'), '--action', $Action.ToLowerInvariant())
if ($Silent) { $installerArguments += '--silent' }
& python @installerArguments
if ($LASTEXITCODE -ne 0) { throw 'Duck notification setup failed. Review the error above.' }
if ($Action -ne 'Status') {
    Write-Host 'Restart Codux/Codex sessions to load the notification change.'
    Write-Host 'This uses the shared user config. The existing notification handler is preserved.'
}
