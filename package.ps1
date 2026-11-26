$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$binaryPath = Join-Path $projectRoot 'bin\AmplifierTuner.exe'
if (-not (Test-Path -LiteralPath $binaryPath)) { throw 'Run .\build.ps1 -Test first.' }
$packageDirectory = Join-Path $projectRoot 'dist\AmplifierTuner'
New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
Copy-Item -LiteralPath $binaryPath -Destination $packageDirectory -Force
Copy-Item -LiteralPath ($binaryPath + '.config') -Destination $packageDirectory -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'bin\QRCoder.dll') -Destination $packageDirectory -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'bin\QRCoder-LICENSE.txt') -Destination $packageDirectory -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination $packageDirectory -Force
$zipPath = Join-Path $projectRoot 'dist\AmplifierTuner-1.0.0-win.zip'
Compress-Archive -LiteralPath $packageDirectory -DestinationPath $zipPath -Force
Write-Output "Portable release: $zipPath"
