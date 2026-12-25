#requires -Version 7.4
# Optional maintainer-only fetch. No installers, PATH changes or execution.
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$dir = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $dir) { throw 'Choose a new directory outside the source export.' }
New-Item -ItemType Directory -Path $dir | Out-Null
$record = Get-Content "$PSScriptRoot/dependencies.json" -Raw | ConvertFrom-Json -AsHashtable
foreach ($name in $record.Keys) {
    $info = $record[$name]
    if ($name -notmatch '^[A-Za-z0-9_.-]+$' -or $info.url -notlike 'https://*') { throw 'Invalid dependency' }
    $dest = Join-Path $dir $name
    Write-Host "Downloading $name"
    Invoke-WebRequest -Uri $info.url -OutFile "$dest.partial" -TimeoutSec 900 -MaximumRedirection 5
    if ((Get-Item -LiteralPath "$dest.partial").Length -ne $info.bytes -or
        (Get-FileHash -LiteralPath "$dest.partial").Hash -ne $info.sha256) { throw "Different file for $name" }
    Move-Item -LiteralPath "$dest.partial" -Destination $dest
}
