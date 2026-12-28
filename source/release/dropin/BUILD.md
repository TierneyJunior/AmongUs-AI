# EHR AI 1.1.0 for Windows x64

This archive contains the source for EHR AI 1.1. Players need only the Windows archive and a working copy of Among Us with EHR. The [player instructions](release/dropin/Read%20me.txt) describe installation, operation and removal. The target is a private, host-controlled Local Classic room, PC 7784 with EHR 8.1.2. The map and mode are selected through the regular EHR menus. See [map and mode coverage](release/dropin/ROADMAP.md) for the experimental features and limitations. No Online matchmaking.

## Rebuild from this source snapshot

Unpack the matching source ZIP into a short empty path on Windows. Use PowerShell 7.4 or later, .NET SDK 8.0.428 and 64-bit Python 3.13 with the Windows launcher and Tk for maintainer checks. Run from the extracted root. Never put generated artifacts inside the source tree or the reference installation. The build reads a separate licensed game copy with its matching generated BepInEx references. Start that copy once with EHR and quit before using it as a reference.

Use the exact [EHR source baseline](https://github.com/Gurge44/EndlessHostRoles/archive/ce23f0d050f617a59507e5bb0fbfff751d4b5134.zip) for the historical catalog check. Its SHA-256 is 7f12dcf68d601aefc14a004a25997a972cdd02987db6169da73c3b63f3fd03d2. The baseline comes from EHR 8.0.3. The running target is EHR 8.1.2. Passing the catalog check does not certify new or changed roles.

Use an offline NuGet feed with the following official packages.

| Package | SHA-256 |
| --- | --- |
| Microsoft.Extensions.DependencyInjection.Abstractions 8.0.0 | ef92b31065a36d110b7332690a226e6fe96d35430c6f3e40ff529053ee5d80ff |
| Microsoft.Extensions.ObjectPool 8.0.0 | 17116be460b4cbabe7a79603d80daf2125d88b3033de4fd0cab1fbb015cfe648 |
| Serilog 2.12.0 | 243fae77e085a0b19d6066ac4d6293c71e4f623d96e6906fda53326c12bb1d53 |

Review [the asset list](release/dropin/dependencies.json) and its licenses. The optional fetch step downloads only those pinned public files into a new directory. You can instead supply matching cached files. The Windows package includes embedded CPython 3.14.11, the .NET 8.0.34 runtime, llama.cpp b13683 CPU binaries and Qwen3-4B-Instruct-2507 Q3_K_S (GGUF conversion by Unsloth). Keep their license files. Built-in mode needs at least 3.5 GiB of available memory when starting. The model process has a 3328 MiB job limit. No third-party executable or weights are present in the source ZIP.

~~~powershell
$game = 'D:\Reference\Game'
$feed = 'D:\Reference\Feed'
$upstream = 'D:\Reference\EHR-source.zip'
$assets = 'D:\Working\Assets'
& .\release\dropin\fetch.ps1 -Destination $assets
& .\release\dropin\build.ps1 -ReferenceRoot $game -Feed $feed -Upstream $upstream -Dependencies $assets -OutputDirectory 'D:\Working\BuildA'
~~~

Repeat the build command from a second independent extraction using a new output path. Compare both Windows ZIP SHA-256 hashes. A build exercises a real CPU model using synthetic prompts on loopback. It never launches Among Us. The 9 core offline checks, dependency notices, host-exit test, package tests and isolated inference checks all run locally. A successful build cannot establish multiplayer compatibility. See [the release plan](release/dropin/ROADMAP.md).

## Role coverage

The pinned 8.0.3 contracts describe 431 main roles, 10 ghosts, 112 modifiers or statuses, 31 mode entries and one unassigned entry. The two additional profiles in private_classic.py are based on EHR 8.1.2 [Tundra](https://github.com/Gurge44/EndlessHostRoles/blob/v8.1.2/Roles/Standard/Coven/Tundra.cs) and [Influencer](https://github.com/Gurge44/EndlessHostRoles/blob/v8.1.2/Roles/Standard/Ghost/Influencer.cs). The build compares the 587 names with the pinned 8.1.2 assembly. The offline player checks exercise 443 main and ghost profiles and 112 modifiers. Neither check proves the effects of abilities in a real match.

## Artifact boundaries

The older launcher and its historical documentation are retained as intermediate build inputs. Use release/dropin/build.ps1 to produce the final Windows archive. Only the DLL under BepInEx/plugins and the EHR-AI directory belong in the game copy. The plugin embeds a hash ledger, verifies it on a background thread and starts a private interpreter from the package. A separate receipt identifies the final plugin. The built-in runner uses a process-owned loopback address, a per-session key and isolated requests. It exits with the controller. The game's executable, Steam, EHR, game art, generated references, local credentials and session logs are excluded. Verify the outer archive against a trusted checksum before use.

Review the [mod policy](https://www.innersloth.com/among-us-mod-policy/) and [game terms](https://www.innersloth.com/terms-of-use-for-the-games/), especially sections 9 and 11. Keep the mod stamp visible. The host opts in and opens a private Local room. This mod has no specific approval for automated guests.

The project code is GPL-3.0-only. Preserve NOTICE, third-party notices and the matching source archive. The verification tools run locally and never grant publication permission. Their publicReleaseAdmitted field stays false even after a maintainer publishes a release. Check the matching release notes and checksums separately.

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.

### Crew Wanted artwork

The game draws the paper, lettering, vent, ticket buttons and seat lights from the included CrewNotice.png sheet. The left menu keeps the original buttons, labels, icons and callbacks. The yellow ticket opens the guide on demand. The paper and helmet animate on the Unity frame clock. The signed-in background stays under EHR control. The helmet and native menu text are separate. DrawNotice.ps1 contains the hand-plotted paths. Artists can render them in Windows PowerShell with WPF using a fresh output file, for example `.\DrawNotice.ps1 -Output .\Preview.png`. Rebuilding the mod uses the included bytes, so local differences in rendering libraries cannot silently change the signed-off artwork.
