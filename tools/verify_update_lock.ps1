param([string]$Helper=(Join-Path $PSScriptRoot 'apply-update.ps1'))
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) ('OSTROVOK-update-'+[Guid]::NewGuid().ToString('N'))))
if(!$root.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()),[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid test directory'}
$stage=Join-Path $root 'stage';$target=Join-Path $root 'installed'
New-Item -ItemType Directory -Path $stage,$target -Force | Out-Null
$lock=$null
try{
 Set-Content -LiteralPath (Join-Path $stage 'DesktopIsland.exe') -Value 'updated payload'
 Set-Content -LiteralPath (Join-Path $target 'DesktopIsland.exe') -Value 'previous payload'
 $plan=Join-Path $root 'plan.json'
 @{stage=$stage;target=$target;pid=0;version='test';restart=$false}|ConvertTo-Json|Set-Content -LiteralPath $plan -Encoding UTF8
 $lock=[IO.File]::Open((Join-Path $target 'DesktopIsland.exe'),[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
 $watch=[Diagnostics.Stopwatch]::StartNew()
 $p=Start-Process powershell.exe -WindowStyle Hidden -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+[IO.Path]::GetFullPath($Helper)+'"'),'-PlanFile',('"'+$plan+'"')) -PassThru
 Start-Sleep -Milliseconds 1100
 $lock.Dispose();$lock=$null
 if(!$p.WaitForExit(25000)){throw 'Updater did not finish'}
 $result=Get-Content -LiteralPath (Join-Path $root 'result.json') -Raw|ConvertFrom-Json
 if(!$result.success -or (Get-Content -LiteralPath (Join-Path $target 'DesktopIsland.exe') -Raw).Trim() -ne 'updated payload'){throw 'Temporary file lock was not recovered'}
 if((Get-Content -LiteralPath (Join-Path $root 'backup\DesktopIsland.exe') -Raw).Trim() -ne 'previous payload'){throw 'Rollback copy is invalid'}
 [pscustomobject]@{temporaryLockRecovered=$true;rollbackCopyPreserved=$true;elapsedMs=$watch.ElapsedMilliseconds}|ConvertTo-Json
}finally{
 if($lock){$lock.Dispose()}
 if($root.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()),[StringComparison]::OrdinalIgnoreCase)){Remove-Item -LiteralPath $root -Recurse -Force}
}
