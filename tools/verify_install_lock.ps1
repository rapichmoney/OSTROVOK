param([string]$Helper=(Join-Path $PSScriptRoot 'install-files.ps1'))
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ('OSTROVOK-installer-test-'+[guid]::NewGuid().ToString('N'))
$source=Join-Path $root 'source';$target=Join-Path $root 'target'
New-Item $source,$target -ItemType Directory -Force|Out-Null
Set-Content (Join-Path $source 'OSTROVOK.exe') 'new executable'
Set-Content (Join-Path $source 'zz-data.txt') 'new data'
Set-Content (Join-Path $target 'OSTROVOK.exe') 'old executable'
Set-Content (Join-Path $target 'zz-data.txt') 'old data'
Set-Content (Join-Path $target 'settings.json') 'preserved settings'
$invoke=Join-Path $root 'invoke.ps1'
@'
param($Helper,$Source,$Target)
$ErrorActionPreference='Stop'
. $Helper
Install-OstrovokFiles -Source $Source -Target $Target
'@|Set-Content $invoke
function Start-InstallTest{
 $child=Start-Process powershell.exe -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $root ([guid]::NewGuid().ToString('N')+'.err')) -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+$invoke+'"'),'-Helper',('"'+[IO.Path]::GetFullPath($Helper)+'"'),'-Source',('"'+$source+'"'),'-Target',('"'+$target+'"'))
 # Cache the handle before a short-lived child exits; otherwise PowerShell can report a null exit code.
 $null=$child.Handle
 return $child
}
$lock=[IO.File]::Open((Join-Path $target 'OSTROVOK.exe'),[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
try{
 $process=Start-InstallTest
 Start-Sleep -Milliseconds 1800
 $lock.Dispose();$lock=$null
 if(!$process.WaitForExit(30000)-or $process.ExitCode -ne 0){Get-ChildItem $root -Filter '*.err'|ForEach-Object{Get-Content $_.FullName};throw 'Installer did not recover temporary executable lock'}
 if((Get-Content (Join-Path $target 'OSTROVOK.exe') -Raw).Trim() -ne 'new executable'){throw 'Executable not replaced'}
 if((Get-Content (Join-Path $target 'settings.json') -Raw).Trim() -ne 'preserved settings'){throw 'User settings changed'}
 Set-Content (Join-Path $target 'OSTROVOK.exe') 'old executable'
 $lock=[IO.File]::Open((Join-Path $target 'zz-data.txt'),[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
 $process=Start-InstallTest
 if(!$process.WaitForExit(30000)-or $process.ExitCode -eq 0){throw 'Installer ignored permanently locked file'}
 if((Get-Content (Join-Path $target 'OSTROVOK.exe') -Raw).Trim() -ne 'old executable'){throw 'Installer failed to restore old executable'}
 [pscustomobject]@{temporaryExecutableLockRecovered=$true;settingsPreserved=$true;failedInstallRolledBack=$true}|ConvertTo-Json
}finally{if($lock){$lock.Dispose()}}
