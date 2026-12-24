# EHR AI beta.4 · Cockpit

**Run EHR AI from inside Among Us.** Click the red helmet in the lobby's Edit menu. Cockpit brings angled buttons, pixel icons, live seat lights and rotating tips to your game. The main menu stays clear for EHR.

### Get playing

1. [Download the Windows drop-in ZIP](https://github.com/TierneyJunior/AmongUs-AI/releases/download/v0.4.0-beta.4-cockpit/EHR-AI-0.4.0-beta.4-Cockpit-drop-in.zip). Use a backed-up game copy with **Among Us PC 7784** and **EHR 8.1.2** already working.
2. Quit the game. Merge the extracted **BepInEx** and **EHR-AI** folders beside **Among Us.exe**. Stop if asked to replace files.
3. Launch **Among Us.exe**. Host a private **Local → Classic** game on **The Skeld**. Tell everyone bots will join. Choose **Edit → helmet → Add & run**.

[Beginner guide](https://github.com/TierneyJunior/AmongUs-AI/blob/v0.4.0-beta.4-cockpit/README.md) · [Setup and removal](https://github.com/TierneyJunior/AmongUs-AI/blob/v0.4.0-beta.4-cockpit/SUPPORT.md) · [Original beta.4 launcher](https://github.com/TierneyJunior/AmongUs-AI/releases/tag/v0.4.0-beta.4)

### Tested on Windows

Three AI guests joined the host in a private VM lobby. Both menu entry points, the seat display, Models & voting, returning to EHR and clean shutdown worked. The controller exited with code 0. This check covered the lobby only. A full match and a second PC remain unverified for Cockpit.

### For developers

The source supplement overlays the [original beta.4 source](https://github.com/TierneyJunior/AmongUs-AI/releases/tag/v0.4.0-beta.4). [Build instructions](https://github.com/TierneyJunior/AmongUs-AI/blob/v0.4.0-beta.4-cockpit/cockpit/release/dropin/BUILD.md) · [Checksums](https://github.com/TierneyJunior/AmongUs-AI/blob/v0.4.0-beta.4-cockpit/cockpit/SHA256SUMS.txt). The rebuilt plugin matched the tested DLL byte for byte.

---

# EHR AI 0.4.0-beta.4 · Watch the crew think

For private Local Classic on The Skeld, Among Us PC build 7784 and EHR 8.1.2. Extract the play ZIP into an empty folder and open **START.cmd**. In the lobby, choose **Edit → helmet → Add & run**.

## What's new

- Select one of six personalities per guest in **Crew**. They influence how the model speaks, weighs risk and pursues its role.
- Try OpenAI, Claude, Gemini, DeepSeek or OpenRouter per seat. Cloud use is optional and may cost money. Get everyone's consent before sharing chat or observations. Keep a supported local model installed.
- Use **Spectator debug** as an observer to inspect a guest's goals, memories, trust, suspicions and meeting plans. Leave it off during competitive play.
- Enable replays before a match to follow guest trails, jump between highlights or slow down the action on a schematic map. Keep these private.
- START.cmd checks for Python and .NET and offers installation through Windows Package Manager. You still supply the game, EHR and any models.
- The [project showcase](https://tierneyjunior.github.io/AmongUs-AI/) includes a short gameplay video, screenshots from beta.3 and a first-game guide.

## Beta.4 checks on Windows 11

One graphical host and three AI crewmates played a complete match with local models. Two guests repaired the reactor. The host called a meeting and skipped. The guests sent eight confirmed meeting messages and cast three votes. The host Impostor was ejected. All three guests acknowledged the result and rejoined through Play Again. Normal shutdown completed with zero dropped guests and both exit codes zero.

The live observer showed distinct locations and alarm memories. The offline replay recorded 94 events, including seven plans and five goals, and 390 position samples. A scripted playback check exercised highlights, trails and seat filtering. Saved action counts matched all three seats in the controller log.

All 18 setup tests and nine offline checks passed. The play archive contains 144 files and the source snapshot contains 318. The VM already had both runtimes. Windows Package Manager found both packages, but a clean installation remains untested. The five cloud integrations used simulated responses only. No paid request was made.

Some model goals were vague or repeated instructions. The scheduler recorded six route choices, eleven expirations and seven fallbacks. These counts measure different events. One ejection briefly showed a stray formatting tag. A single three-guest run cannot establish full-room reliability or the effect of each personality. The larger test below used beta.3.

## Previous beta.3 results

### Full-room test on Windows

One Local Classic match on The Skeld ran for about 21 minutes with a graphical host and 14 independent guests. The Impostor won with 8 kills. All 14 clients acknowledged the same result after 6 meetings, 41 confirmed messages and 51 votes. The host skipped the first two votes and was then eliminated. All 14 returned to the lobby after Play Again. The in-game stop button drained the clients and the host and controller both exited normally. No additional human participants joined.

The offline replay included 83 goals, 35 plans, 41 chat lines and 51 votes. Saved counts matched the round log for every seat. The most frequently visited location was recorded as the hall for every bot. This summary currently offers little distinction between players. History is attached to seat numbers only.

The scheduler logged 106 model route choices, 181 expirations and 256 fallbacks. The guests continue moving with local logic when a model is unavailable or late. These counters cover different events and should not be added together.

A preliminary all-Crewmate round ended immediately. It is excluded from the gameplay result. See [preset help](SUPPORT.md).

## Earlier gameplay results from beta.1

**14-guest milestone — PASS (owner accepted).** The host filled every free seat and the guests played through two meetings. This decision covers capacity and participation. It leaves the disconnect issue open.

| Windows VM check | Result | Evidence |
| --- | --- | --- |
| Five guests | Pass | All five reached results and returned. Manual stop and game shutdown completed normally. |
| Fourteen guests | Pass for capacity | 14 confirmed connections, 28 task completions, 22 meeting messages and 17 votes. |
| Quiet vote | Pass in two meetings | All 17 guest votes followed the chat cutoff. No guest chat was sent during voting only. |
| Full-room finish | Failed | All 14 connections dropped before the controller confirmed results. Full-room rematch remains unverified. |
| Profile comparison | Review | Five runtime files and two Unity session counters changed. The checked original game inputs matched. |
| Independent Windows setup | Pending | The second PC encountered a truncated backup error. A VM reproduction of the export succeeded. |

One graphical host participated in the VM checks. No additional human participants were tested. Earlier alpha results in the source are historical.

## Known issues

- An earlier beta lost all guests together. The issue did not recur in the completed beta.3 match. More full-room runs are needed to measure reliability. In that earlier run, the controller reported `lost-local-authority` after `transport-RemoteDisconnected`. The root cause is unknown. If this happens, quit and let cleanup finish. Disregard the solo outcome.
- Chat may repeat or invent details. Low memory can leave guests silent. Local navigation can take over when the model names an unavailable destination.
- The backup error reported on a second PC remains undiagnosed. [Troubleshooting](SUPPORT.md)
- No public matchmaking, cross-version compatibility or complete live validation of the role catalog is claimed.

## About the downloads

This free community beta is for private Local play. The release uses the original tested preview files. The build-time private review labels remain in the files so their hashes stay verifiable. No endorsement or separate approval for headless players from Innersloth is claimed. Please review the [mod policy](https://www.innersloth.com/among-us-mod-policy/) and [game terms](https://www.innersloth.com/terms-of-use-for-the-games/).

The [checksums](SHA256SUMS.txt) identify the reviewed source and play archives only. GitHub-generated repository archives have different contents. The [build instructions](source/README.md) specify inputs and verification. Any changed launcher needs a new build, matching source and new checksums.

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
