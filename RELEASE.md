# EHR AI 0.4.0-beta.2 · Orbital

The launcher and in-game controls now share the same red helmet logo. Open **Edit → EHR-AI** in the lobby or use **Settings → EHR-AI**. The launcher gives clearer messages if the Windows settings backup fails or times out. A failed backup stops the launch.

## What we checked in beta.2

- All 18 setup tests and 9 offline checks passed.
- We checked the launcher artwork and opened the controls in a private Windows VM lobby. The test host closed normally.
- The 141-file play kit matched the 313-file source snapshot. See [checksums](SHA256SUMS.txt).
- We did not rerun a full match or confirm the independent PC setup fix in this build.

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

- Full rooms can lose all guests together. The controller reported `lost-local-authority` after `transport-RemoteDisconnected`. The root cause is unknown. If this happens, quit and let cleanup finish. Disregard the solo outcome.
- Chat may repeat or invent details. Low memory can leave guests silent. Local navigation can take over when the model names an unavailable destination.
- The backup error reported on a second PC remains undiagnosed. [Troubleshooting](SUPPORT.md)
- No public matchmaking, cross-version compatibility or complete live validation of the role catalog is claimed.

## About the downloads

This free community beta is for private Local play. The release uses the original tested preview files. The build-time private review labels remain in the files so their hashes stay verifiable. No endorsement or separate approval for headless players from Innersloth is claimed. Please review the [mod policy](https://www.innersloth.com/among-us-mod-policy/) and [game terms](https://www.innersloth.com/terms-of-use-for-the-games/).

The [checksums](SHA256SUMS.txt) identify the reviewed source and play archives only. GitHub-generated repository archives have different contents. The [build instructions](source/README.md) specify inputs and verification. Any changed launcher needs a new build, matching source and new checksums.

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
