param([switch]$Test)
$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.8 is required.' }
$outputDir = Join-Path $projectRoot 'bin'
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
$sources = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'src') -Filter '*.cs' | ForEach-Object FullName)
$shared = @('/nologo', '/optimize+', '/warn:4', '/warnaserror+', '/platform:anycpu', '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll')
$qrLibrary = Join-Path $projectRoot 'vendor\QRCoder\QRCoder.dll'
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $qrLibrary).Hash -ne '1DBFCDB018586C50527D939831931798BBAD93BAA61058FB77E5F4B6E2E5C6A8') { throw 'Unexpected QRCoder library checksum.' }
$shared += '/r:' + $qrLibrary
foreach ($asset in @('index.html', 'style.css', 'app.js')) {
    $shared += '/resource:' + (Join-Path $projectRoot ('web\' + $asset)) + ',web.' + $asset
}
$appPath = Join-Path $outputDir 'AmplifierTuner.exe'
& $compiler @shared '/target:winexe' ('/win32manifest:' + (Join-Path $projectRoot 'app.manifest')) ('/out:' + $appPath) @sources
if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
Copy-Item -LiteralPath (Join-Path $projectRoot 'AmplifierTuner.exe.config') -Destination ($appPath + '.config') -Force
Copy-Item -LiteralPath $qrLibrary -Destination (Join-Path $outputDir 'QRCoder.dll') -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'vendor\QRCoder\LICENSE.txt') -Destination (Join-Path $outputDir 'QRCoder-LICENSE.txt') -Force
Write-Output "Built $appPath"
if ($Test) {
    $testSources = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'tests') -Filter '*.cs' | ForEach-Object FullName)
    $testPath = Join-Path $outputDir 'AmplifierTuner.Tests.exe'
    & $compiler @shared '/target:exe' '/main:AmplifierTuner.Tests.TestRunner' ('/out:' + $testPath) @sources @testSources
    if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'AmplifierTuner.exe.config') -Destination ($testPath + '.config') -Force
    & $testPath
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}
