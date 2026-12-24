# EHR AI 0.4.0-beta.4

**Private release candidate. Keep this copy private during testing.**

For private Local games on **The Skeld** in **Classic** mode. One person hosts in a game window. Each AI occupies one seat and connects independently, with no extra game window. Invite only players who know they are playing with AI.

## Start on Windows

Extract into a new empty folder and double-click START.cmd. It checks for Python 3.13 x64 with Tk and the .NET 8 runtime. If missing, it calls Windows Package Manager for the corresponding installer. Review any prompts. If WinGet is unavailable, use the manual instructions below. Supply your own game, EHR and optional models.

## Crew and replays

- Assign one of six personality styles per seat. They influence model prompts, including risk and speech. They do not force an action or affect rules-only mode.
- Spectator debug is off by default. Use only with everyone's permission for observation. It shows private goals, recent places, alarms and suspicion or trust signals for the selected seat. Scores are estimates, not evidence. Closing the window leaves the game running.
- In Crew choose Add cloud model, enter an exact provider model ID and API key, set the shared request cap, assign the model to a seat and save. Keys and cloud choices expire when the launcher exits. OpenAI, Claude, Gemini, DeepSeek and OpenRouter require separate provider access. Request limits do not cap the dollar cost. Use JSON-capable models with short response times. Keep local Qwen and a supported voice installed for the scheduler. Expired, invalid or unavailable replies can fall back to local behavior. Cloud requests can include private guest observations, past activity counts and player chat. Only enable with everyone's consent. Do not enter secrets in chat.
- The replay shows numbered seats on a schematic map with trails, event jumps, filters and speed controls. Faded dots indicate ghosts. During meetings and gaps the position display pauses. Older files retain their original viewer.

Choose Crew before starting. Join numbers 01–14 can use different local Ollama models or the LM Studio local server at 127.0.0.1 port 1234. Only use trusted models and a private local server with logging disabled. The existing Hybrid mode needs a supported Qwen model installed in Ollama to schedule decisions. Off disables model calls. Model overrides apply to that guest across phases. If an override is unavailable the standard model can take over. Changing a guest's color does not move their profile.

Both history and replays start off. History stores up to eight completed rounds of that seat's task, message and vote counts plus the most visited room in the last round. It follows the join number across launches. Forget history clears these statistics. Replays may contain player quotes and private bot plans. Get consent before turning them on. Finish the match, close the game and wait for cleanup. Open Replays on the next launch to find the local HTML files. Delete those files separately to remove saved replays. No unfinished guest gets a replay.

## Play from the game window

Double-click **PLAY.cmd** for setup or a one-hour game. **START.cmd** lets you change the duration, choose a model or recover. Both use the same in-game controls. For the optional desktop controller, open **PANEL.cmd** after setup. It replaces the in-game controls for that session.

1. Choose **Play → Local** and host a Classic game on The Skeld. Open **Edit → EHR-AI**. During play, open the gear menu and choose **EHR-AI** beside EHR Options. Return to the game to clear the controls from view.
2. Choose your guest count. **Add & run** admits that many guests one at a time and starts their decisions. Allow about four seconds per guest. Wait for everyone to connect before starting the round. No seats fill automatically.
3. Press **Meetings** to cycle through Calm, Social and Lively. Toggle lobby walking or chatting separately. Open **Models & voting** to choose voices. Pause in the lobby to change them. **Rules only** keeps local play active and makes guests silent. You can switch between 10 and 15 seats while alone and paused.
4. Use **Pause** to stop new AI actions. **Remove** lets you pick a guest by number or confirm removal of everyone in the lobby. For a rematch, press **Play Again** within one minute. **End AI session** disconnects the AI. Quit the game to complete cleanup. Relaunch to play again.

The selected local model writes each guest’s messages from scratch. Guests decide what to say, when to listen and what to keep private. The game supplies its own announcements and ability controls. Missing, stale or rejected lines are never replaced with canned messages.

During a meeting, guests can remember which names they saw in red even after the chat opens. EHR can color the number and the name differently. Guests check the name itself and ignore camouflaged labels. A highlight tells the model what the guest saw. Its cause stays unknown. Special markings such as a Psychic’s list keep their own meaning.

### A separate vote without chat

For a game with just you and AI guests, open **Edit → EHR-AI → Models & voting** and turn on **Quiet vote**. The default is off. Start the round with the AI running. The host checks the guest list again at countdown. The option applies only in this Local room, with at least one AI guest. It does not change saved meeting times.

