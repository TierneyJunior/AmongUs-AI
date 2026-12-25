# Help with EHR AI 1.0.0

[First game guide](README.md#play) · [Build and test status](RELEASE.md)

<a id="versions"></a>

### Which version do I have?

Look for **EHR 8.1.2** on the bar across the main menu and **7784** in the small game version near the bottom. [This screenshot shows both numbers](docs/crew-ticket.jpg). They identify different things. EHR AI 1.0 requires this particular game build and EHR version together.

- **No EHR bar?** Make sure you opened the game copy you prepared. For a first Steam install, the [EHR 8.1.2 release](https://github.com/Gurge44/EndlessHostRoles/releases/tag/v8.1.2) lists a ZIP with **Steam** in its name under **Assets**. The file called **EHR.dll** on its own lacks the loader.
- **A different number?** Stop before adding the guests. Use an already compatible licensed copy or wait for a release that supports your build. Changing a filename won’t change the version.
- **Only code or a folder called source?** Use [EHR-AI-1.0.0-Windows-x64.zip](https://github.com/TierneyJunior/AmongUs-AI/releases/download/v1.0.0/EHR-AI-1.0.0-Windows-x64.zip). Its two top-level folders are **BepInEx** and **EHR-AI**.

If you see **Tags**, open [Latest release](https://github.com/TierneyJunior/AmongUs-AI/releases/latest) and expand **Assets**. Look for the filename ending in **Windows-x64.zip**. When using a newer release, check the game and EHR versions listed there before installing.

### I still see the old setup instructions

The previous Cockpit preview relied on programs installed separately. If the helmet sends you to a Windows setup script, the game is running an older plugin. Close it. Follow the removal steps below, then extract both parts of the same Windows ZIP. No separate controller or AI setup is required for this version.

### I can’t find the helmet

Host a private **Local → Classic** game on **The Skeld** in Standard mode. Open **Edit** in the lobby. The red helmet appears next to **Game Settings**. If the helmet is missing or says [**Lobby message waiting**](docs/lobby-message.jpg), close Edit with the **X** at the top right. Check the message in the lobby and reopen Edit. If EHR asks to delete old logs, choose **No** to keep them. You can continue in the same lobby.

On the title screen, press the yellow **EHR AI** ticket on the left, then choose **How to play**. The paper starts closed so you can see the game background. Check your game version, EHR 8.1.2 and the [folder layout](README.md#install). A folder inside another folder with the ZIP's name usually means you need to move its contents up one level.

### How much space do I need?

The player download is about 2 GB. If the ZIP, the extracted folders and the installed mod are all on the same drive, allow about 7 GB plus space for the game. Keep at least 768 MiB free after installation. The ZIP already contains the model. You can keep the downloaded ZIP on another drive.

The 3.5 GiB check for built-in AI is about **available memory**. Open **Task Manager → Performance → Memory** and check **Available** while the game is running. Closing unused applications can help. More guests share the same model, so a full room can be slower to answer. When you’re the only human, turn on **Pause → Models & voting → Quiet vote** for extra time if a guest still needs to vote.

### Can friends join with my lineup link?

**Share this lineup** tells your friends how many people and bots you want. It opens the [lobby planner](https://tierneyjunior.github.io/AmongUs-AI/#preview). It won’t open the game or reserve a seat.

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
