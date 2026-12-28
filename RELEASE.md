# EHR AI 1.1 · Race you to the airlock

**Your usual crew, six different ships.** Set up a private game, choose how many AI guests you want and pick a mode in the lobby. Try a race through MIRA HQ, steal the flag on The Skeld or find out who can survive a game of Hot Potato.

**[Download for Windows](https://github.com/TierneyJunior/AmongUs-AI/releases/download/v1.1.0/EHR-AI-1.1.0-Windows-x64.zip)** · [Picture guide](README.md#install) · [Plan your game](https://tierneyjunior.github.io/AmongUs-AI/#preview)

You need **Among Us PC 7784** and **Endless Host Roles 8.1.2** on Windows x64. Use a separate copy of the game and host **Play → Local → Classic**. Tell anyone joining that AI guests will be there. The download is about 2 GB and includes the local AI.

### First round

1. Open **Edit → Game Settings** and pick a map. Close and reopen **Edit** to refresh the list, then choose **Game Modes**.
2. Click the **red helmet** by **GAME SETTINGS**. You can also open **Settings → General** in the lobby and look for **EHR AI**.
3. Choose **Start built-in AI** or **Silent bots**. Pick three guests for a short first match and press **Add & run**. Wait for everyone to finish joining, then press **Start**.

### Two races to try

- **The Fungle** · Go through the marker past Cafeteria, then reach Rec Room and Greenhouse. Our first guests took a fatal shortcut. After the routing fix, seven reached Greenhouse. The group completed 14 ladder climbs and EHRAI05 won the lap.
- **MIRA HQ** · Look out for the vent prompts. Seven guests made both permitted trips. EHRAI04 got through decontamination and won.

[How to play with friends](README.md#play) · [Find the controls](SUPPORT.md) · [Choose a map and mode](https://tierneyjunior.github.io/AmongUs-AI/#preview)

<a id="coverage"></a>

### What we tried

The guest controls now work across the six built-in map selections. We added play logic for all 18 modes shown in EHR’s Classic lobby. **Try Standard on The Skeld first.** The other combinations are experimental.

The table shows the **largest number of AI guests** that received the end result together in one test where everyone moved. **The Mind Game** keeps players in place, so we count a round when the group made at least one confirmed selection and every guest received the result. A dash means we didn’t record a live attempt. **Retry** means we tried it and still need a full result. **⁺** flags a pairing whose most recent test fell short after an earlier finish.

| Mode | The Skeld | MIRA HQ | Polus | Dleks | Airship | The Fungle |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Standard | 6 | 7 | 14 | 3 | 14 | 7 |
| Solo PVP | 5 | 3 | 3 | 3 | 3 | 3 |
| Free For All | 7 | 3 | 3 | 3 | 3 | 3 |
| Stop and Go | 3 | 3 | 3 | 3 | 3 | 3 |
| Hot Potato | 5 | 3 | 3 | 3 | 3 | 3 |
| Hide and Seek | 3 | 3 | 5 | 3 | 3 | 3 |
| Speedrun | 3 | 3 | 5 | 3 | 3 | 3 |
| Capture the Flag | 5 | 6 | 3 | 3 | 3 | 3 |
| Natural Disasters | 3 | 5 | 3 | 3 | 3 | 3 |
| Room Rush | 3 | 3 | 3 | 3 | 3 | 3 |
| King of the Zones | 3 | 3 | 3 | 5 | 3 | 3 |
| Quiz | 3 | 5 | 3 | 3 | 3 | 3 |
| The Mind Game | 3 | 6 | 3 | 3 | 3 | 3 |
| Bed Wars | 3 | 3 | 3 | 3 | 3 | 3 |
| Deathrace | 5 | 7 | 7 | 3 | 3 | 7 |
| Mingle | 3 | 3 | 7 | 3 | 3 | 3 |
| Snowdown | 7 | 3 | 3 | 3 | 3 | 3 |
| Doom Tag | 5 | 3 | 3 | 3 | 3 | 3 |

Across the 1.1 development builds, **131 of 155 attempts** met both checks, covering **108 of 108** built-in pairings. The count includes interrupted runs and timeouts. It covers a Windows 11 VM with one host and up to 14 guest seats. Some rounds used shorter settings. A result can include early eliminations, ties and missed objectives. It doesn’t prove a guest can finish every task or play every role well.

### Custom maps

Keep your map mod installed separately. EHR AI recognizes **Submerged** and **LevelImposter** when EHR detects the active provider. Other maps can expose ordinary rooms, walkable surfaces and consoles. The mod learns the layout at the start of a round. Levels with custom interactions, unusual travel, required client plugins or separate networking rules may need additional support.

The numbers use the same checks as the built-in table. **Hidden** means EHR leaves that choice off the menu. A dash means we haven’t tried it on that layout.

| Mode | Submerged | LevelImposter · Lantern Test | LevelImposter · Relay Six | LevelImposter · Drift Court |
| --- | ---: | ---: | ---: | ---: |
| Standard | 14 | 5 | 5 | 5 |
| Solo PVP | 7 | 5 | 5 | 5 |
| Free For All | 7 | 5 | 5 | 5 |
| Stop and Go | 7 | 5 | 7 | 5 |
| Hot Potato | 7 | 5 | 5 | 5 |
| Hide and Seek | 7 | 5 | 5 | 5 |
| Speedrun | 7 | 5 | 5 | 5 |
| Capture the Flag | 7 | Hidden | Hidden | Hidden |
| Natural Disasters | Hidden | 5 | 5 | 5 |
| Room Rush | 7 | 5 | 7 | 5 |
| King of the Zones | 7 | 5 | 5 | 5 |
| Quiz | 7 | Hidden | Hidden | Hidden |
| The Mind Game | 7 | 5 | 5 | 14 |
| Bed Wars | 7 | Hidden | Hidden | Hidden |
| Deathrace | 7 | Hidden | Hidden | Hidden |
| Mingle | 7 | 5 | 5 | 5 |
| Snowdown | 7 | 5 | 5 | 5 |
| Doom Tag | 7 | 5 | 5 | 5 |
| **Attempts meeting both checks** | 29 of 39 | 16 of 18 | 23 of 25 | 17 of 17 |

We used separate development builds in a private test copy. Our LevelImposter tests use small private layouts. Lantern Test has three rooms and Relay Six has six. Drift Court has walls, two tasks and no rooms. On that open floor, we tested temporary labeled squares that disappear after play. Other maps can behave differently. EHR controls which modes you can select. [Check the versions, exceptions and first steps](SUPPORT.md#custom-maps).

### What we checked in the Windows download

We installed the same ZIP in a separate Windows 11 game copy for each setup. The coverage tables above include earlier development builds. We repeated these matches with the release files.

| Game | What happened |
| --- | --- |
| Polus · Standard · 14 guests | Two pairs of guests cleared the seismic alarm in 10 and 17 seconds. Three guests spoke at the meeting. Eight players voted out the host impostor and seven skipped. All 14 guests voted. The model chose 11 ballots and the controller chose the last three at the deadline. |
| Submerged · Standard · 7 guests | Five guests started upstairs and two downstairs. They took eight elevator rides and cleared the ballast alarm. All seven grabbed oxygen masks within 16 seconds. The host stayed behind without one and died when time ran out. |
| LevelImposter · Relay Six · 7 guests | All seven reached Workshop within eight seconds in the first Room Rush race. All seven came back for Stop and Go and finished 19 tasks between them. Blue won when the short timer ran out. |

When we switched from Submerged to a copy with LevelImposter, the lobby opened on the previous map. The log showed 1,931 `UpdateMapImage` errors while that map was selected. [Choosing the installed map](SUPPORT.md#custom-maps) stopped them before the first guest joined. Neither custom round logged another one.

We also saw isolated errors in `GameOptionsMapPicker.SelectMap`, `GameOptionsMenu.ValueChanged` and `GameStartManager.Start` during setup or when calling a meeting. We haven’t isolated their cause. All four matches finished and every guest received the result.

### Can a full crew win on tasks?

In one Airship test we made the host the only impostor and let the crew work. All 14 guests finished seven tasks each. Two found the download panel in the Brig, got back out of the alcove and finished their uploads. The crew won without a meeting.

| All 98 tasks finished | Who picked the route? |
| --- | --- |
| [![Round totals for fourteen guests and 98 task actions](docs/airship-round.jpg)](docs/airship-round.jpg) | [![The built-in model chose 36 of 372 destinations reached](docs/airship-model.jpg)](docs/airship-model.jpg) |

With 14 guests sharing the VM, the model picked **36 of 372 destinations** they reached in that round. The controller handled the rest and steered each step. After a round, open **Model choices** in the crew menu to see the split on your PC.

### Things to watch for

- A guest might miss a deadline, stay at a doorway or get stuck on an unfamiliar task. Some special modes use visible prompts and quick decisions. The model handles conversation and selected longer decisions. Guests can bluff, misremember and vote poorly.
- **Stop and Go** and **Room Rush** get tough on long routes. Give players a longer timer if the round ends before anyone scores. In a short MIRA HQ run all three bots reached MedBay, then ran out of time on the way to Office.
- **Mingle** can show “Everyone died” and still list the last players as alive. EHR ends the match that way when everyone misses the final room. Use the result banner to see who won.
- **Chat** depends on the mode. Without meetings, there’s no meeting chat. The built-in AI can repeat an alibi, mix up names or take longer to answer in a busy room.
- This is for private Local games. Extra human players on the same network and other PC configurations still need testing.
- [Upgrading from 1.0 or missing the helmet?](SUPPORT.md) Keep your original installation separate.

[Build from source](source/README.md) · [Checksums](SHA256SUMS.txt) · [Help and privacy](SUPPORT.md) · [License](LICENSE) · [Credits](NOTICE)

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