The host can vote during the usual voting time. **Chat closes in** counts down the rest of the conversation. AI guests hold their regular votes until the conversation ends.

If an eligible guest still needs to vote, **Voting only** starts with a fresh 75-second countdown. The host’s vote carries over. If you haven’t voted yet, you can still cast it. Open chat to reread the discussion. The typing box and Quick Chat are hidden until the vote ends. Game announcements and role effects can still appear. Voting can finish early once everyone has voted. Unlimited meetings keep the usual rules.

### A mixed room for 15 players

In a full Skeld lobby, try **2 Impostors** and a **45-second** kill cooldown. Save the following mix in a spare preset. The launcher leaves your EHR presets alone. Select the Impostor count separately under **Vanilla Settings**.

| Group | Roles to enable at 100% with one of each |
| --- | --- |
| 10 crew | Investigator, Mayor, Mechanic, Medic, Scientist, Sheriff, Snitch, Speed Booster, Tracker, Veteran |
| 2 Impostors | Bounty Hunter, Vampire |
| 3 neutrals | Jackal, Jester, Opportunist |
| After death | Guardian Angel, Haunter, Meeting Angel, Minion, Phantasm, Shade, Warden |

Use one killing, one evil and one benign neutral. Leave other starting roles off for this deal. Jackal can recruit a crewmate. Turn off recruitment of Impostors. Ghost powers use the seats of players who have died. Eligibility and the order of deaths affect which powers appear. Smaller groups can get a different deal.

For a second mix, swap Jester for Vulture and leave Phantasm off. EHR puts both Jester and Vulture in the evil neutral category, so keep the same neutral counts. This removes the chance of an early Jester win.

If all guests disappear during the intro, disregard the solo result, quit and let the launcher finish cleanup. Local logs can record the game transition that reset a guest connection. Relaunch with **PLAY.cmd** after cleanup.

## Choose voices in Edit → EHR-AI → Models & voting

Use the arrows to choose **Lobby voice** and **Meeting voice** separately before adding guests or while paused in the lobby. During a match you can view these choices from Settings. **Remember voices** saves only the two voice choices and their local model identifiers in `%LOCALAPPDATA%\EHR-AI\Beta-20261201\voice-settings.json`. If the saved models are missing or changed, check the selections and save again. To undo a saved choice, reselect the original voices and press **Remember voices**.

| Choice | What it does |
| --- | --- |
| Qwen 4B | Standard voice when Instruct is unavailable or the strategy preset is Qwen 4B. |
| Qwen 4B Instruct | Preferred with Hybrid when the verified local import is installed. With Hybrid, this meeting voice also handles close or disputed votes. |
| LFM 1.2B | Faster conversational option. Can invent details and give inconsistent accounts. |
| Mixed | Alternates Qwen and LFM by guest slot. A guest keeps its voice for the session. Selecting Mixed for both channels keeps the same assignment across them. |
| Other installed names | Experimental. A model that cannot return valid structured answers in time may stay silent. |

**Routes & votes** controls the Qwen strategy preset separately. Keep **Qwen Hybrid** for fast movement choices and extra deliberation on close ballots. **Qwen 0.6B** can choose destinations and votes. It repeated private notes in chat tests, so it no longer appears in the voice menus. If it is the only model installed, guests play silently. If the VM starts low on memory, Hybrid can also start with just 0.6B and no speech. Check Models before starting the round. A saved voice choice that included 0.6B needs to be selected again with a different voice.

The controller checks the local identity of the optional Instruct model before offering it. Other experimental voices can only supply speech and private intentions. **Rules only** disables both voices. **Lobby chat** is a separate on/off switch for lobby messages.

The menu reads the local Ollama inventory at startup. Install a compatible local model yourself, then relaunch. One of the two tested Qwen versions is required for model play. This VM uses `ehr-lab-lfm:1.2b` for LFM. Recognized LFM tags also include `lfm2.5:1.2b` and `lfm2.5:latest` with the LFM2 family. Mixed uses the largest installed Qwen preset and LFM. Up to 12 additional small local GGUF tags (up to 3 GiB each) can appear. Their labels are the local model names, shortened for the screen. Only use instruction models you trust with a player's observations and public chat. Changing chat models never gives a guest access to another player's private notebook.

## Walking update

