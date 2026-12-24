<p align="center"><img src="docs/banner.svg" width="100%" alt="EHR AI · Bots for Endless Host Roles in Among Us"></p>

<h1 align="center">Among Us with AI guests</h1>
<p align="center">Short a few friends for game night? Add up to 14 computer players and find out who can bluff their way through a meeting.</p>

<p align="center">
<a href="https://github.com/TierneyJunior/AmongUs-AI/releases/download/v0.4.0-beta.4-cockpit/EHR-AI-0.4.0-beta.4-Cockpit-drop-in.zip"><img alt="Download Cockpit for Windows x64" height="36" src="https://img.shields.io/badge/Download_Cockpit-Windows_x64-65efd0?style=for-the-badge&amp;labelColor=10263b"></a>
</p>
<p align="center">
<a href="#install">Install</a> · <a href="#play">First game</a> · <a href="#chat">Bot chat</a> · <a href="RELEASE.md">Release notes</a> · <a href="https://tierneyjunior.github.io/AmongUs-AI/">Gameplay showcase</a>
</p>

> [!IMPORTANT]
> **Beta.4 Cockpit** needs Windows x64, **Among Us PC build 7784** and **Endless Host Roles 8.1.2**. Host private **Local → Classic → The Skeld** games only. Tell everyone bots are playing. Public and online matchmaking are unsupported.

[![AI guests arriving in the lobby and discussing a meeting](docs/preview.gif)](docs/Orbital.mp4)

[Watch 21 seconds of gameplay](docs/Orbital.mp4) · Earlier private session with fourteen AI guests.

<img align="right" width="108" src="docs/EHR-AI.png" alt="Look for the red helmet in Edit">

## Meet the Cockpit

Click the red helmet beside **Game Settings** to manage guests inside Among Us. Watch the seat lights turn cyan as bots join. The host has an amber seat.

| Want to… | In the lobby |
| --- | --- |
| Fill three empty seats | **Edit → helmet → 3 → Add & run** |
| Change how bots talk or vote | **Pause → Models & voting** |
| Keep the lobby quiet | Switch **Lobby chat** off |
| Save a seat for a friend | **Pause → Remove…**, pick a guest, then **Resume** |
| Return to EHR settings | **Back** |

<a id="install"></a>

## Install Cockpit

A **mod** is an add-on that changes a game. This setup uses two of them.

- **Endless Host Roles (EHR)** adds roles and settings to Among Us.
- **EHR AI** lets you fill empty seats with computer players, often called bots. They walk around, do tasks, use abilities, report bodies and vote. Each keeps its own notes about what it saw.

**Ollama** is an optional app that runs a language model on your PC. A language model is a program that can write chat messages and help bots make decisions. Skip it for your first game. The bots can play silently.

<details>
<summary><strong>First mod? Click here to set up EHR in a copy of your game.</strong></summary>

