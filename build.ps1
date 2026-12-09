param([string]$OutputFolder = "$PSScriptRoot\artifacts\portable")
$ErrorActionPreference = 'Stop'
dotnet publish "$PSScriptRoot\src\OSTROVOK\OSTROVOK.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $OutputFolder
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
# Keep one compatibility entry point for updaters released before the rename.
Copy-Item -LiteralPath "$OutputFolder\OSTROVOK.exe" -Destination "$OutputFolder\DesktopIsland.exe" -Force
Copy-Item -LiteralPath "$PSScriptRoot\README.rst" -Destination $OutputFolder
Copy-Item -LiteralPath "$PSScriptRoot\LICENSE" -Destination $OutputFolder
Copy-Item -LiteralPath "$PSScriptRoot\THIRD-PARTY-NOTICES.txt" -Destination $OutputFolder
Copy-Item -LiteralPath "$PSScriptRoot\Licenses" -Destination $OutputFolder -Recurse -Force
New-Item -ItemType Directory -Path "$OutputFolder\tools" -Force | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot\tools\repair_yandex_connection.ps1" -Destination "$OutputFolder\tools\repair_yandex_connection.ps1" -Force
Copy-Item -LiteralPath "$PSScriptRoot\tools\install.ps1" -Destination "$OutputFolder\tools\install.ps1" -Force
Copy-Item -LiteralPath "$PSScriptRoot\tools\install-files.ps1" -Destination "$OutputFolder\tools\install-files.ps1" -Force
Copy-Item -LiteralPath "$PSScriptRoot\tools\install.cmd" -Destination "$OutputFolder\Установить.cmd" -Force
Copy-Item -LiteralPath "$PSScriptRoot\src\OSTROVOK\Package" -Destination $OutputFolder -Recurse -Force
[xml]$project = Get-Content -LiteralPath "$PSScriptRoot\src\OSTROVOK\OSTROVOK.csproj"
$version = $project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid project version' }
$archivePath = Join-Path (Split-Path $OutputFolder -Parent) "OSTROVOK-$version-win-x64.zip"
Compress-Archive -Path "$OutputFolder\*" -DestinationPath $archivePath -Force
Get-Item -LiteralPath $archivePath