AI guests now continue along a clear route while the game confirms their progress. In open space they can turn without stopping. Guests may still slow down at tight corners, stop at consoles or change plans when they see a body. Pause stops new input immediately. The game can finish playing a short movement already sent.

If a meeting interrupts a MedBay scan, the guest checks whether it still holds the scanner when play resumes. It releases its own reservation and starts the scan over on a later visit.

The beta keeps its own game copy. Keep the earlier alpha folder and finish recovery with that kit before switching. A new beta copy does not carry over the alpha’s saved model choices or presets. Unity settings still belong to this Windows account.

## Before the first game

- Use Windows x64, Python 3.13 x64 with Tk and the Python launcher, and the Microsoft .NET 8 x64 runtime. No Python packages or SDK are required to play.
- You need your own working Among Us PC build 7784 with EHR 8.1.2 and the matching BepInEx installation. It must have run once to generate its interop files. Game files, mods from the original installation and model weights are excluded from this ZIP.
- Close Among Us and Steam. Leave at least 7 GiB of disk space and at least 4 GiB of memory free. Use a local drive. Keep the ZIP and extract **all** files to a new folder outside the game. Keep this kit together. Do not copy any DLLs into your installation.
- Check the ZIP against the separately supplied SHA-256. Double-click **START.cmd**. On the first run choose the folder containing **Among Us.exe**. Select the model and duration, confirm private play and click **Copy and launch**. On later runs choose **Launch private game**.
- Allow time for verification and backup. The copy is at `%LOCALAPPDATA%\EHR-AI\Beta-20261201\Game`. The selected game is read only. Windows Unity saves, logs and preferences are shared across game copies under this Windows account. A restore point is created before each launch.

## First match with the optional PANEL.cmd desktop panel

1. Keep the launcher open. On the first run a blank game window can last a few minutes while the helper loads. Keep EHR at the tested version, decline any old-log deletion and use **Play → Local**. Host **Classic** on **The Skeld** within ten minutes. Avoid Online, updates, public rooms and other modes. For a same-machine test, cancel any Windows firewall prompt. Do not grant broader network access.
2. Wait for the panel to confirm steady lobby updates and display the actual seat count. The game can display 15 even when the room allows 10. To change the limit, use **Set 15 seats** or **Set 10 seats** while the panel is paused and you are alone in the lobby. Wait for the new total. This optional control changes only the current Local room setting. It does not start a game or connect guests.
3. Leave room for people. Begin with **5 AI** if there are enough seats. Choose the number and press **Add AI** once. It adds up to that many *additional* guests. Guests join one at a time to give EHR time to send its welcome and settings. Allow about four seconds per guest. Wait until each row shows **Host confirmed** and there are no pending guests.
4. Use standard task and win settings, with **No Game End off**. For an initial match, keep roles simple and use English. Allow discussion and voting time. Click **Start** on the AI panel, then start the round in the game. You still control the host, including its movement, discussion and votes.
5. **Pause** stops new AI actions and cancels pending decisions. The game clock keeps running. **Resume** uses fresh observations. To change language models, pause first. Stop if the roster or connection looks wrong.
6. Choose **Play Again** within the first minute at the results. Stay in the lobby while everyone returns. Allow about a minute for 14 AI. The return window is 100 seconds from the end of the round, with 3.5 seconds per earlier slot added only while the lobby stays open. Once everyone is confirmed, you can use **Remove selected**, **Remove all AI** or **Add AI** in the lobby. The controller never fills vacancies automatically.
7. To undo an optional seat change before leaving, pause and remove all AI in the lobby. When alone, choose the original size and verify the total. Press **Stop** to disconnect any remaining owned guests. Wait for **Stopped**, quit the game and close any remaining panel. Leave the console open through cleanup. The helper is then archived outside the game. If the panel reports a failure, check the local session record before retrying.

The duration includes launch and two minutes for shutdown. At the warning, stop and quit. The launcher will close its private game process at the hard deadline. Low memory or low disk space can shorten this window. Closing the console abruptly also ends the game.

## Who chooses where to go

With **Qwen Hybrid**, each guest uses **qwen3:0.6b** for travel and most votes. A 4B model handles some close ballots. Hosts choose the voices separately. Guests share model weights on the host. Each has a separate notebook.

