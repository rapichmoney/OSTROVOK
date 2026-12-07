param([Parameter(Mandatory=$true)][string]$PlanFile)
$ErrorActionPreference = 'Stop'
$plan = Get-Content -LiteralPath $PlanFile -Raw -Encoding UTF8 | ConvertFrom-Json
$stage = [IO.Path]::GetFullPath($plan.stage).TrimEnd('\')
$target = [IO.Path]::GetFullPath($plan.target).TrimEnd('\')
$backup = Join-Path (Split-Path $stage -Parent) 'backup'
$resultPath = Join-Path (Split-Path $stage -Parent) 'result.json'
$installed = New-Object 'System.Collections.Generic.List[object]'
function Copy-UpdateFile([string]$source,[string]$destination) {
    for($attempt=0;$attempt -lt 21;$attempt++) {
        try { Copy-Item -LiteralPath $source -Destination $destination -Force -ErrorAction Stop; return }
        catch [System.IO.IOException] {
            if($attempt -eq 20){throw}
            Start-Sleep -Milliseconds ([Math]::Min(100+$attempt*100,750))
        }
    }
}
try {
    if ($stage -eq $target -or !(Test-Path -LiteralPath (Join-Path $stage 'OSTROVOK.exe')) -or (!(Test-Path -LiteralPath (Join-Path $target 'OSTROVOK.exe')) -and !(Test-Path -LiteralPath (Join-Path $target 'DesktopIsland.exe')))) { throw 'Invalid update folders' }
    if ($plan.pid -gt 0) {
        $old = Get-Process -Id $plan.pid -ErrorAction SilentlyContinue
        if ($old -and [Math]::Abs(($old.StartTime.ToUniversalTime() - [DateTime]::Parse($plan.started).ToUniversalTime()).TotalSeconds) -gt 2) { throw 'Application process changed' }
        if ($old -and !$old.WaitForExit(30000)) { throw 'Application did not exit' }
    }
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    foreach ($file in Get-ChildItem -LiteralPath $stage -File -Recurse) {
        $relative = $file.FullName.Substring($stage.Length + 1)
        $destination = [IO.Path]::GetFullPath((Join-Path $target $relative))
        if (!$destination.StartsWith($target + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid destination' }
        $saved = Join-Path $backup $relative
        $existed = Test-Path -LiteralPath $destination
        if ($existed) { New-Item -ItemType Directory -Path (Split-Path $saved -Parent) -Force | Out-Null; Copy-UpdateFile $destination $saved }
        New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
        $installed.Add([pscustomobject]@{path=$destination;backup=$saved;existed=$existed})
        Copy-UpdateFile $file.FullName $destination
    }
    try {
        Add-Type @"
using System;using System.Runtime.InteropServices;
public static class OstrovokShellRefresh {
[DllImport("shell32.dll",CharSet=CharSet.Unicode)]public static extern int SHParseDisplayName(string name,IntPtr context,out IntPtr pidl,uint attributes,out uint result);
[DllImport("shell32.dll")]public static extern void SHChangeNotify(uint change,uint flags,IntPtr first,IntPtr second);
}
"@
        $package=Get-AppxPackage -Name DesktopIsland.Desktop -ErrorAction SilentlyContinue
        if($package){
            $pidl=[IntPtr]::Zero;[uint32]$attributes=0
            $parsed=[OstrovokShellRefresh]::SHParseDisplayName(('shell:AppsFolder\'+$package.PackageFamilyName+'!App'),[IntPtr]::Zero,[ref]$pidl,0,[ref]$attributes)
            if($parsed -eq 0 -and $pidl -ne [IntPtr]::Zero){try{[OstrovokShellRefresh]::SHChangeNotify(0x2000,0,$pidl,[IntPtr]::Zero)}finally{[Runtime.InteropServices.Marshal]::FreeCoTaskMem($pidl)}}
        }
    } catch { }
    @{success=$true;version=$plan.version} | ConvertTo-Json | Set-Content -LiteralPath $resultPath -Encoding UTF8
    if ($plan.restart) { Start-Process -FilePath (Join-Path $target 'OSTROVOK.exe') -ArgumentList '--updated', $plan.version -WindowStyle Hidden }
} catch {
    $failure = $_.Exception.Message
    for ($i=$installed.Count-1; $i -ge 0; $i--) {
        $file=$installed[$i]
        try { if ($file.existed) { Copy-UpdateFile $file.backup $file.path } else { Remove-Item -LiteralPath $file.path -Force } } catch { }
    }
    @{success=$false;error=$failure} | ConvertTo-Json | Set-Content -LiteralPath $resultPath -Encoding UTF8
    if ($plan.restart) { Start-Process -FilePath (Join-Path $target 'OSTROVOK.exe') -ArgumentList '--update-failed' -WindowStyle Hidden }
    exit 1
}
