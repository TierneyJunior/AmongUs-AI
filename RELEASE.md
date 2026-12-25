# EHR AI 1.0.0 · Crew Wanted!

**Fill the ship. Trust no one.** Play Among Us even when your friends are offline. Invite three bots for a quick round or fill the ship with **14 AI guests**. They do tasks, trade alibis and vote. One of them could be setting you up.

Free Windows mod · 2 GB · AI included. Start your crew inside Among Us.

**[↓ Download for Windows](https://github.com/TierneyJunior/AmongUs-AI/releases/download/v1.0.0/EHR-AI-1.0.0-Windows-x64.zip)** · [Install with pictures](README.md#install) · [Host a first game](README.md#play)

**Before you play** · Windows x64, Among Us PC 7784 and Endless Host Roles 8.1.2. Private Local Classic on The Skeld. Playing with friends on the same network is experimental.

### Would you trust Blue?

We asked Blue why we should trust them. [“i've never failed a mission.”](docs/blue-trust.jpg)

Then the game dealt the roles. [Blue kept their word.](docs/blue-wins.jpg)

### Meet the crew

Mix a curious Scout with a cautious Analyst. Ask who walked through Storage and follow up if the stories disagree. A guest can remember finishing a card swipe before the last meeting, even after stopping to fix the lights. Ask who was there. They can bluff, get confused or catch you in a lie.

**[Try a ten-second vote](https://tierneyjunior.github.io/AmongUs-AI/#alibi)** from a four-player test game. Blue and Orange both claim they fixed the lights. Their stories put them in different rooms. Would you risk a vote? Open the second story to try a 15-player game.

The built-in AI runs on your PC. Once installed, everything starts from the game. Host **Local → Classic** in Standard mode and look for the red helmet under **Edit**.

**[Can you beat three bots?](README.md#solo)** In one round we cut the lights, jammed Communications, drained oxygen and set off Reactor. They fixed all four and won on tasks. In the rematch, Orange killed two of us and won as Impostor. [See both scorecards](README.md#solo).

<a id="brown"></a>

### Could you frame an innocent Crewmate?

In our 15-player game, we were the only Impostor. We cut the lights and called a meeting. We asked Brown why they were by the Cafeteria vent when the lights came back. Brown said “I was at Weapons.”

[Read the chat](docs/weapons.jpg) · [Try this lobby](https://tierneyjunior.github.io/AmongUs-AI/?crew=1-14#preview)

<details>
<summary><strong>Did the crew buy it?</strong></summary>

All 14 guests voted. The room skipped. Brown lived.

We hit O2, Reactor and Communications. The crew fixed all three and [won on tasks with everyone alive](docs/crew-wins.jpg). That’s 14 Crewmates with seven tasks each. Our host barely moved from the table, so try giving them a tougher game.

</details>

### Coming back from the beta?

**Start from inside Among Us.** The yellow EHR AI ticket opens the guide. The red helmet in your lobby brings the guests aboard. You can leave the old desktop launcher closed.

**Watch where they go after the vote.** A guest who says they’ll check MedBay can head there when the meeting ends. Follow them and see if the story holds up.

**Play again with the same crew.** Back in the lobby, open **Last round** to see how many guests spoke up and how the game went.

<details>
<summary>More changes in 1.0</summary>

- The buttons on the left look like a strip of tickets and keep their familiar labels and icons. The yellow **EHR AI** ticket opens **Crew Wanted!** with a guide, a GitHub link and a helmet hiding in a vent. The paper starts closed so you can see your title background. Play tucks it away. The top bar credits TierneyJunior alongside the EHR developer.
- The Windows ZIP includes the controller and its own local Qwen model. The first-run guide, guest count, profiles, chat, movement and voting settings are in the game.
- The helmet shows startup progress and explains version, file and resource failures. Start a fresh crew in the same lobby after a clean stop.
- One copy of Qwen3-4B-Instruct-2507 runs on the CPU. Each guest has separate notes, memories and goals. Chat goes to the whole room. Guests can recognize their own name or suit color, answer follow-up questions and bluff about what happened. They can remember two players in the same place and distinguish walking alongside someone from briefly crossing paths. A guest can finish a stroll and pause to type. Outdated messages are dropped after a color change. With Memory on, returning guests can recall a room they visited last round and their own totals for tasks, messages and votes.
- Guests can plan the next leg while walking. They can round a corner, take a diagonal through open space, leave room at a busy destination and carry a private idea from a meeting into their next trip. Even a quiet guest can use their own vote when choosing where to go next. Following another player requires fresh sight.
- The model can weigh evidence when it votes. A busy host can still run out of time. Local decisions keep play moving when the model is late. If you are the only human, you can switch on **Quiet vote**. If a guest still needs to vote at the deadline, the game opens a separate silent ballot for up to 75 seconds.
- **Last round** shows confirmed guest actions and how many guests spoke. **Model choices** breaks down votes and completed trips without exposing individual decisions. Cross-game memory and replay recording are opt-in.
- The default path runs locally. Silent bots and existing local Ollama installations remain available. The experimental paid-provider and live observer windows from the desktop edition are outside this build.

</details>

### Your first night aboard

Playing solo? Try one Impostor and three bots. Bringing friends? We tested one host PC with bots. Playing with friends is still experimental.

1. [Download the Windows ZIP](https://github.com/TierneyJunior/AmongUs-AI/releases/download/v1.0.0/EHR-AI-1.0.0-Windows-x64.zip). The AI is included. Allow about 2 GB for the download.
2. [Install with pictures](README.md#install). Coming from the Cockpit beta? [Move the previous version aside first](SUPPORT.md#remove).
3. [Host your first match](README.md#play). Try three guests, then add more in the lobby when you’re ready.

### What has been checked

<details>
<summary>Match results, response times and movement checks</summary>

One host played 3 private Local Classic games on The Skeld with the built-in model in a Windows 11 virtual machine. Each game reached the result screen. After **Play Again**, all the guests returned to the lobby. **End crew** disconnected them and stopped the model cleanly at the end of each session.

In game 1 with 3 guests we counted 0 meetings, 0 guest messages in meetings, 0 guest votes, 14 completed trips and 0 waits of at least three seconds on a route.

The table compares the last game in each session. Response times cover the whole session.

| In the tested build | 3 guests | 14 guests |
| --- | ---: | ---: |
| Guests back in the lobby | 3 / 3 | 14 / 14 |
| Meetings with guest activity | 1 | 1 |
| Guests who spoke in meetings | 3 | 8 |
| Meeting messages | 13 | 8 |
| Votes cast | 3 | 14 |
| Votes chosen by Qwen | 3 | 14 |
| Other votes, including the deadline fallback | 0 | 0 |
| Confirmed task actions | 4 | 98 |
| Reports | 1 | 0 |
| Repairs | 3 | 9 |
| Confirmed arrivals | 33 | 348 |
| Trips chosen by Qwen | 7 | 48 |
| Those trips that reached their destination | 5 | 40 |
| Of those arrivals, trips planned during a meeting | 0 | 0 |
| Median time for a meeting reply | 6.1 s | 7.1 s |
| Median time for a route suggestion | 3.4 s | 4.2 s |
| Median time for a vote | 4.1 s | 4.7 s |
| Time still during sampled walks | 2.1% | 0.7% |
| Longest pause followed by more steps | 2.08 s | 0.86 s |
| Waits of at least 3 seconds on a route | 0 | 0 |
| Longest such wait | — | — |

Some tasks have several steps. We count confirmed task actions separately from the progress bar. Several guests can also get credit for fixing the same sabotage. The in-game Model choices screen combines direct route suggestions and plans carried out after a meeting. We count a new trip when a guest accepts a destination. An alarm, a meeting or a change in what the guest can see can interrupt it. Local decisions cover most journeys and time-sensitive actions. Model timings measure accepted replies on this PC. They exclude waiting for other guests to finish thinking.

We sampled the guests’ positions during play. The still-time percentage and the first pause figure count stops followed by more steps on the same route. The last two rows also catch guests who waited for their first step or never resumed walking. The two measures can overlap. We exclude meetings, time spent doing tasks and gaps between samples longer than 350 milliseconds. Your PC may give different results.

The host used the regular game window through Computer Use on a Windows 11 virtual machine with six virtual processors and 16 GiB of memory. No other humans joined. We used Preset 1 with one Impostor, Lively meetings and Quiet vote. The host could tap movement keys but couldn’t hold them, so we stayed near the Cafeteria table. In the full game we sabotaged four systems and tried to frame Brown. The crew finished all 98 tasks. This checks whether a match can finish. It tells us little about how tough an opponent the crew would be against someone moving freely.

We recorded gaps of about 12 to 17 seconds in game updates when returning to the lobby. Those transitions are outside the walking measurements. The stories about Blue’s promise and Brown’s alibi came from this download. The browser votes, the other Orange stories, the Lime finish and Cyan’s lobby photo came from earlier 1.0 tests.

#### What the tests tell us

We built the source twice and compared the Windows ZIPs byte for byte. We checked the extracted files again after running the bundled model from a folder with Chinese characters and spaces. After the games we took the mod out of the test copy and checked the game files and both pre-existing plugins against the baseline.

In a separate rehearsal with two simulated meetings, the guests cast ten votes. The included model chose 10 of them. Guests can misread an alibi, invent a detail or agree with a bad call. The table measures participation. It doesn’t measure how often guests were right.

</details>

### Limits

Guests can repeat a phrase, speak about themselves by color or mix up who saw what. They may take a while to answer, particularly in a full lobby. The role profiles start with EHR 8.0.3 and include additions for Tundra and Influencer in 8.1.2. Individual EHR mechanics, additional humans on a LAN, other PC configurations and long sessions require separate verification. Players must know that bots are present. This community project has no official platform endorsement.

[Build from source](source/README.md) · [Checksums](SHA256SUMS.txt) · [Help and privacy](SUPPORT.md) · [License](LICENSE) · [Credits](NOTICE)

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
