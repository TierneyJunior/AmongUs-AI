# EHR AI 0.4.0-alpha.1 private acceptance

20 December 2026 UTC · Windows x64 · PC 7489 · EHR 8.0.3 · protocol 5

Computer Use operated the only graphical host for two consecutive private Local Classic rounds on The Skeld. No additional humans played. Each headless guest connected independently. No Game End was off. Both rounds used two Bounty Hunters and two Speed Boosters with standard end conditions.

The controller confirmed a ten-seat room with one occupant. The operator set the capacity to fifteen, then added guests in batches of one, one, three and nine. At full capacity the controls for adding guests and resizing were disabled. After the first result every guest returned. Five were removed individually. No automatic replacement joined.

| Verified outcomes | Round 1 | Round 2 |
| --- | ---: | ---: |
| Guests ready | 14 | 9 |
| Confirmed moves | 5387 | 1592 |
| Moves per guest | 134–501 | 124–195 |
| Moves after meetings | 4819 | 1099 |
| New routes after a block | 73 | 9 |
| Guest tasks completed | 46 | 16 |
| Of those, ghost tasks | 21 | 12 |
| Kills | 11 | 5 |
| Sabotages | 11 | 5 |
| Distinct alarms confirmed clear after repair | 9 | 4 |
| Both oxygen panels confirmed without a final alarm flag | 1 | 0 |
| Oxygen alarms with a single panel confirmed | 0 | 0 |
| Body reports | 6 | 2 |
| Meeting messages | 23 | 9 |
| Guest ballots | 60 | 13 |
| Normal ending | Impostors by kills | Impostors by sabotage |
| Guests confirmed back in the lobby | 14 | 9 |

Cyan reported White in Electrical and asked Orange for a route. Orange claimed Storage. Cyan cited an Electrical sighting and asked when Orange had reached Storage. Orange maintained the alibi but was unsure of the time. Red asked Gray where they were. Gray named the hall and a sighting of Lime. In round two Purple found Brown in the hall and questioned Yellow, who said they were near Storage. Red saw Orange in Cafeteria during the lights outage and asked where Orange had been. Orange answered that they were near Lower Engine at the end. Red had no direct sighting of the kill and skipped.

The local qwen3:0.6b model supplied 21 wording choices and local rules supplied 11. No guest sent a public message, reported a body or voted after becoming a ghost in that round. Guest actions match the host log by player and round for tasks, kills, sabotage starts, reports, messages and ballots. Unconfirmed movement is excluded. Each shared alarm counts once.

## Checks during play

- All 14 guests moved while the emergency console was open. The log shows 106 moves in 8.805 seconds. During Haunt, all 14 moved again, with 222 moves in 16.851 seconds.
- Two guests tried to report the same body on the same tick. The game credited one reporter. The second guest recognized the other reporter and cancelled without retrying. All 13 living guests voted.
- The first reactor alarm was interrupted by a report. On the second, two guests cancelled when they found an occupied scanner. Two players held opposite scanners. Their inputs were 26.32 seconds apart. The alarm cleared for both. Another pair cleared a later reactor alarm in 17.962 seconds.
- The controller sent no new gameplay actions during an 8.898-second pause. All nine guests remained connected and each moved 22–32 times within 30 seconds of resuming.
- Four lights outages took eight switch inputs, exactly the eight required by the host. One oxygen event reached both panels without a final signal to the guests. The host display cleared, but the count of confirmed repairs excludes it. Round two ended when oxygen ran out.

## Reliability and limits

The host confirmed all 14 guest exits and the original ten-seat limit. The game and controller exited with code 0, with no forced termination or dropped events. The temporary helper was archived. The session ran for 1,497.49 seconds. Peak game commit was 1,728,954,368 bytes. Across 48 process samples the game, controller and guest runtime used about 14% of the six virtual CPUs on average. That measurement excludes Ollama.

Guests wait when the host view is missing. After the fifth meeting all fourteen withheld inputs and recovered within 3.067 seconds. During the first round’s final transition, the host briefly marked the winning attacker as a ghost. The final kill request had already been sent 94 ms earlier. Only its confirmation arrived with that status. No guest issued a forbidden action after entering ghost state.

All eight meetings ended in a skip. Task counts above ghosts can lag behind the meeting and final results. Crews can miss alarm deadlines and English alibis can repeat. The game may show 15 seats even when the host confirms 10. Use the panel count.

The EHR log recorded 16 Bounty Hunter target or non-target outcomes. The inventory contains 431 main strategies, 10 ghost roles, 104 add-ons and eight statuses. Most individual effects and combinations still need live checks. Other lineups and private play with additional humans remain to be tested on this build. This is a private alpha.

## Reproducibility

Seven offline checks passed for this source revision, including 242 runtime assertions and strategy checks covering 441 profiles, 112 modifiers and 103 predicates. All 124 extracted files matched the archive. Earlier trials are excluded. Raw profiles and game logs stay on the test machine.

| Item | Revision or SHA-256 |
| --- | --- |
| Source | `cd86126f723332da5e1d6c70193372e42b3ec905` |
| Candidate manifest | `06a78523f525ae649697356c38a145f070762119a6a4b8711cad7d6aaa966dac` |
| Host helper | `9C0163D59A76D4606DD908CDC35D6BF03317FABC79BFBAD95256B539B0FE0F65` |
| Headless runtime | `7A4D65EC05604400EC68BEC3791D366777E3E21CF485D05D6BAC53EB51D26B8A` |
| Owner ZIP | `a041bc94c55b184c79239f7e1c6869f34eda17f34fc43891860cc32612b432e6` |
