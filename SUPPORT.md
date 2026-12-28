# Help with EHR AI 1.1.0

[First game guide](README.md#play) · [Build and test status](RELEASE.md)

<a id="versions"></a>

### Which version do I have?

Look for **EHR 8.1.2** on the bar across the main menu and **7784** in the small game version near the bottom. [This screenshot shows both numbers](docs/crew-ticket.jpg). They identify different things. EHR AI 1.1 requires this particular game build and EHR version together.

- **No EHR bar?** Make sure you opened the game copy you prepared. For a first Steam install, the [EHR 8.1.2 release](https://github.com/Gurge44/EndlessHostRoles/releases/tag/v8.1.2) lists a ZIP with **Steam** in its name under **Assets**. The file called **EHR.dll** on its own lacks the loader.
- **A different number?** Stop before adding the guests. Use an already compatible licensed copy or wait for a release that supports your build. Changing a filename won’t change the version.
- **Only code or a folder called source?** Use [EHR-AI-1.1.0-Windows-x64.zip](https://github.com/TierneyJunior/AmongUs-AI/releases/download/v1.1.0/EHR-AI-1.1.0-Windows-x64.zip). Its two top-level folders are **BepInEx** and **EHR-AI**.

If you see **Tags**, open [Latest release](https://github.com/TierneyJunior/AmongUs-AI/releases/latest) and expand **Assets**. Look for the filename ending in **Windows-x64.zip**. When using a newer release, check the game and EHR versions listed there before installing.

### I still see the old setup instructions

The previous Cockpit preview relied on programs installed separately. If the helmet sends you to a Windows setup script, the game is running an older plugin. Close it. Follow the removal steps below, then extract both parts of the same Windows ZIP. No separate controller or AI setup is required for this version.

<a id="helmet"></a>

### I can’t find the helmet

1. Check the **main menu**. The yellow **EHR AI** ticket on the left and **AI by TierneyJunior** at the top tell you the plugin loaded. The EHR version by itself only confirms Endless Host Roles loaded.
2. Host **Play → Local → Classic**. Open **Edit**. Look **beside the GAME SETTINGS heading**, above the list of buttons. The red helmet stays there when you switch maps or open **Game Modes**. Another way in is the lobby gear → [**General → EHR-AI**](docs/gear-entry.jpg).
3. [**Lobby message waiting**](docs/gear-prompt.jpg) means there’s another prompt behind the menu. Go Back, close the menu and read it. If EHR asks to delete old logs, choose **No** to keep them. Reopen Edit.
4. If there’s no yellow ticket, close the game and check the [folder layout](README.md#install). Look for both `BepInEx\plugins\EHRAI.PrivateHost.dll` and `EHR-AI\install.json` under the same folder as the **Among Us.exe** you started. Another folder named after the ZIP between them and the game is a sign the files went one level too deep.

If you still need help, check `BepInEx\LogOutput.log` in that copy for **EHR AI Cockpit**. Mention whether you see a loading line and the first error beside it. Remove names, paths and chat before sharing anything. Keep your full logs private.

<a id="custom-maps"></a>

### Can I use my own map?

Install the map separately in a game copy with Among Us PC 7784 and EHR 8.1.2. Follow the map maker’s instructions for everyone joining. The AI download doesn’t include any maps.

**Switched map mods and the lobby still shows the last map?** Game copies can share a Windows profile. In our test, a LevelImposter lobby opened with Submerged still selected. We saw repeated `UpdateMapImage` errors until we picked LevelImposter. Before adding guests, open **Edit → Game Settings** and choose an installed map. Close Edit, check the name on the lobby board and reopen Edit. If you’re switching game copies, you can also pick The Skeld before leaving the first one.

Choose your map in **Edit → Game Settings**. Close Edit, then open it again to refresh **Game Modes**. EHR can keep the previous map’s buttons until you do this. Check the name on the lobby board and in the helmet before you add guests. On one setup the check mark sat on The Fungle even though the name correctly said Submerged.

| Playing on Submerged | Playing on LevelImposter |
| --- | --- |
| [![Submerged deck selection with five guests ready](docs/submerged-boarding.jpg)](docs/submerged-boarding.jpg) | [![Red helmet open with LevelImposter and Standard selected](docs/levelimposter-helmet.jpg)](docs/levelimposter-helmet.jpg) |
| Look for **Submerged** in Game Settings. Pick a deck at the start and after meetings. Choose **Upper Deck** for Deathrace and Quiz. Pick **Lower Deck** for Capture the Flag and Bed Wars. Both flags are downstairs, even if EHR calls the yellow base Communications. With five bots and just you, **Ready Players 5/6** can mean everyone is waiting for you. | Select **LevelImposter**. Close Edit and stand near the little blue crate by the laptop. Press **Use** at the bottom right to see your downloaded maps. If **Play** is dimmed for a local file, close that list and look for **Random Custom Map** at the bottom left. Reopen Edit and check that the helmet shows **LevelImposter** above the green button. |

Try the maps one at a time. Start with **Standard** and leave space for at least three guests if you’re playing alone.

<details>
<summary>What should I see at the blue crate?</summary>

![Two locally installed test levels under Downloaded Maps](docs/level-list.jpg)

The names here are examples from the test PC. Your list will show your own levels. The map files come from LevelImposter or the map’s creator. You don’t need to upload your map for this private Local test.

</details>

- **Keep them separate for testing.** [LevelImposter warns about running both together](https://github.com/DigiWorm0/LevelImposter/blob/0aff16d6e60d97a640c7c9cb6806f4333b1e700e/LevelImposter/Core/ModCompatibility/CompatibilityFlags.cs#L21-L22). We recommend a different game copy for each one. Neither is required for built-in maps.
- **Test versions** · We used development builds from [Reactor](https://github.com/NuclearPowered/Reactor/commit/fa421276473b9e53923a494f5a53683e995a0dab), [LevelImposter](https://github.com/DigiWorm0/LevelImposter/commit/0aff16d6e60d97a640c7c9cb6806f4333b1e700e) and [Submerged](https://github.com/SubmergedAmongUs/Submerged/commit/e94fec0d2e1ced09338520dcd0190abed72b293c). Older downloads can be incompatible with this game. See [what worked](RELEASE.md#coverage) before you try a combination.
- **Other maps** need to work with EHR itself first. Check that you can host a round on your own. If EHR reports **Unsupported map**, switch back to a working map. EHR AI can learn ordinary room boundaries, walkable floors and task controls. Try one guest first. Check that they spawn, reach a room and interact, then try a rematch. Some maps require a special client or use custom movement and tasks that guests can’t perform.
- **Small maps** work best with a mode that fits the layout. Try **Free For All** on an open floor. For task races, pick a level with working task stations.
- **No rooms on a LevelImposter map?** When you’re the only human and there’s space around the spawn, EHR AI can draw temporary turquoise squares on the floor. These give **Room Rush**, **Mingle**, **King of the Zones**, **Natural Disasters** and **Snowdown** places to use. The squares disappear at the end of the round. The arrows in Game Info point from your feet to each square. With other human players or a cramped spawn, choose a level that already has rooms. Other EHR-compatible maps with their own map number above 7 can try these markers in Room Rush and Mingle. We’ve only tested markers live on LevelImposter.
- **Snowdown keeps ending in a tie?** A point costs 20 coins. With the default 10-coin limit, players need the shop to upgrade. If your level has no shop control, set the coin limit to 20 in EHR before the match. Once you have 20 coins, use **Pet** outside the shop. With two-minute rounds and one-second pickups, four of five guests scored on Relay Six and all five scored on Drift Court.
- **Missing mode?** EHR decides which choices to show. For example, EHR 8.1.2 hides Natural Disasters on Submerged and hides Bed Wars, Capture the Flag, Deathrace and Quiz on LevelImposter. Choose one it offers.

See the [mode guide and testing notes](RELEASE.md#coverage). If you find a problem, include the map name, its version, game mode and the step where it stopped working.

### How much space do I need?

The player download is about 2 GB. If the ZIP, the extracted folders and the installed mod are all on the same drive, allow about 7 GB plus space for the game. Keep at least 768 MiB free after installation. The ZIP already contains the model. You can keep the downloaded ZIP on another drive.

The 3.5 GiB check for built-in AI is about **available memory**. Open **Task Manager → Performance → Memory** and check **Available** while the game is running. Closing unused applications can help. More guests share the same model, so a full room can be slower to answer. When you’re the only human, turn on **Pause → Models & voting → Quiet vote** for extra time if a guest still needs to vote.

### Can friends join with my lineup link?

**Share this lineup** shares your map, mode and seat counts. Custom map files and room codes stay out of the link. It opens the [lobby planner](https://tierneyjunior.github.io/AmongUs-AI/#preview). It won’t open the game or reserve a seat.

You can host alone. For a group, everyone needs to be on the same local network. Tell your friends about the bots, host **Local → Classic** and leave room for them before adding guests. A three-person group including the host has space for up to twelve bots. We tested one host PC with bots. Additional human players are experimental. Online matchmaking is unsupported.

### I opened it, but no one joined

Choose **Start built-in AI**. Checking the included model takes time on slower disks. Wait for the guest controls, pick a count and press **Add & run**. The host always controls how many join. Blue lights are people, mint lights are guests, amber lights show joining seats. Leave room for future friends. Use **Max** only when you want all available seats.

| Message | What to do |
| --- | --- |
| Check installation / Files differ | Close the game and reinstall both items from one intact archive. Leave game and EHR files alone. |
| Different game version | Check PC 7784 and EHR 8.1.2. Other builds are unsupported. |
| No Ollama model | Choose **Start built-in AI**. It comes with its own voice. |
| Qwen unavailable | Choose **Silent bots**, or free memory and try again. Built-in mode checks for at least 3.5 GiB available. |
| Low resources | Free memory and leave at least 768 MiB of disk space after installation. All modes check for at least 1.5 GiB of available memory at startup. |
| Lobby changed | Go back to your Local Classic lobby and try again. |
| Crew already active | End your other AI session. Only one controller can run per Windows session. |
| Session interrupted | If shutdown could not be confirmed, close this copy of Among Us before trying another session. |

### The AI is slow, wrong or repeating itself

Each guest makes decisions from its own information, while the PC shares the cost of running the model. It may miss a deadline, invent a detail or stay quiet. Fewer guests can help. Movement and basic actions can continue while a guest thinks. You can switch to silent play. No model receives a master list of other players' hidden roles.

### How do I tell what Qwen actually chose?

After a game, choose **Play Again → Edit → red helmet → Last round → Model choices**. Only guests who finished that round count toward the totals.

- **Confirmed votes** counts guest votes that went through, including skips. The first number tells you how many the model chose.
- **Destinations reached** works the same way for completed trips. Crossing a whole room in ten steps still counts as one trip. A trip cut short by a meeting doesn’t count as an arrival.

The guests share time on one model. Local rules can send a guest to deal with an alarm immediately or choose a destination while Qwen is busy. Expect the numbers to vary between games. Try a smaller crew if you want to give each guest more time to think.

### Can I change the lobby size or vote timer?

Set the room size while paused and alone, before adding guests, if the option is available. The guest limit is the smaller of 14 or the open seats. The optional **Quiet vote** period is for a host with only AI guests. If a guest can still vote when the timer expires, chat closes and a separate ballot opens for up to 75 seconds. Existing votes stand. If everyone finishes early, the results appear as usual.

### What is saved?

The session ends after at most two hours. Use **Play Again** promptly to continue after a match. Ending the session disconnects the guests. You can start another crew from the helmet after a clean stop.

Local records are in **%LOCALAPPDATA%\EHR-AI\Cockpit-1**. Basic logs cover operational events and results. Optional memory keeps per-seat action counts and a favorite room across games. With Memory on, a guest can recall its own counts and a visited room when the group returns to the lobby. Start a new crew and ask about an earlier game to bring up that seat’s last saved result. These saved details stay out of routes, meetings and votes in a new match. An optional replay can include guest roles, paths, private plans, chat and votes, and stays on disk. Ask everyone before enabling either setting. Changing the switches affects future runs and leaves existing records alone.

If you [report a problem](https://github.com/TierneyJunior/AmongUs-AI/issues), include the game version, EHR version and which button you pressed. A session's **readiness.json** lists the format, release, mode, exit status and package identity. Review it first. The field `publicReleaseAdmitted` stays `false` because a local test can’t authorize publication. An `exit` of `0` means the local helper finished normally. Keep chat, replays, player names, account details, entire logs and Windows paths private.

<details>
<summary>Copy a short bug report</summary>

Issues are public. Replace the prompts below with your answers. For a problem in a match, include the number of guests and what you saw on screen. Leave out names, chat and file paths.

```text
Which versions of Among Us, EHR and EHR AI did you use?
Did you choose built-in AI, Silent bots or My Ollama?
How many people and guests were in the room?
What did you click, in order?
What did you expect?
What happened instead? Include the exact error if it contains no personal details.
Does it happen again in a new lobby?
```

</details>

<a id="remove"></a>

## Remove or upgrade

Close the game. Move just these two items out of that game copy, keeping them together if you may want to roll back.

- **BepInEx\plugins\EHRAI.PrivateHost.dll**
- **EHR-AI** beside the game executable

Keep **EHR.dll**, **BepInEx**, game files and your other plugins in place. For a new version, copy both new items in from the same ZIP. To roll back, remove both new items and restore the previous pair. Settings and saves can be shared across game copies under your Windows profile. This process leaves those and your private session records in place.

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
