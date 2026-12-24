# Stages build outputs and a receipt outside the reference tree. Does not install anything.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReferenceRoot,
    [Parameter(Mandatory)][string]$Feed,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$tools = Split-Path $PSScriptRoot
$source = Split-Path $tools
$root = (Resolve-Path -LiteralPath $ReferenceRoot).Path
$feedPath = (Resolve-Path -LiteralPath $Feed).Path
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw 'Choose an unused output directory.' }
foreach ($path in @($root, (Split-Path $source), $feedPath)) {
    if ($out.StartsWith($path.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Keep build artifacts separate from the game, repository and feed.'
    }
}
$version = & dotnet --version
if ($LASTEXITCODE -or $version -ne '8.0.428') { throw 'Expected SDK 8.0.428' }
$snapshot = Join-Path (Split-Path $source) 'SOURCE.json'
if (Test-Path -LiteralPath $snapshot) {
    $record = Get-Content -LiteralPath $snapshot -Raw -Encoding utf8 | ConvertFrom-Json
    $head = $record.revision
    if ($record.schema -ne 1 -or $head -cnotmatch '^[0-9a-f]{40}$') { throw 'Invalid export identity' }
    & py -3.13 -I -S -B (Join-Path (Split-Path $source) 'release\beta\stage.py') verify-source
    if ($LASTEXITCODE) { throw 'Source export does not match its inventory' }
} else {
    $head = & git -C $source rev-parse HEAD
    if ($LASTEXITCODE) { throw 'Cannot identify checkout' }
}
$prevCache = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = "$out\packages"
try {
    $helper = & "$PSScriptRoot\Build-PrivateHost.ps1" -ReferenceRoot $root -OutputDirectory "$out\helper"
    foreach ($project in @('headless_runtime_host\HeadlessRuntimeHost','lan_admission_probe\LanAdmissionProbe')) {
        $file = "$tools\$project.csproj"
        & dotnet restore $file --locked-mode --source $feedPath -p:NuGetAudit=false "-p:ArtifactsPath=$out" --verbosity quiet
        if ($LASTEXITCODE) { throw "Failed local restore for $project" }
        # Do not embed local output paths in the PE debug directory. The runtime
        # is launched through dotnet, so the SDK's machine-specific apphost is unnecessary.
        & dotnet build $file -c Release --no-restore "-p:ArtifactsPath=$out" -p:DebugType=None -p:DebugSymbols=false -p:UseAppHost=false -p:EnableSourceControlManagerQueries=false --verbosity quiet
        if ($LASTEXITCODE) { throw "Failed compilation for $project" }
    }
    $inputs = @('headless_runtime_host','lan_admission_probe','private_host_helper','lightweight_peer',
        'lightweight_transport','lightweight_transport_hazel','..\third_party\impostor-hazel') |
        ForEach-Object { Get-ChildItem -LiteralPath "$tools\$_" -Recurse -File } |
        Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' -and $_.Name -match '\.(cs|csproj|props|targets|ps1|py|lock.json)$' }
    $inputs += @(Get-ChildItem -LiteralPath "$source\bot" -Filter '*.py' -File -Recurse)
    $inputs += @(Get-ChildItem -LiteralPath "$source\bot\data" -File -Recurse |
        Where-Object { $_.Extension -in '.json','.tsv' })
    $inputs += Get-Item -LiteralPath "$source\CLASSIC_ASSIGNMENT.csv"
    $inputs += Get-Item -LiteralPath "$tools\classic_assignment.py", "$tools\lightweight_transport_hazel\DEPENDENCY_PROVENANCE.md"
    $inputs += Get-Item -LiteralPath "$source\third_party\impostor-hazel\LICENSE", "$source\third_party\impostor-hazel\UPSTREAM.md"
    $inputs += @(Get-ChildItem -LiteralPath "$source\private_alpha" -File |
        Where-Object { $_.Extension -in '.py','.cmd','.md','.csv','.json','.html','.png' })
    $inputs += @(Get-ChildItem -LiteralPath "$tools\lightweight_transport_hazel\licenses" -Filter '*.txt' -File)
    $files = @($inputs | Sort-Object FullName | ForEach-Object {
        [ordered]@{name=$_.FullName.Substring($source.Length+1); sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
    })
    $outputs = @(Get-ChildItem -LiteralPath "$out\bin" -Recurse -File | Sort-Object FullName | ForEach-Object {
        [ordered]@{name=$_.FullName.Substring($out.Length+1); sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
    })
    $packages = @(Get-ChildItem -LiteralPath "$out\packages" -Filter '*.nupkg' -Recurse -File | Sort-Object Name | ForEach-Object {
        [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
    })
    [ordered]@{
        status='compiled-only'; sdk=$version; baseCommit=$head; target='PC 2026.12.1 / EHR 8.1.2'
        helper=$helper; privateMatch=5; inputs=$files; dependencies=$packages; outputs=$outputs
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$out\candidate.json" -Encoding utf8
    Get-FileHash -LiteralPath "$out\candidate.json"
}
finally { $env:NUGET_PACKAGES = $prevCache }
