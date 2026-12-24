<p align="center"><img src="docs/EHR-AI.png" alt="EHR AI Orbital logo" width="246"></p>

# EHR AI for Among Us

**EHR AI is an Among Us mod that adds bots to private Endless Host Roles games.** Play solo with five bots, save a few seats for friends, or add guests as you go. You only need one game window on the host PC.

<p align="center">
  <a href="https://github.com/TierneyJunior/AmongUs-AI/releases/download/v0.4.0-beta.4/EHR-AI-0.4.0-beta.4-private.zip"><strong>⬇ Download for Windows</strong></a>
  &nbsp; · &nbsp; <a href="#1-put-ehr-in-a-copy-of-your-game">First-time setup</a>
  &nbsp; · &nbsp; <a href="https://github.com/TierneyJunior/AmongUs-AI/releases/tag/v0.4.0-beta.4">Release notes</a>
  &nbsp; · &nbsp; <a href="https://tierneyjunior.github.io/AmongUs-AI/">Website</a>
  &nbsp; · &nbsp; <a href="SUPPORT.md">Get help</a>
</p>

| 🎮 Play | 🤖 Fill the lobby | 💬 Chat |
| :--- | :--- | :--- |
| Host a private **Local Classic** game on **The Skeld**. | Add or remove bots in **Edit → helmet**. Start with five. | Play silently or enable **Ollama** for group discussions. |

> [!IMPORTANT]
> **Version 0.4.0-beta.4** requires Among Us PC build **7784** and **EHR 8.1.2**. Tell everyone bots are playing. Stay out of public and online matchmaking. [See what’s been tested](RELEASE.md).

