# First pair of complete private Local rounds

PC 7489 · EHR 8.0.3 · Classic · The Skeld · 20 December 2026 UTC

## Scope

One graphical test host and real headless Local guests. The host chose a ten-seat lobby and enabled two Bounty Hunters and two Speed Boosters. Normal win conditions were active. This was the second controller session on the same isolated game launch, so the two rounds were numbered 2 and 3. No additional human participated. These results apply to candidate 11 only.

| Observed effect | Round 2 | Round 3 |
| --- | ---: | ---: |
| Ready requests followed by play | 7 | 6 |
| Confirmed steps per guest, in anonymous slot order | 94, 88, 78, 92, 100, 89, 93 | 13, 13, 13, 14, 8, 14 |
| Total confirmed steps | 634 | 75 |
| Steps after the meeting | 537 | 15 |
| Guest task completions | 2, one as a ghost | 0 |
| Guest kills | 4 | 2 |
| Sabotages | 1 | 0 |
| Reports | 1 | 1 |
| Confirmed guest chat messages | 3 | 4 |
| Confirmed guest votes | 5 | 4 |
| Normal end reason | 3 | 3 |
| End receipts and fresh lobby bindings | 7 of 7 | 6 of 6 |

The reporter questioned a route and a guest answered with its own alibi. The host's EHR log recorded six successful Bounty Hunter target effects across the pair. A separate earlier trial with the same host helper recorded penalties as well. Other roles earn no live credit from those effects.

The operator selected a single guest for removal between rounds. The host confirmed the departure in 62 ms. The six remaining guests returned a second time. The operator then stopped all guests. The controller confirmed source drain, process exit, stream completion and model shutdown with zero dropped log records. No process was forced to stop. The game exited with code 0. Peak game commit across the launch was 1,617,584,128 bytes.

Movement interrupted by a transition or lacking a settled endpoint was excluded. Four second-round movement timeouts at 0.002 units and one at zero indicated missing stability evidence. Subsequent code distinguishes loss of stability from drift. Individual role settings, combinations and other lobby sizes need their own trials.

## Reproducibility

| Item | Reference or SHA-256 |
| --- | --- |
| Revision | `e8f688cf08b2b341ae1d2860bb6cf5457eaa1724` |
| Candidate manifest | `9a97a2b6d551f6cc38f88caa195d8ebd5757abf6ede0bac9b70593021d891775` |
| Host helper | `7a3cc4e4e108ca481978bcb39b71c700e9774c4e4e747430329eed7253504ff6` |
| Runtime | `a454925e74f562701b17c722feac315587e6a44eb60a2f3ff1dc00b9201100b8` |
| Local operator events | `158768958b8cca02e0e8089ef65225d311d787ba571ee1e0998e633c96731f6d` |
| Local game log | `c456a00e9c7f28bbb4a6a60cc4c539db1c6bd01e8106eed9c534d5b3ae030f5f` |

The game log is private. The saved rollback copy includes all 1,004 manifest inputs and all 63 outputs. Live results are independent of offline tests. This record does not authorize publication.
