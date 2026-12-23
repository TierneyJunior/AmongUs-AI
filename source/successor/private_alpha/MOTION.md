# EHR AI 0.4.0-alpha.2 private match results

21 December 2026 UTC · PC 7489 · EHR 8.0.3 · Windows x64 · protocol 5

This build ran four complete private Local Classic games on The Skeld in one VM. Computer Use operated the single graphical host. The operator added all headless guests manually. No additional humans took part. Standard win conditions were enabled. The private alpha is ready for owner play under these conditions. Other maps, human groups, custom settings and most individual role effects still need live checks.

For the installation steps, see [the owner guide](README.md). The [earlier acceptance record](ACCEPTANCE.md) covers alpha.1.

## Who decides where to go

The guest's local policy identifies an objective, a preferred option and other appropriate destinations. For routine travel the shared Ollama worker can ask `qwen3:0.6b` to select from two to six distinct options. The model sees a short objective, public map names, approximate distances and recent rooms from that guest's own observations. Task identifiers, other players' private state, raw coordinates and chat are excluded. The local preference is retained for comparison. Its position in the list rotates.

The controller plans ahead while the current walk or interaction continues. A reply must still belong to that guest, round, life and situation. A matching current option takes priority over an optional first-trip preference from the intro. With no usable reply the guest follows its local preference immediately. A late reply cannot redirect an active trip. The local controller handles pathfinding, collision checks, alarm response, reports, following visible players, role actions and voting. The model may also choose a supported meeting reply. The two counters on the panel are separate.

| Observed decision or outcome | 5 guests | 14 guests | Total |
| --- | ---: | ---: | ---: |
| Routine decisions with several destinations | 56 | 445 | 501 |
| Qwen selected a destination | 47 | 343 | 390 |
| Local fallback with multiple options | 9 | 102 | 111 |
| Sole available option | 18 | 33 | 51 |
| Tactical movement | 6 | 165 | 171 |
| Qwen choice followed by verified walking | 43 | 300 | 343 |
| Of those walks, destination differed from local preference | 33 | 227 | 260 |
| All confirmed arrivals after a Qwen walk | 38 | 229 | 267 |
| Confirmed arrivals after a changed Qwen walk | 29 | 173 | 202 |

The 343 walks comprised 78 trips toward tasks and 265 patrols. Nine walks used a matching intro preference. With those excluded, 334 walks used live choices, 253 changed the destination and 196 reached a changed destination. **All 14 guests in the full room reached a destination chosen differently by a live answer.** Accepted destination replies took a median 489 ms in that round, with a 95th percentile of 651 ms. The panel counted 390 selected destinations and 20 meeting replies across the session.

For an independent check, group `controller/events.jsonl` by session, guest slot, round and action. Start with a queued `destination` whose `source` is `model`. Check the matching planned task or patrol and a confirmed `move`. Count the trip once. The `changed` field compares against the local preference on that decision. A separate `arrival` confirmation must match the same action and kind. Reaching a station alone does not complete a task. A meeting, death or urgent event may interrupt a walk.

The test observer independently measured at least three displacements above 0.003 and at most 0.25 map units, totaling more than 0.20 units, on each counted walk. This observer is separate from the player kit. Keep raw logs, profiles and observations private.

## Match outcomes

| Session | Guests | Result code | Guest tasks | Kills | Reports | Votes | Returned |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Qwen, round 1 | 5 | 1 | 20 | 0 | 0 | 5 | 5 |
| Qwen, round 2 | 14 | 0 | 52 | 9 | 7 | 69 | 14 |
| Off, round 1 | 5 | 3 | 15 | 4 | 3 | 11 | 5 |
| Off, round 2 | 5 | 3 | 13 | 4 | 2 | 9 | 5 |

The operator set the room to 15 seats while alone. After the task win all five guests returned through Play Again. Nine more joined by request. The second game ended with an ejection. All 14 returned, with 52.406 seconds between the first return request and last confirmed lobby binding. The operator removed the guests and restored ten seats. Both comparison games ran with five guests and the model off. The controller sent no model requests in that session.

