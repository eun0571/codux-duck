param([switch]$Check)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$outputDirectory = Join-Path $repoRoot '.build'
$sourceDirectory = Join-Path $repoRoot 'src'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The Windows x64 .NET Framework C# compiler is required.'
}
[void][IO.Directory]::CreateDirectory($outputDirectory)
$executable = Join-Path $outputDirectory 'CoduxDuck.exe'
$version = (Get-Content -LiteralPath (Join-Path $repoRoot 'VERSION') -Raw).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'VERSION must use major.minor.patch.' }
$versionSource = Join-Path $outputDirectory 'AssemblyInfo.cs'
[IO.File]::WriteAllText($versionSource, @"
using System.Reflection;
[assembly: AssemblyTitle("codux-duck")]
[assembly: AssemblyProduct("codux-duck")]
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.0")]
"@, [Text.UTF8Encoding]::new($false))
& $compiler /nologo /target:winexe /optimize+ /platform:x64 /warn:4 /warnaserror+ `
    /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll `
    "/out:$executable" (Join-Path $sourceDirectory 'CoduxDuck.cs') (Join-Path $sourceDirectory 'Notifications.cs') `
    (Join-Path $sourceDirectory 'SpeechBubble.cs') (Join-Path $sourceDirectory 'Diagnostics.cs') `
    (Join-Path $sourceDirectory 'TurnEvidence.cs') (Join-Path $sourceDirectory 'TurnEvidenceTests.cs') $versionSource
if ($LASTEXITCODE -ne 0) { throw "Duck compilation failed: $LASTEXITCODE" }
foreach ($name in @('animation.json', 'spritesheet.png', 'quack.wav')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot "assets\$name") -Destination (Join-Path $outputDirectory $name) -Force
}
if ($Check) {
    $process = Start-Process -FilePath $executable -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Duck self-test failed; inspect $outputDirectory\error.log" }
    Get-Content -LiteralPath (Join-Path $outputDirectory 'self-test.json')
}
Write-Host "Built: $executable"
Write-Host 'No Codux/Rust build, installation, or publication was performed.'
