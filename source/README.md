# EHR AI · 0.4.0-beta.4

Private evaluation build for Classic games on The Skeld. A licensed host manually adds independent AI guests from **Edit → EHR-AI** in a private Local room. The in-game menu also appears under Settings. Online matchmaking is outside this build. Keep this candidate private pending platform and release review.

For players, open **START HERE.html** in the separate play ZIP and follow the [host guide](successor/private_alpha/README.md). No SDK or rebuild is needed to play. Review the [role assignments](successor/CLASSIC_ASSIGNMENT.csv). The roles describe available strategies. They do not certify observed effects.

The Classic inventory is a historical baseline from EHR 8.0.3. The new game target is PC 2026.12.1 and EHR 8.1.2. Newly added or changed roles need individual review. The historical inventory check does not validate their powers.

## Rebuild on Windows x64

Use a short, local, empty folder for each extraction. Keep the extracted source tree unchanged. Extract the reviewed source ZIP and run the commands below in PowerShell 7 from its root. Check the outer ZIP against the SHA-256 supplied separately before running anything. A local file inventory can detect changes after extraction but cannot authenticate a download.

You need Git only to export a new snapshot from the private development repository. To rebuild this snapshot, use Python 3.13 x64 with Tk and the Windows launcher, .NET SDK 8.0.428, and a separate licensed PC 2026.12.1 / EHR 8.1.2 installation with generated BepInEx references. It must have run once. Supply a local copy of the [pinned EHR source archive](https://github.com/Gurge44/EndlessHostRoles/archive/ce23f0d050f617a59507e5bb0fbfff751d4b5134.zip), SHA-256 7f12dcf68d601aefc14a004a25997a972cdd02987db6169da73c3b63f3fd03d2. The build reads that archive without executing it. The checks stop if the archive differs.

Prepare a local NuGet feed containing these .nupkg files. Use the official NuGet registry. [The library checker](successor/private_alpha/beta_dependencies.py) also pins the actual library members and extra notices.

| Package | SHA-256 |
| --- | --- |
| Microsoft.Extensions.DependencyInjection.Abstractions 8.0.0 | ef92b31065a36d110b7332690a226e6fe96d35430c6f3e40ff529053ee5d80ff |
| Microsoft.Extensions.ObjectPool 8.0.0 | 17116be460b4cbabe7a79603d80daf2125d88b3033de4fd0cab1fbb015cfe648 |
| Serilog 2.12.0 | 243fae77e085a0b19d6066ac4d6293c71e4f623d96e6906fda53326c12bb1d53 |

Replace the four input paths below. Output folders must be new and outside the game, feed and source tree. Use a fresh work directory for every build. These commands compile, verify and package. They never launch a game or send a release.

~~~powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$game = 'D:\Reference\LocalGame'
$feed = 'D:\Reference\Feed'
$ehr = 'D:\Reference\EHR-source.zip'
$work = 'D:\BuildA'
$tools = '.\successor\tools\private_host_helper'
if ((Get-FileHash -LiteralPath $ehr).Hash -ne '7f12dcf68d601aefc14a004a25997a972cdd02987db6169da73c3b63f3fd03d2') { throw 'Archive mismatch' }
py -3.13 -I -S -B .\release\beta\stage.py verify-source
py -3.13 -I -S -B .\release\beta\check_setup.py
& "$tools\Build-PrivateCandidate.ps1" -ReferenceRoot $game -Feed $feed -OutputDirectory "$work\compiled"
py -3.13 -I -S -B "$tools\verify_candidate.py" "$work\compiled" $ehr
& .\release\beta\check_host_exit.ps1 -Build "$work\compiled"
py -3.13 -I -S -B .\successor\private_alpha\pack_private.py --candidate "$work\compiled" --game $game --out "$work\kit"
py -3.13 -I -S -B .\release\beta\stage.py verify-source
~~~

The source test reads a nested historical workflow as inert text. No GitHub Actions run is needed. The SDK restores pinned packages from the supplied feed. Game references, generated files, debug symbols, model weights, saved games and private logs stay outside the release. Program names and assembly references alone do not grant redistribution rights.

Repeat from a second extraction under another path, using a new work folder. To compare the two builds and create the independent-PC check, supply the source ZIP and the two generated play ZIPs.

~~~powershell
$name = 'EHR-AI-0.4.0-beta.4-private.zip'
py -3.13 -I -S -B .\release\beta\stage.py compare 'D:\EHR-AI-0.4.0-beta.4-source.zip' "D:\BuildA\kit\$name" "D:\BuildB\kit\$name" 'D:\Review'
~~~

The comparison must find identical ZIP bytes. A successful comparison confirms only those builds. Keep the verification results separate from observed game outcomes. The manifest leaves public release disabled. Never upload the private development history or an installation folder.

## Sources and limitations

[Project license](LICENSE) · [Attribution](NOTICE) · [EHR license](release/beta/EHR-LICENSE.txt) · [Hazel changes](successor/third_party/impostor-hazel/UPSTREAM.md) · [Library provenance](successor/tools/lightweight_transport_hazel/DEPENDENCY_PROVENANCE.md)

Original EHR-AI work is under GPL-3.0-only. Upstream elements keep their own terms and notices. The EHR role handbook is derived from the pinned English language file. Use the included importer with its offline source-file option to regenerate it. Companion PC checks save comparison fingerprints locally. Share only the small aggregate result after reviewing it.

See the [Innersloth mod policy](https://www.innersloth.com/among-us-mod-policy/) and [game terms](https://www.innersloth.com/terms-of-use-for-the-games/), especially sections 9 and 11. The policy calls for a visible mod stamp. The pinned EHR host calls ShowModStamp in ClientPatch.cs. The policy and terms do not establish specific approval of automated headless guests. Clarify this before any distribution decision.

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
