param(
    [switch]$Build,
    [switch]$Silent,
    [switch]$JumpDemo,
    [ValidateRange(0, 3600)][int]$CloseAfter = 0
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$executable = Join-Path $repoRoot '.build\CoduxDuck.exe'
if ($Build -or -not (Test-Path -LiteralPath $executable -PathType Leaf)) {
    & (Join-Path $PSScriptRoot 'build.ps1') -Check
}
$duckArguments = @('--close-after', "$CloseAfter")
if ($Silent) { $duckArguments += '--silent' }
if ($JumpDemo) { $duckArguments += '--jump-demo' }
Start-Process -FilePath $executable -ArgumentList $duckArguments -WindowStyle Hidden | Out-Null
Write-Host 'Started Codux Duck. Left-click once for the session title; left-click again to dismiss.'
Write-Host 'Each run creates a separate duck. Diagnostics after exit: .build\traces\'
