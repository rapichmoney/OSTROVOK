param(
    [Parameter(Mandatory)][string]$CredentialFile,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9._-]{1,64}$')][string]$Id,
    [Parameter(Mandatory)][ValidateLength(1,120)][string]$Title,
    [Parameter(Mandatory)][ValidateLength(1,120)][string]$Status,
    [ValidateSet('running','completed','failed','cancelled')][string]$State = 'running',
    [ValidateRange(0,100)][double]$ProgressPercent,
    [ValidateRange(0,86400)][int]$RemainingSeconds
)

$ErrorActionPreference = 'Stop'
$key = Get-Content -LiteralPath $CredentialFile -Raw | ConvertFrom-Json
$request = [ordered]@{
    version = 1
    source = $key.source
    token = $key.token
    id = $Id
    title = $Title
    status = $Status
    state = $State
}
if ($PSBoundParameters.ContainsKey('ProgressPercent')) { $request.progressPercent = $ProgressPercent }
if ($PSBoundParameters.ContainsKey('RemainingSeconds')) { $request.remainingSeconds = $RemainingSeconds }

$pipe = [IO.Pipes.NamedPipeClientStream]::new('.', 'OSTROVOK.Activity.v1', [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
$timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(5))
try {
    $pipe.Connect(2000)
    $payload = [Text.Encoding]::UTF8.GetBytes(($request | ConvertTo-Json -Compress) + [char]10)
    $pipe.WriteAsync($payload, 0, $payload.Length, $timeout.Token).GetAwaiter().GetResult() | Out-Null
    $reader = [IO.StreamReader]::new($pipe, [Text.Encoding]::UTF8, $false, 1024, $true)
    try { $reply = $reader.ReadLineAsync($timeout.Token).AsTask().GetAwaiter().GetResult() | ConvertFrom-Json }
    finally { $reader.Dispose() }
    if (!$reply.accepted) { throw "OSTROVOK отклонил событие. $($reply.error)" }
}
finally {
    $timeout.Dispose()
    $pipe.Dispose()
}