The model writes a private goal and names a destination in its own words. It sees the map, its own role and win condition, its tasks, recent route and a selection of personal observations. It can plan while walking or working. An opening idea uses only map knowledge until assignments arrive. The controller checks the destination against a fresh view and handles steering, turns and collisions. A guest can follow someone only while it can see them. A suit seen through a camera does not provide a tracking target.

During a discussion, a guest can write a private plan while speaking or listening. That plan may be entirely different from what it tells the group. Public chat never directly issues an input. When the vote ends, the movement model receives the private plan. It can choose a waypoint on the way to a named destination. The controller checks the plan again after the ejection screen clears. A change of owner or role, death or pause cancels it.

On The Skeld, guests can visit Security and watch the four camera feeds if the device is available. They remember apparent colors and bodies on visible parts of the feeds. They cannot report through a camera. A guest with access to a Scientist tablet can compare its own Vitals readings. The Skeld has no separate Vitals station. Guest observations can miss people or show a disguise.

Each player takes time to read ordinary task panels and work through the individual gestures at their own pace. The scan timer and emergency controls keep their original timing.

The controller handles reports, alarms, visible-player tracking and role actions. Those can take priority over an ordinary trip. If the model is late or names an unavailable or ambiguous destination, the guest can act locally. A late answer cannot redirect a trip.

## Conversation and voting

Before a round, guests can talk without knowing their roles. In a meeting, the selected voice gets that guest's personal win condition, selected evidence and public discussion. The model writes a short English message or stays quiet. It chooses the tone and strategy freely. A crewmate can bluff just as an impostor can. Guests remember their own confirmed words separately from their observations. A new statement can change a pending decision. With enough time, a guest who reports a body can try once more if the first generated message fails a check. Choosing silence still counts as a pass. Short meetings, rate limits, role restrictions and model speed affect how many guests speak. Guests may still misunderstand a question, invent details or make poor choices.

Lobby and meeting messages go to the group. You can use a name in the lobby and a color in meetings. Any guest with something to add can respond, even when you asked someone else. A guest named in another player's alibi can check that story against their own route. A claimed vote is public testimony. A guest remembers its own submitted vote only after confirmation.

The meeting voice also writes free text for Journalist notes, Jailor questions and the Ventriloquist ability. Those actions use separate EHR channels. A canceled or rejected line cannot be rerouted into public chat. The controller chooses when an ability can be used and supplies its command, recipient and fixed inputs such as yes or no. A voice cannot issue commands through its text.

The controller handles repairs, fast reactions and role abilities. It can cast a local ballot if the model misses the deadline. Per-round memories reset for the next game. The controller journal records the source of decisions without storing conversation text or individual vote targets. The game and Ollama can maintain their own logs.

Try asking **“Blue, where were you when the lights went out?”**, **“Who saw Lime?”** or **“Orange, where were you before the report?”**. Each guest remembers its own route, the first place it noticed each alarm and the last location where it saw each apparent color for up to four intervals of play. A guest in a corridor may name a nearby landmark. Guests can miss people, forget details or be fooled by a disguise. The model receives a limited selection from that guest’s view, including earlier sightings when relevant.

For each vote, Qwen sees that player’s objective, personal evidence, public claims and the actual ballot labels. The controller checks its answer against the current ballot. A vote can be postponed when there is time. The game determines whether skipping is possible. With **Qwen Hybrid** and the reviewed **4B Instruct** meeting voice, the larger model can also handle early ballots and quiet votes while time and memory allow. The smaller model can take over when time is short, available memory drops or a large-model answer fails. Any player can misjudge a claim.

Start local Ollama with both tested Qwen models installed for **Qwen Hybrid**. Check the exact names with `ollama list`. With one Qwen preset installed, Hybrid uses it for routes and votes. Hybrid selects the smaller model if free or reservable memory is below 5,500 MiB at selection. The Models page shows the active mode. The default voices follow the initial choice until you change them. Without Qwen, guests can play and vote, but they do not chat. Default model requests use Ollama on 127.0.0.1 port 11434. Crew can opt into other providers. The kit never downloads a model. The controller checks local tag metadata again before inference.

To limit memory use, the controller periodically asks Ollama to unload each model after an answer. The next request can take longer while it reloads. Each player's notebook stays available in the controller until the round ends. Run other sessions using the same model separately to avoid delays. A session ends early if the machine runs low on available memory or disk space.