**New in beta.4** • Assign personalities per seat, try cloud models with consent, follow one guest in spectator debug and replay completed games on a map. See the [showcase](https://tierneyjunior.github.io/AmongUs-AI/).

[![AI guests joining a lobby, walking through Cafeteria and discussing a meeting](docs/preview.gif)](docs/Orbital.mp4)

[Watch the 21-second gameplay preview](docs/Orbital.mp4) · Recorded in a private Local game with fourteen AI guests.

## What am I installing?

A **mod** is an add-on that changes a game. This setup uses two of them.

- **Endless Host Roles (EHR)** adds roles and settings to Among Us.
- **EHR AI** lets you fill empty seats with computer players, often called bots. They walk around, do tasks, use abilities, report bodies and vote. Each keeps its own notes about what it saw.

**Ollama** is an optional app that runs a language model on your PC. A language model is a program that can write chat messages and help bots make decisions. Skip it for your first game. The bots can play silently.

## Before you start

You need a Windows 64-bit PC and your own copy of **Among Us, PC build 7784**. This beta checks for that specific build and **EHR 8.1.2**. Newer game versions may fail the check. The game and EHR are separate downloads.

Leave **7 GiB of free disk space** for the launcher and **4 GiB of available memory**, plus room for the extra game copy below. The launcher keeps your original installation in place. Windows copies of Among Us still share saves and preferences, so keep your backups.

## 1. Put EHR in a copy of your game

Already have EHR 8.1.2 working with build 7784? Skip to step 2.

1. Close Among Us. In your Steam Library, right-click **Among Us → Manage → Browse local files**. This opens the folder containing `Among Us.exe`. Windows may hide the `.exe` ending.
2. Make a new folder such as `C:\Games\Among Us EHR`. **Copy** all the files and folders from the game folder into it. Leave the originals where they are.
3. Open the [official EHR 8.1.2 download page](https://github.com/Gurge44/EndlessHostRoles/releases/tag/v8.1.2). Under **Assets**, choose the Windows Steam package for this Steam example. You need the full ZIP, including the mod loader.
4. Right-click the ZIP and choose **Extract All**. Copy the extracted contents into your **new game copy**. Open that folder and check that `BepInEx` and `Among Us.exe` sit side by side.
5. Open `Among Us.exe` from that copy. The first start can take several minutes. Look for **EHR 8.1.2** on the main menu. Once you see it, quit the game and exit Steam. If you only see the ordinary menu, check the folder layout before continuing.

## 2. Let Windows check your setup

Skip ahead to step 3. START.cmd can open missing installers through Windows Package Manager. If setup stops, install the following manually and reopen START.cmd.

| Download | What to choose |
| --- | --- |
| [Python for Windows](https://www.python.org/downloads/windows/) | Find **Python 3.13** and choose **Windows installer (64-bit)**. Keep the Python launcher and Tcl/Tk options selected. |
| [Microsoft .NET 8](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) | Find **.NET Runtime 8.0** and choose **Windows x64**. Run the installer. |

## 3. Open EHR AI

1. [Download the play ZIP](https://github.com/TierneyJunior/AmongUs-AI/releases/download/v0.4.0-beta.4/EHR-AI-0.4.0-beta.4-private.zip). Its name ends in **`-private.zip`**. This is the right file for playing. GitHub’s **Source code** downloads are for developers.
2. Right-click the ZIP → **Extract All**. Use a new empty folder such as `C:\Games\EHR AI`, separate from both game folders.
3. Double-click **`START.cmd`** in that folder. Click **Choose** and select the game copy where you saw EHR 8.1.2.
4. Set **Local model** to **off**. Tick **I will host a private Local game only** and click **Copy and launch**. The launcher prepares a separate game for the bots and backs up your settings. Leave the launcher open.

## 4. Play your first round

1. In Among Us, select **Play → Local → Classic**. Host a room on **The Skeld**.
2. In the lobby, check **Edit → Roles Settings → Impostors**. If every role is set to zero, raise **Impostor** to 1 and its chance to 100%. Otherwise the whole lobby may win immediately as Crewmates. Then select **Edit → helmet**. Choose **5** and press **Add & run**.
3. Wait about 20 seconds. When the room shows **6 players** including you, close Edit and press **Start**.
4. For another round, choose **Play Again** within one minute. When you’re done, open **Edit → helmet → End AI session** in the lobby. Wait for the guests to leave, then quit the game.

**Why start with five?** A smaller room gives each bot more time to use the local model. In our beta.3 Windows test, 14 guests finished a six-meeting match and all returned to the lobby. Results may vary on other PCs. Some role abilities are still experimental.

## Optional · Give the bots a voice in text chat

Install [Ollama for Windows](https://ollama.com/download/windows) and open it. Open **PowerShell** from the Windows Start menu. Paste each command below and press Enter. Wait for the first download to finish before starting the second.

```powershell
ollama pull qwen3:0.6b
ollama pull qwen3:4b
```

These download two models and need extra disk space and memory. The smaller model helps with movement and votes. The larger one can write chat messages. With only the smaller model, guests stay silent.

Restart `START.cmd`, choose **hybrid**, then open **Edit → helmet → Models & voting** in your lobby. Select **Qwen 4B** for lobby and meeting chat. Bots can bluff, repeat themselves or get details wrong.

Playing alone with bots? **Quiet vote** can give them up to 75 seconds to vote after chat closes. Your own vote carries over.

## Pick a personality and model

Open **Crew** to choose a Scout, Analyst, Diplomat, Maverick, Skeptic or Wildcard for each seat. These styles guide the language model. Rules-only guests do not use them.

**Add cloud model** supports OpenAI, Claude, Gemini, DeepSeek and OpenRouter. Keep local Qwen for scheduling and fallback. Enter a provider model ID, API key and request cap for this launch, pick a seat and save. Everyone must agree before you share observations and chat with an outside service. API usage can cost money. The cap counts calls across providers, not dollars.

**Spectator debug** shows the selected bot’s plans and suspicions. Use it only for observation with everyone's permission. Leave it off when playing competitively.

## Give each bot its own history

Before launching, open **Crew**. Leave a seat on **Default** to follow your usual settings. To experiment, choose a model for a specific AI seat. Keep the Qwen setup above for scheduling. LM Studio support is experimental and uses its local server on port 1234.

Ask everyone first. Both options below start off.

- **Memory** remembers each bot seat’s task, chat and vote counts and a frequently visited room. Seat numbers follow join order. Use **Forget history** to reset them.
- **Replays** let you compare a bot’s goals with what it said and did. After a completed round, end the session, close the game and open **Replays** in the launcher. Bots may quote people in chat, so keep these files private.

## Help and technical details

- [Fix setup problems or remove the test copy](SUPPORT.md) · [Report a bug](https://github.com/TierneyJunior/AmongUs-AI/issues)
- [Detailed host guide](source/successor/private_alpha/README.md) · [Test results and known issues](RELEASE.md)
- [Build from source](source/README.md) · [File checksums](SHA256SUMS.txt)

The downloads preserve the tested preview files exactly, including their original private testing labels. This public beta still supports private Local games only.

## License and credits

**EHR AI was created by [TierneyJunior](https://github.com/TierneyJunior)** so friends can play together even when they don’t have a full lobby. The host chooses how many computer players to add and how many seats to save for friends.

Thanks to [Gurge44 and the Endless Host Roles contributors](https://github.com/Gurge44/EndlessHostRoles) for the mod that EHR AI builds on.

Original EHR AI contributions use [GPL-3.0-only](LICENSE). See [notices](NOTICE), the [EHR license](source/release/beta/EHR-LICENSE.txt) and [Hazel license](source/successor/third_party/impostor-hazel/LICENSE). Supply your own game, EHR installation and any model weights.

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
