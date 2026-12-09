param([string]$Destination=(Join-Path $env:LOCALAPPDATA 'Programs\OSTROVOK'))
$ErrorActionPreference='Stop'
$source=Split-Path $PSScriptRoot -Parent
$target=[IO.Path]::GetFullPath($Destination)
if(!(Test-Path -LiteralPath (Join-Path $source 'OSTROVOK.exe'))){throw 'OSTROVOK.exe not found'}
New-Item -ItemType Directory -Path $target -Force | Out-Null
if(![IO.Path]::GetFullPath($source).Equals($target,[StringComparison]::OrdinalIgnoreCase)){
 . (Join-Path $PSScriptRoot 'install-files.ps1')
 Install-OstrovokFiles -Source $source -Target $target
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
 # Preserve an existing identity and its notification grants, including older external locations.
 try {
  if(!(Get-AppxPackage -Name DesktopIsland.Desktop -ErrorAction SilentlyContinue)){
   & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $packageScript -AppFolder $target
   if($LASTEXITCODE){Write-Warning 'Windows notification registration is available in OSTROVOK settings.'}
  }
 }catch {Write-Warning 'Windows notification registration is available in OSTROVOK settings.'}
}
Start-Process -FilePath $exe -WorkingDirectory $target -WindowStyle Hidden
