param([Parameter(Mandatory)][string]$Archive,[switch]$RequireSignature,[switch]$Scan)
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ('ostrovok-check-'+[guid]::NewGuid().ToString('N'))
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $Archive).Path,$root)
try {
    $signers=@()
    foreach($name in 'OSTROVOK.exe','DesktopIsland.exe'){
        $path=Join-Path $root $name
        $sig=Get-AuthenticodeSignature -LiteralPath $path
        if($sig.Status -ne 'Valid' -and ($RequireSignature -or $sig.Status -ne 'NotSigned')){throw "Signature check failed for $name ($($sig.Status))"}
        if($RequireSignature -and !$sig.TimeStamperCertificate){throw "Missing timestamp for $name"}
        if($sig.SignerCertificate){$signers+=$sig.SignerCertificate.Subject}
        Write-Output "$name $($sig.Status) SHA256 $((Get-FileHash $path).Hash)"
    }
    if($RequireSignature -and ($signers.Count -ne 2 -or $signers[0] -ne $signers[1])){throw 'Publisher mismatch'}
    if($Scan){
        $status=Get-MpComputerStatus
        if(!$status.AntivirusEnabled -or $status.AntivirusSignatureAge -gt 3){throw 'Defender unavailable or outdated'}
        $scanner=Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe'
        & $scanner -Scan -ScanType 3 -File $root -DisableRemediation
        if($LASTEXITCODE -ne 0){throw "Defender returned $LASTEXITCODE"}
    }
} finally {
    if((Split-Path $root -Leaf) -match '^ostrovok-check-[a-f0-9]{32}$'){
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
