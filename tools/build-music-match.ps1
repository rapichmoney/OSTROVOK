param([Parameter(Mandatory)][string]$WorkDirectory)
$ErrorActionPreference = 'Stop'
python -m venv (Join-Path $WorkDirectory 'venv')
if ($LASTEXITCODE) { throw 'Music matcher environment failed' }
$python = Join-Path $WorkDirectory 'venv/Scripts/python.exe'
& $python -m pip --disable-pip-version-check install 'shazamio==0.9.0' 'shazamio-core==2.0.0' 'pyinstaller==6.20.0'
if ($LASTEXITCODE) { throw 'Music matcher dependencies failed' }
& $python -m PyInstaller --noconfirm --onedir --name OSTROVOK.MusicMatch --distpath (Join-Path $WorkDirectory 'dist') --workpath (Join-Path $WorkDirectory 'build') --specpath $WorkDirectory (Join-Path $PSScriptRoot 'music_match.py')
if ($LASTEXITCODE) { throw 'Music matcher packaging failed' }
$licenses = Join-Path $WorkDirectory 'dist/OSTROVOK.MusicMatch/licenses'
New-Item -ItemType Directory -Path $licenses -Force | Out-Null
foreach ($package in Get-ChildItem (Join-Path $WorkDirectory 'venv/Lib/site-packages') -Directory -Filter '*.dist-info') {
    foreach ($file in Get-ChildItem $package.FullName -Recurse -File | Where-Object Name -Match '^(license|copying|notice)') {
        $relative = $file.FullName.Substring($package.FullName.Length + 1)
        $destination = Join-Path $licenses (Join-Path $package.Name $relative)
        New-Item -ItemType Directory -Path (Split-Path $destination) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $destination
    }
}
