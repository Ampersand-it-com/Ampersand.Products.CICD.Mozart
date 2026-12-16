# One permanent Python for the Google Play scripts of all games. Safe to run again: it only updates the packages.
# Outside of MEGA on purpose: a virtual environment is thousands of files.
$ErrorActionPreference = 'Stop'
$home_ = Join-Path $env:USERPROFILE '.mozart\play-python'
$python = Join-Path $home_ 'Scripts\python.exe'
if (-not (Test-Path $python)) {
    & python -m venv $home_
    if ($LASTEXITCODE -ne 0) { throw 'python -m venv failed: is Python 3 installed?' }
}
& $python -m pip install --disable-pip-version-check --quiet -r (Join-Path $PSScriptRoot 'requirements.txt')
if ($LASTEXITCODE -ne 0) { throw 'pip install failed' }
& $python -c "import google.oauth2.service_account, requests"
if ($LASTEXITCODE -ne 0) { throw 'The packages are installed but do not load' }
Write-Host "Ready: $python"