The optional desktop panel counts destinations selected by Qwen and meeting replies separately. A choice can be interrupted. In the session's `controller/events.jsonl`, a `destination` entry with `source` set to `model` gives the guest slot, round and action number. A matching confirmed `move` shows the guest actually walked. The `opening` flag distinguishes a provisional opening plan from a live decision. The `changed` flag means the destination differed from the local choice. The `after_vote` flag identifies a trip proposed in a discussion. A direct fallback for that private plan uses `source` set to `plan`. A confirmed movement alone does not prove arrival. Check the route’s `arrival` receipt too. These entries omit destinations and model prompts.

## What is covered

| Component | Version or scope |
| --- | --- |
| Private helper | 0.4.0, in the copy only for the session |
| Controller and runtime | Matching build in this kit, private protocol 5, personal view 2 |
| Host | Among Us PC 2026.12.1, EHR 8.1.2 |
| Guests | Manual, 1 to 14 subject to actual free seats |
| Map and mode | The Skeld, Classic, Local |
| Playbook | 431 Classic main entries, 10 ghosts, 104 add-ons and 8 status entries |

See **ROLE_COVERAGE.csv** for strategies and recorded observations. **CLASSIC_ASSIGNMENT.csv** describes the upstream selection paths, including entries outside Classic. A dash in the action column means there is no extra action clause. Task, meeting, passive or shared actions may apply. Earlier evidence is summarized in **CORE_11.md**. Use the accompanying acceptance record for the exact ZIP and live results. A configured tactic does not prove the effect has occurred in a match.

**Known limits.** This is a private alpha. Many roles, conversions, unusual options, mixed human groups and large lobbies still need live verification. Messages are limited to 70 characters in the lobby and role channels and 100 in meeting chat. Information and targeting depend on the individual guest's view. Guests may wait when they cannot confirm a role, route or outcome. Do not count a silent or unconfirmed action as a success. Adding guests never changes capacity. Game settings determine valid starting populations and win conditions. The game may still show its own account or update notices.

## Recovery and rollback

On this VM the initial loading screen has occasionally stayed at 0% for about two and a half minutes. Allow a few minutes before deciding it has stalled. Keep just one copy running.

For local troubleshooting, **controller/language.json** includes median, 95th percentile and maximum time for up to 512 recent accepted replies per category under **replyTimes**. Timed-out requests are counted separately. The private helper also batches Unity frame intervals in the local game log. These timing summaries contain no chat or player identities. Other parts of the game log can contain both.

In the earlier full-room tests, a few guests waited at the meeting table until another meeting when movement could not be verified. The crew can also be too far away to staff both Reactor panels before time runs out. You can respond to alarms and use the panels yourself. If you see repeated stalls, pause and review the session before trying again.

The working folder is `%LOCALAPPDATA%\EHR-AI\Beta-20261201`. It belongs to this Windows user. Each run gets a new folder inside **Sessions** with its plan, pre-launch **before** backup, active process record, controller outcomes and final **terminal.json**. The controller's **cleanup.json** covers guest shutdown. Never share session folders, saved profiles, registry exports or raw game logs.

- After an interruption, quit Among Us. When you launch again, the same kit can archive a verified leftover helper automatically. To check it without launching, open **START.cmd** and choose **Recover**. It checks the session identity and archives only its own matching helper. If recovery reports a mismatch, preserve the folder. Do not replace an unknown file.
- To roll back, close both programs and use Recover if necessary. Rename **Beta-20261201** to a new archive name and keep the extracted ZIP until recovery is complete. The original game needs no plug-in removal. You can now return to your usual launcher.
- Unity preferences can change even when playing a separate copy. For an intentional profile rollback, first preserve your current files and settings. With the game closed, compare the selected run's **before/profile** with `%USERPROFILE%\AppData\LocalLow\Innersloth\Among Us`. Restore only the saves or preferences you intend to revert. **before/profile.reg** is the current user's Unity preference backup. Review before importing, as it can overwrite newer settings. **before/ehr** and **before/settings** belong to the private copy only.
- A check failure can indicate a different build, missing generated files, edited controller, unexpected plug-in, a busy local port or too little free memory. Use the precise message in the launcher. Keep the installed game unchanged and extract a fresh kit if the package was edited.

The manifest **kit.json** pins every package file. **build/candidate.json** identifies the source revision, parent build manifest and included runtime components. See **LICENSE**, **NOTICE** and **licenses** for notices. This is a privately staged beta candidate. It does not grant rights to any game, third-party assets or model weights, or authorize a public release.

## Attribution

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.
