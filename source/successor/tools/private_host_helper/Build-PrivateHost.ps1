# Compile against the isolated PC 2026.12.1 VM references. Never deploy or launch.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReferenceRoot,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$DropIn,
    [string]$Payload
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $ReferenceRoot).Path
$out = [IO.Path]::GetFullPath($OutputDirectory)
if ($out.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or
    (Test-Path -LiteralPath $out)) { throw 'Use a new output directory outside the game.' }
$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$compiler = Join-Path (Split-Path $dotnet) 'sdk\8.0.428\Roslyn\bincore\csc.dll'
if (!(Test-Path -LiteralPath $compiler)) { throw 'Missing pinned .NET SDK 8.0.428' }
$checks = @{
    'BepInEx\plugins\EHR.dll' = 'E149C6A2973F440F1CABD12F15C5F2D32FC041EA1D21461FBB899D24FB273561'
    'BepInEx\interop\Assembly-CSharp.dll' = '8F3E38F4A88C2AA81FE44EA6DB6A5BD7583ABAE5265C5F95EC8D632F7917711D'
}
foreach ($file in $checks.Keys) {
    if ((Get-FileHash -LiteralPath (Join-Path $root $file)).Hash -ne $checks[$file]) { throw "Unexpected $file" }
}
$refs = @(Get-ChildItem -LiteralPath "$root\dotnet" -Filter '*.dll' -File |
    Where-Object { $_.Name -notlike '*.Native.dll' -and $_.Name -match '^(System\.|netstandard\.|mscorlib\.|Microsoft\.CSharp\.)' } |
    Sort-Object Name | ForEach-Object { $_.FullName })
$refs += @('0Harmony','BepInEx.Core','BepInEx.Unity.IL2CPP','BepInEx.Unity.Common','Il2CppInterop.Runtime' |
    ForEach-Object { "$root\BepInEx\core\$_.dll" })
$refs += @('Assembly-CSharp','Assembly-CSharp-firstpass','Il2Cppmscorlib','Il2CppSystem','Il2CppSystem.Core',
    'UnityEngine.CoreModule','UnityEngine.Physics2DModule','UnityEngine','UnityEngine.UI','Unity.TextMeshPro','Hazel',
    'UnityEngine.ImageConversionModule','UnityEngine.IMGUIModule','UnityEngine.TextRenderingModule','UnityEngine.InputLegacyModule' |
    ForEach-Object { "$root\BepInEx\interop\$_.dll" })
$refs += "$root\BepInEx\plugins\EHR.dll"
$sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Sort-Object Name |
    ForEach-Object { $_.FullName })
$arguments = @($refs | ForEach-Object { "-r:$_" })
New-Item -ItemType Directory -Path $out -ErrorAction Stop | Out-Null
$dll = Join-Path $out 'EHRAI.PrivateHost.dll'
$icon = (Resolve-Path -LiteralPath "$PSScriptRoot\..\..\private_alpha\Orbital-icon.png").Path
if ($DropIn) {
    if (!$Payload -or !(Test-Path -LiteralPath $Payload -PathType Leaf)) { throw 'Use release/dropin/build.ps1 to bind the controller.' }
    $arguments += "-resource:$Payload,Payload.sha256"
    $extra = (Resolve-Path "$PSScriptRoot/../../../release/dropin").Path
    $sources += "$extra/DropIn.cs", "$extra/Presentation.cs", "$extra/Title.cs", "$extra/TitleRail.cs"
    $arguments += "-resource:$extra/CrewNotice.png,CrewNotice.png"
    $arguments += '-define:EHR_DROPIN'
    $arguments += "-resource:$extra/attach.py,Attach.py"
}
& $dotnet $compiler "-resource:$icon,Orbital.png" -nologo -nostdlib -target:library -deterministic -optimize+ "-out:$dll" @arguments @sources
if ($LASTEXITCODE) { throw 'Host helper compilation failed' }
$resources = if ($DropIn) { @("$extra/CrewNotice.png","$extra/attach.py",$Payload) } else { @() }
@($compiler) + $refs + $sources + $resources + @($icon, $dll) | ForEach-Object {
    $hash = Get-FileHash -LiteralPath $_
    [pscustomobject]@{file = [IO.Path]::GetFileName($_); sha256 = $hash.Hash}
} | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath "$out\build.json"
(Get-FileHash -LiteralPath $dll).Hash