1. Close Among Us. In your Steam Library, right-click **Among Us → Manage → Browse local files**. This opens the folder containing `Among Us.exe`. Windows may hide the `.exe` ending.
2. Make a new folder such as `C:\Games\Among Us EHR`. **Copy** all the files and folders from the game folder into it. Leave the originals where they are.
3. Open the [official EHR 8.1.2 download page](https://github.com/Gurge44/EndlessHostRoles/releases/tag/v8.1.2). Under **Assets**, choose the Windows Steam package for this Steam example. You need the full ZIP, including the mod loader.
4. Right-click the ZIP and choose **Extract All**. Copy the extracted contents into your **new game copy**. Open that folder and check that `BepInEx` and `Among Us.exe` sit side by side.
5. Open `Among Us.exe` from that copy. The first start can take several minutes. Look for **EHR 8.1.2** on the main menu. Once you see it, quit the game and exit Steam. If you only see the ordinary menu, check the folder layout before continuing.

</details>

1. **Quit the game.** Use a separate copy that already opens with EHR 8.1.2. Back up your settings first. Game copies share Windows saves.
2. **[Download the Cockpit ZIP](https://github.com/TierneyJunior/AmongUs-AI/releases/download/v0.4.0-beta.4-cockpit/EHR-AI-0.4.0-beta.4-Cockpit-drop-in.zip)** and choose **Extract All**. Copy both **BepInEx** and **EHR-AI** into the folder containing `Among Us.exe`. Merge folders. If Windows asks to replace a file, cancel and check for an older installation.
3. **Double-click `Among Us.exe`.** If Python or .NET is missing, close the game and run `EHR-AI/Setup.cmd` once. It can help install [Python 3.13 x64](https://www.python.org/downloads/windows/) and [.NET 8 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).

```text
Your EHR game copy
├── Among Us.exe
├── BepInEx
│   └── plugins
│       └── EHRAI.PrivateHost.dll
└── EHR-AI
    ├── Setup.cmd
    ├── attach.py
    └── Runtime
```

Already using the separate launcher? Follow the [original beta.4 guide](LAUNCHER.md) for that edition. Only run one controller at a time.

<a id="play"></a>

## Play your first round

1. Choose **Play → Local → Classic**. Host **The Skeld** in **Standard** mode.
2. Open **Edit → Roles Settings → Impostors**. If all roles are at zero, set one Impostor to **100%** so the round can start properly.
3. Open **Edit → helmet**. Pick **3** and press **Add & run**. Wait for **3 AI ready** and **4 of 15 seats**, including you. Close Edit and press **Start**.
4. Choose **Play Again** for another round. To stop, use **End AI session** in the lobby. Restart the game to begin a fresh AI session. Sessions last up to two hours.

<a id="chat"></a>

## Give the bots a voice

Install [Ollama for Windows](https://ollama.com/download/windows) and open it. Open **PowerShell** from the Windows Start menu. Paste each command below and press Enter. Wait for the first download to finish before starting the second.

```powershell
ollama pull qwen3:0.6b
ollama pull qwen3:4b
```

These download two models and need extra disk space and memory. The smaller model helps with movement and votes. The larger one can write chat messages. With only the smaller model, guests stay silent.

Restart the game. In the lobby, open **Edit → helmet → Models & voting** while paused. Choose **Qwen 4B** for lobby and meeting chat if available. Bots can bluff, repeat themselves or get details wrong.

<details>
<summary><strong>Personalities, memory and optional cloud models</strong></summary>

Hold **Shift** the first time you click the helmet to open Crew settings. Choose a personality for each seat or leave it on Default. Ask everyone before enabling memory, replays, spectator tools or cloud models. Cloud services can receive chat and observations and may charge for requests. Keep logs and replays private.

</details>

## Help and downloads

- [Troubleshooting and removal](SUPPORT.md) · [Report a bug](https://github.com/TierneyJunior/AmongUs-AI/issues)
- [Cockpit test results](RELEASE.md) · [Checksums](cockpit/SHA256SUMS.txt) · [Build Cockpit from source](cockpit/release/dropin/BUILD.md)
- [Original launcher](LAUNCHER.md) · [Base source](source/README.md) · [Base checksums](SHA256SUMS.txt)

## License and credits

**EHR AI was created by [TierneyJunior](https://github.com/TierneyJunior)** so friends can play together even when they don’t have a full lobby. The host chooses how many computer players to add and how many seats to save for friends.

Thanks to [Gurge44 and the Endless Host Roles contributors](https://github.com/Gurge44/EndlessHostRoles) for the mod that EHR AI builds on.

Original EHR AI contributions use [GPL-3.0-only](LICENSE). See [notices](NOTICE), the [EHR license](source/release/beta/EHR-LICENSE.txt) and [Hazel license](source/successor/third_party/impostor-hazel/LICENSE). Supply your own game, EHR installation and any model weights.

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
