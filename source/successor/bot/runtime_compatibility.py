"""Exact reviewed runtime metadata, shared by diagnostics and production startup.

This is a compatibility restriction, not a live-installation certification.
No network, file access, inference or hardware detection occurs on import.
"""
from __future__ import annotations

import re
from bridge_compatibility import SOURCE_BRIDGE_VERSION

GAME_VERSIONS = frozenset({'2026.9.29', '19.0.0'})
EHR_VERSION = '8.0.3'


def version(value):
    return value if (type(value) is str and len(value) <= 128 and re.fullmatch(
        r'[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?(?:[-+][0-9A-Za-z._+-]{1,96})?', value)) else None


def supported_environment():
    return {
        'gameVersions': sorted(GAME_VERSIONS), 'ehrVersion': EHR_VERSION,
        'architecture': 'X64', 'ehrBackend': 'il2cpp',
        'bridgeSourceVersion': SOURCE_BRIDGE_VERSION,
        'nativePlatform': 'Windows', 'gameApiReference': 'AmongUs.GameLibs.Steam 2026.9.29',
        'buildSdkCi': '.NET SDK 8.0.x', 'bridgeTargetFramework': 'net6.0',
        'pythonCi': '3.13', 'pythonSyntaxMinimum': '3.10',
        'installation': 'Full EHR IL2CPP x64 runtime package with its custom interop; a DLL-only upgrade is insufficient.',
        'storefrontScope': 'Steam API reference; Epic/Microsoft Store parity is not certified by compilation.',
        'levelImposterSupported': False, 'hardwareCapacityVerified': False,
        'liveGameplayVerified': False,
    }


def supported_runtime(runtime):
    # Hot-path version of the same identity check, without constructing a report.
    return (type(runtime) is dict and type(runtime.get('version')) is int and runtime['version'] == 1
            and type(runtime.get('gameVersion')) is str and runtime['gameVersion'] in GAME_VERSIONS
            and runtime.get('ehrVersion') == EHR_VERSION and runtime.get('processArchitecture') == 'X64'
            and runtime.get('ehrBackend') == 'il2cpp')


def runtime_diagnostic(state):
    runtime = state.get('runtime') if type(state) is dict else None
    runtime = runtime if type(runtime) is dict else {}
    architecture = runtime.get('processArchitecture')
    architecture = architecture if architecture in ('X64', 'X86', 'Arm', 'Arm64') else None
    backend = runtime.get('ehrBackend')
    backend = backend if backend in ('il2cpp', 'unknown') else None
    game, ehr = version(runtime.get('gameVersion')), version(runtime.get('ehrVersion'))
    schema = type(runtime.get('version')) is int and runtime['version'] == 1
    matches = supported_runtime(runtime)
    return {'supported': matches, 'code': 'target-metadata-matches' if matches else
            'runtime-mismatch' if schema else 'runtime-unavailable',
            'observed': {'gameVersion': game, 'ehrVersion': ehr, 'architecture': architecture,
                         'ehrBackend': backend, 'loaderAssemblyVersion': version(runtime.get('loaderAssemblyVersion')),
                         'loaderInformationalVersion': version(runtime.get('loaderInformationalVersion')),
                         'customInteropVerified': False, 'liveGameplayVerified': False},
            'supportedEnvironment': supported_environment()}
