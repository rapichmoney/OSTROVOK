param([string]$Destination=(Join-Path $env:LOCALAPPDATA 'Programs\OSTROVOK'))
$ErrorActionPreference='Stop'
$source=Split-Path $PSScriptRoot -Parent
$target=[IO.Path]::GetFullPath($Destination)
if(!(Test-Path -LiteralPath (Join-Path $source 'OSTROVOK.exe'))){throw 'OSTROVOK.exe not found'}
New-Item -ItemType Directory -Path $target -Force | Out-Null
if(![IO.Path]::GetFullPath($source).Equals($target,[StringComparison]::OrdinalIgnoreCase)){
 Get-ChildItem -LiteralPath $source|ForEach-Object {Copy-Item -LiteralPath $_.FullName -Destination $target -Recurse -Force}
}
$exe=Join-Path $target 'OSTROVOK.exe'
$shell=New-Object -ComObject WScript.Shell
foreach($folder in @([Environment]::GetFolderPath('DesktopDirectory'),[Environment]::GetFolderPath('Programs'))){
 $link=$shell.CreateShortcut((Join-Path $folder 'OSTROVOK.lnk'))
 $link.TargetPath=$exe;$link.WorkingDirectory=$target;$link.IconLocation=$exe+',0'
 $link.Description='OSTROVOK - music, lyrics, notifications and translation';$link.Save()
}
$packageScript=Join-Path $target 'Package\Register.ps1'
if(Test-Path -LiteralPath $packageScript){
 try {& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $packageScript -AppFolder $target}catch {Write-Warning 'Windows notification registration is available in OSTROVOK settings.'}
}
Start-Process -FilePath $exe -WorkingDirectory $target -WindowStyle Hidden
