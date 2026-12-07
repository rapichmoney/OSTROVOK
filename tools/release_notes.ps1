param([string]$InputFile,[Parameter(Mandatory=$true)][string]$OutputFile)
$ErrorActionPreference='Stop'
if(!$InputFile){$InputFile=Join-Path (Split-Path $PSScriptRoot -Parent) 'RELEASE_NOTES.txt'}
$notes=[IO.File]::ReadAllText($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InputFile))
$headings=[regex]::Matches($notes,'(?m)^## ')
if($headings.Count -ge 3){$notes=$notes.Substring(0,$headings[2].Index)}
[IO.File]::WriteAllText($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFile),$notes.TrimEnd()+"`n",[Text.UTF8Encoding]::new($false))
