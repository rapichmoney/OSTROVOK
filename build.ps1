param([string]$OutputFolder = "$PSScriptRoot\artifacts\portable")
$ErrorActionPreference = 'Stop'
if ($env:OSTROVOK_MATCHER_BUILD) {
    ./tools/build-music-match.ps1 -WorkDirectory $env:OSTROVOK_MATCHER_BUILD
}
dotnet publish "$PSScriptRoot\src\OSTROVOK\OSTROVOK.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $OutputFolder
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
# Pre-rename clients validate the legacy file version and start this path.
$legacy = Join-Path $OutputFolder 'DesktopIsland.exe'
$versionInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $OutputFolder 'OSTROVOK.exe'))
$legacyVersion = '{0}.{1}.{2}.0' -f $versionInfo.FileMajorPart,$versionInfo.FileMinorPart,$versionInfo.FileBuildPart
$source = Join-Path ([IO.Path]::GetTempPath()) ("OSTROVOK-" + [guid]::NewGuid() + ".cs")
try {
    $code = [IO.File]::ReadAllText("$PSScriptRoot\tools\LegacyLauncher.cs").Replace('__VERSION__', $legacyVersion)
    [IO.File]::WriteAllText($source, $code)
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ "/out:$legacy" "/win32icon:$PSScriptRoot\src\OSTROVOK\Assets\Brand\ostrovok.ico" $source
    if ($LASTEXITCODE -ne 0 -or [Diagnostics.FileVersionInfo]::GetVersionInfo($legacy).FileVersion -ne $legacyVersion -or (Get-Item $legacy).Length -gt 1MB) { throw 'Legacy launcher check failed' }
} finally { Remove-Item -LiteralPath $source -Force -ErrorAction SilentlyContinue }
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
$capture = Join-Path $OutputFolder 'capture'
New-Item -ItemType Directory -Path $capture -Force | Out-Null
$captureTemp = Join-Path ([IO.Path]::GetTempPath()) ('OSTROVOK-capture-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $captureTemp | Out-Null
try {
    $captureZip = Join-Path $captureTemp 'ffmpeg.zip'
    & curl.exe -fLsS --retry 3 --connect-timeout 15 --max-time 120 -o $captureZip 'https://github.com/GyanD/codexffmpeg/releases/download/7.1.1/ffmpeg-7.1.1-essentials_build.zip'
    if ($LASTEXITCODE -ne 0) { throw 'FFmpeg capture download failed' }
    Expand-Archive -LiteralPath $captureZip -DestinationPath $captureTemp
    $captureSource = Join-Path $captureTemp 'ffmpeg-7.1.1-essentials_build'
    $captureExe = Join-Path $captureSource 'bin/ffmpeg.exe'
    if ((Get-FileHash -LiteralPath $captureExe -Algorithm SHA256).Hash -ne 'B90225987BDD042CCA09A1EFB5E34E9848F2D1DBF5FBCD388753A44145522997') {
        throw 'Unexpected FFmpeg capture binary'
    }
    Copy-Item -LiteralPath $captureExe,(Join-Path $captureSource 'LICENSE'),(Join-Path $captureSource 'README.txt') -Destination $capture -Force
} finally {
    $resolvedTemp = (Resolve-Path -LiteralPath $captureTemp).Path
    $expectedTemp = [IO.Path]::GetFullPath($captureTemp)
    if ($resolvedTemp -eq $expectedTemp -and (Split-Path $resolvedTemp -Leaf) -match '^OSTROVOK-capture-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolvedTemp -Recurse -Force
    }
}
if ($env:OSTROVOK_MATCHER_BUILD) {
    $recognition = Join-Path $OutputFolder 'recognition'
    New-Item -ItemType Directory -Path $recognition -Force | Out-Null
    Copy-Item -Path (Join-Path $env:OSTROVOK_MATCHER_BUILD 'dist/OSTROVOK.MusicMatch/*') -Destination $recognition -Recurse -Force
}
[xml]$project = Get-Content -LiteralPath "$PSScriptRoot\src\OSTROVOK\OSTROVOK.csproj"
$version = $project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid project version' }
$archivePath = Join-Path (Split-Path $OutputFolder -Parent) "OSTROVOK-$version-win-x64.zip"
Compress-Archive -Path "$OutputFolder\*" -DestinationPath $archivePath -Force
Get-Item -LiteralPath $archivePath
