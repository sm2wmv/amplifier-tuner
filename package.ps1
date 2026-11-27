$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$binaryPath = Join-Path $projectRoot 'bin\AmplifierTuner.exe'
if (-not (Test-Path -LiteralPath $binaryPath)) { throw 'Run .\build.ps1 -Test first.' }
$version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($binaryPath).ProductVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'The executable does not have a release version. Rebuild it before packaging.' }
$packageDirectory = Join-Path $projectRoot 'dist\AmplifierTuner'
New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
Copy-Item -LiteralPath $binaryPath -Destination $packageDirectory -Force
Copy-Item -LiteralPath ($binaryPath + '.config') -Destination $packageDirectory -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'bin\QRCoder.dll') -Destination $packageDirectory -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'bin\QRCoder-LICENSE.txt') -Destination $packageDirectory -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination $packageDirectory -Force
$zipName = "AmplifierTuner-$version-win.zip"
$zipPath = Join-Path $projectRoot (Join-Path 'dist' $zipName)
Compress-Archive -LiteralPath $packageDirectory -DestinationPath $zipPath -Force
$sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[System.IO.File]::WriteAllText("$zipPath.sha256", "$sha256  $zipName`n", [System.Text.Encoding]::ASCII)
Write-Output "Portable release: $zipPath"
