# 0.4.0-beta.1 · First public beta

**14-guest milestone — PASS (owner accepted).** The host filled every free seat and the guests played through two meetings. This decision covers capacity and participation. It leaves the disconnect issue open.

| Windows VM check | Result | Evidence |
| --- | --- | --- |
| Rebuild | Pass | Two offline builds produced identical 139-file play ZIPs. The source snapshot contains 310 files. |
| Five guests | Pass | All five reached results and returned. Manual stop and game shutdown completed normally. |
| Fourteen guests | Pass for capacity | 14 confirmed connections, 28 task completions, 22 meeting messages and 17 votes. |
| Quiet vote | Pass in two meetings | All 17 guest votes followed the chat cutoff. No guest chat was sent during voting only. |
| Full-room finish | Failed | All 14 connections dropped before the controller confirmed results. Full-room rematch remains unverified. |
| Profile comparison | Review | Five runtime files and two Unity session counters changed. The checked original game inputs matched. |
| Independent Windows setup | Pending | The second PC encountered a truncated backup error. A VM reproduction of the export succeeded. |

One graphical host participated in the VM checks. No additional human participants were tested. Earlier alpha results in the source are historical.

## Setup follow-up

The packaged launcher passed 15 setup checks. The separate development update passed 18, including handling a failed, timed-out or empty settings export. Both versions copied and verified 1,642 entries and 18 preference values on Windows in ordinary folders and folders containing Chinese characters. A deliberately deep scratch path hit a Windows length limit. The independent PC error remains undiagnosed.

The VM checks used temporary backups. They did not restore settings or start another match. The developer update is outside the play archive identified below.

## Known issues

- Full rooms can lose all guests together. The controller reported `lost-local-authority` after `transport-RemoteDisconnected`. The root cause is unknown. If this happens, quit and let cleanup finish. Disregard the solo outcome.
- Chat may repeat or invent details. Low memory can leave guests silent. Local navigation can take over when the model names an unavailable destination.
- The beta.1 launcher can truncate setup errors. An improved message has passed separate developer checks and is outside this snapshot. [Troubleshooting](SUPPORT.md)
- No public matchmaking, cross-version compatibility or complete live validation of the role catalog is claimed.

## About the downloads

This free community beta is for private Local play. The release uses the original tested preview files. The build-time private review labels remain in the files so their hashes stay verifiable. No endorsement or separate approval for headless players from Innersloth is claimed. Please review the [mod policy](https://www.innersloth.com/among-us-mod-policy/) and [game terms](https://www.innersloth.com/terms-of-use-for-the-games/).

The [checksums](SHA256SUMS.txt) identify the reviewed source and play archives only. GitHub-generated repository archives have different contents. The [build instructions](source/README.md) specify inputs and verification. Any changed launcher needs a new build, matching source and new checksums.

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
