# Tests only the local process evidence predicate after the verified build. No game.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Build)
$ErrorActionPreference = 'Stop'
$manifest = Get-Content -LiteralPath (Join-Path $Build 'candidate.json') -Encoding utf8 -Raw | ConvertFrom-Json
$library = 'bin\HeadlessRuntimeHost\release\LightweightTransport.dll'
$output = @($manifest.outputs | Where-Object { $_.name -eq $library })
$path = (Resolve-Path -LiteralPath (Join-Path $Build $library)).Path
if ($output.Count -ne 1 -or (Get-FileHash -LiteralPath $path).Hash -ne $output[0].sha256) {
    throw 'Build mismatch'
}
$assembly = [Reflection.Assembly]::LoadFrom($path)
$method = $assembly.GetType('EHR.LightweightTransport.PrivateMatchClient', $true).GetMethod(
    'CleanHostExit', [Reflection.BindingFlags]'Static,NonPublic')
if (!$method) { throw 'Missing process lifetime check' }
$python = (Get-Command py -CommandType Application | Select-Object -First 1).Source
foreach ($code in @(0, 1)) {
    $snippet = '"import time,sys;time.sleep(1);sys.exit(' + $code + ')"'
    $child = Start-Process -FilePath $python -ArgumentList @('-3.13','-I','-S','-B','-c',$snippet) -PassThru -WindowStyle Hidden
    $bound = $null
    try {
        $bound = [Diagnostics.Process]::GetProcessById($child.Id)
        $null = $bound.SafeHandle
        if ($method.Invoke($null, @($bound))) { throw 'Running host marked closed' }
        if (!$child.WaitForExit(8000) -or $child.ExitCode -ne $code) { throw 'Synthetic child failed' }
        if ($method.Invoke($null, @($bound)) -ne ($code -eq 0)) { throw 'Wrong exit evidence' }
    } finally {
        if ($bound) { $bound.Dispose() }
        $child.Dispose()
    }
}
Write-Output 'PASS original handle rejects two live processes and nonzero exit, accepts clean exit'
