param([string]$Python='python')
$ErrorActionPreference='Stop'
& $Python -m pip install -r (Join-Path $PSScriptRoot 'requirements-phonetic.txt')
if($LASTEXITCODE){throw 'Alignment dependencies failed to install'}
# Use the model loader only; WhisperX ASR/diarization dependencies are deliberately excluded.
& $Python -m pip install --no-deps whisperx==3.3.4
if($LASTEXITCODE){throw 'Alignment model loader failed to install'}
