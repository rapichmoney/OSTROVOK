function Install-OstrovokFiles {
 param([Parameter(Mandatory=$true)][string]$Source,[Parameter(Mandatory=$true)][string]$Target)
 $sourceRoot=[IO.Path]::GetFullPath($Source).TrimEnd('\')
 $targetRoot=[IO.Path]::GetFullPath($Target).TrimEnd('\')
 if($sourceRoot.Equals($targetRoot,[StringComparison]::OrdinalIgnoreCase)){return}
 if($targetRoot.StartsWith($sourceRoot+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Install folder must be outside the extracted archive'}
 if(!(Test-Path -LiteralPath (Join-Path $sourceRoot 'OSTROVOK.exe'))){throw 'OSTROVOK.exe not found in archive'}
 $paths=@((Join-Path $targetRoot 'OSTROVOK.exe'),(Join-Path $targetRoot 'DesktopIsland.exe'))
 $running=@(Get-CimInstance Win32_Process | Where-Object {$_.ExecutablePath -and $paths -contains $_.ExecutablePath})
 if($running.Count){
  if(!('OstrovokInstallClose' -as [type])){
   Add-Type @"
using System;using System.Runtime.InteropServices;
public static class OstrovokInstallClose {
 public delegate bool WindowCallback(IntPtr hwnd,IntPtr data);
 [DllImport("user32.dll")]static extern bool EnumWindows(WindowCallback callback,IntPtr data);
 [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
 [DllImport("user32.dll")]static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr a,IntPtr b);
 public static void Request(uint process){EnumWindows((hwnd,data)=>{uint owner;GetWindowThreadProcessId(hwnd,out owner);if(owner==process)PostMessage(hwnd,0x10,IntPtr.Zero,IntPtr.Zero);return true;},IntPtr.Zero);}
}
"@
  }
  foreach($entry in $running){
   $process=Get-Process -Id $entry.ProcessId -ErrorAction SilentlyContinue
   if(!$process){continue}
   try{
    # Recheck executable ownership immediately before requesting a graceful exit.
    if($paths -notcontains $process.Path){throw 'Installed process changed'}
    [OstrovokInstallClose]::Request([uint32]$process.Id)
    if(!$process.WaitForExit(20000)){throw 'OSTROVOK did not close. Save open notes and exit OSTROVOK from its tray menu, then run the installer again.'}
   }finally{$process.Dispose()}
  }
 }
 function Copy-InstallFile([string]$from,[string]$to){
  for($attempt=0;$attempt -lt 21;$attempt++){
   try{Copy-Item -LiteralPath $from -Destination $to -Force -ErrorAction Stop;return}
   catch [IO.IOException]{if($attempt -eq 20){throw};Start-Sleep -Milliseconds ([Math]::Min(100+$attempt*100,750))}
  }
 }
 $backup=Join-Path ([IO.Path]::GetTempPath()) ('OSTROVOK-install-backup-'+[guid]::NewGuid().ToString('N'))
 $written=New-Object 'System.Collections.Generic.List[object]'
 try{
  $files=@(Get-ChildItem -LiteralPath $sourceRoot -File -Recurse)
  New-Item -ItemType Directory -Path $targetRoot,$backup -Force|Out-Null
  foreach($file in $files){
   if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Links are not supported in installation archives'}
   $relative=$file.FullName.Substring($sourceRoot.Length+1)
   $destination=[IO.Path]::GetFullPath((Join-Path $targetRoot $relative))
   if(!$destination.StartsWith($targetRoot+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid installation path'}
   $saved=Join-Path $backup $relative;$existed=Test-Path -LiteralPath $destination
   if($existed){New-Item -ItemType Directory -Path (Split-Path $saved -Parent) -Force|Out-Null;Copy-InstallFile $destination $saved}
   New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force|Out-Null
   $written.Add([pscustomobject]@{path=$destination;backup=$saved;existed=$existed})
   Copy-InstallFile $file.FullName $destination
  }
 }catch{
  $failure=$_
  for($i=$written.Count-1;$i -ge 0;$i--){$entry=$written[$i];try{if($entry.existed){Copy-InstallFile $entry.backup $entry.path}else{Remove-Item -LiteralPath $entry.path -Force}}catch{Write-Warning ('Rollback copy retained at '+$backup)}}
  throw $failure
 }
 # Keep the rollback copy in the temporary folder; no user files are removed.
}