In the full room, guests completed three Reactor repairs in pairs. A guest released an interrupted scanner and later finished all its tasks as a ghost. Vent cleaning recovery passed a simulated interruption. The final live matches did not exercise that interruption. A crowd near Reactor can still mislead a guest about which panel needs a second hand.

## Walking comparison

The earlier build used the alpha.1 movement logic with observation added. The five-guest comparison kept the model off in both versions. All games used 1.0× player speed. Roles, routes, length and interruptions varied. The columns show aggregate observations from separate games.

| Normal-speed straight walking | Earlier, 5 | Update, 5 | Qwen, 5 | Qwen, 14 |
| --- | ---: | ---: | ---: | ---: |
| Games | 2 | 2 | 1 | 1 |
| Qualifying stretches | 54 | 555 | 279 | 1,433 |
| Map units | 228.35 | 2,117.19 | 1,109.37 | 5,653.62 |
| Stops lasting at least 100 ms | 147 | 11 | 0 | 31 |
| Stops per 100 units | 64.373 | 0.520 | 0 | 0.548 |
| Stretches with two or more stops | 38 | 0 | 0 | 1 |
| 95th percentile gap between movements | 437 ms | 47 ms | 47 ms | 47 ms |

The controller now extends a short, clear path before the guest runs out of movement. A pause prevents new actions. A few tenths of a second of movement already submitted can still play out.

The observer measured host physics at 30 Hz. A stretch covers at least two units on the same axis, on one trip. A stop requires at least three consecutive ticks below 0.003 units each. The movement gap uses host time between samples at or above 20% of expected speed. Initial waits, final idle time, meetings and missing observations are excluded. All five guests moved on the earlier build, but only four had eligible stretches. These measurements cannot establish display frame rate. In the full room 19 of 31 stops occurred while following a player, ten on task trips and two on patrols. The longest qualifying stop was 500 ms.

## Verification and limits

Eight offline groups passed, including 272 simulated runtime assertions, 11 destination checks and strategy checks covering 441 profiles, 112 modifiers and 103 predicates. Compilation produced four existing Hazel warnings and zero errors. Both game and controller sessions exited with code 0. Neither required a forced stop. No events were dropped. Both temporary helpers were archived.

The two sessions logged two EHR registration messages, one EHR HUD null reference in the model-off session and four private helper warnings about unavailable options. There were no helper errors or invalid message entries. Shared Unity preferences and saves can change on the same Windows account. The installed game remained separate.

The owner folder contains the verified 125-file extraction, a ZIP, checksum, interactive guide and aggregate `MOTION_RESULTS.json`. The guide replays a middle four-unit crossing from each comparison using host samples. The earlier example took 3.07 seconds and both updated examples took 1.77 seconds. Run `py -3.13 -I -S -B .\Play\start_private.py --check` from the owner folder for a local preflight without starting the game.

| Item | Revision or SHA-256 |
| --- | --- |
| Tested source | `ee31a888f763ec47b583009eaa5f64991f2490c6` |
| Earlier comparison source | `4b3140710cf8c859ade651e67b4d705c73d8158a` |
| Candidate manifest | `7003154a6144c7cfbb97c13e6a7099261aecde189de56ff1a085648df0bc0479` |
| Host helper | `7DA8884D540D5A4B2E8D3859254A8F253811FB5EE0F0E1E8103F82FF21721710` |
| Headless runtime | `8AB37F4D0B56C8262766FD22F235F45E0863FCD07F79750EB369F91132997363` |
| Owner ZIP | `8e22980a31d8bb4a8d6134b57a9de4c43f57e34e315b8830825a12e743fb60b4` |
| Aggregate measurements | `c01a8d75391f986ff7667442e44ffb70b610122dde720128c47e34e614232d47` |
