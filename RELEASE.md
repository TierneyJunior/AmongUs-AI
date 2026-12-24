# EHR AI 0.4.0-beta.3 · Crew profiles and match replays

Use Among Us v19.1s build 7784 with EHR 8.1.2. Host Classic on The Skeld in Local mode. Click the helmet in Edit to add guests.

- Choose local models by seat. Ollama was exercised on the VM. LM Studio has only been simulated.
- Opt in to seat history and an offline replay of goals, statements and confirmed actions. No replay is created for an unfinished round.
- Larger lobbies spread observation work across frames. The historical role list covers 8.0.3. New and changed abilities remain experimental.

## Verification

All 18 setup tests and 9 offline checks passed. The 142-file play package matched the 315-file source snapshot.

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
