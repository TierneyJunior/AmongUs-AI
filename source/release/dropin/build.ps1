#requires -Version 7.4
# Maintainer command. Only builds from an exported, frozen source tree. Never starts Among Us.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ReferenceRoot,
      [Parameter(Mandatory)][string]$Feed,
      [Parameter(Mandatory)][string]$Upstream,
      [Parameter(Mandatory)][string]$Dependencies,
      [Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$tools = Join-Path $root 'successor/tools/private_host_helper'
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw 'Use a fresh build directory.' }
foreach ($protected in @($root, $ReferenceRoot, $Feed, $Dependencies)) {
    if ($out.StartsWith((Resolve-Path $protected).Path.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Keep the build outside source, reference, feed and dependencies.'
    }
}
if ((Get-FileHash -LiteralPath $Upstream).Hash -ne '7f12dcf68d601aefc14a004a25997a972cdd02987db6169da73c3b63f3fd03d2') { throw 'EHR source mismatch' }
py -3.13 -ISB "$root/release/beta/stage.py" verify-source
& "$PSScriptRoot/check_menu.ps1"
py -3.13 -ISB "$root/release/beta/check_setup.py"
py -3.13 -ISB "$root/release/beta/check_orbit.py"
py -3.13 -ISB "$root/release/beta/check_studio.py"
& "$tools/Build-PrivateCandidate.ps1" -ReferenceRoot $ReferenceRoot -Feed $Feed -OutputDirectory "$out/core"
py -3.13 -ISB "$tools/verify_candidate.py" "$out/core" $Upstream
& "$root/release/beta/check_host_exit.ps1" -Build "$out/core"
py -3.13 -ISB "$PSScriptRoot/pack.py" stage $out $ReferenceRoot $Dependencies
& "$tools/Build-PrivateHost.ps1" -ReferenceRoot $ReferenceRoot -OutputDirectory "$out/plugin" -DropIn -Payload "$out/Payload.sha256"
# Compare read-only metadata from the pinned EHR reference with the supported
# profile names. This never loads the game into a process or runs its code.
$names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($group in 'crewmate','impostor_coven','neutral','composed_special') {
    $contracts = Get-Content -LiteralPath "$root/successor/bot/data/role_contracts/$group.json" -Raw | ConvertFrom-Json -AsHashtable
    foreach ($role in $contracts.roles) {
        if (!$names.Add($role.roleId)) { throw 'Duplicate role name in reference' }
    }
}
foreach ($name in 'Influencer','Tundra') {
    if (!$names.Add($name)) { throw 'Duplicate 8.1.2 role name' }
}
$actual = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath "$ReferenceRoot/BepInEx/plugins/EHR.dll").Path)
try {
    $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
    $reader = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    foreach ($type in $reader.TypeDefinitions) {
        $entry = $reader.GetTypeDefinition($type)
        if ($reader.GetString($entry.Name) -cne 'CustomRoles') { continue }
        foreach ($field in $entry.GetFields()) {
            $member = $reader.GetFieldDefinition($field)
            if ($member.Attributes -band [Reflection.FieldAttributes]::Literal) {
                [void]$actual.Add($reader.GetString($member.Name))
            }
        }
    }
    if ($names.Count -ne 587 -or !$names.SetEquals($actual)) { throw 'EHR role names differ' }
    Write-Output 'Matched all 587 EHR 8.1.2 names including modes and the unassigned entry'
} finally {
    if ($pe) { $pe.Dispose() }
    $stream.Dispose()
}
py -3.13 -ISB "$PSScriptRoot/pack.py" seal $out $ReferenceRoot $Dependencies
py -3.13 -ISB "$PSScriptRoot/check_release.py" $out
py -3.13 -ISB "$root/release/beta/stage.py" verify-source
