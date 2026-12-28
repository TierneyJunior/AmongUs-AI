# EHR AI 1.1 · ship and mode coverage

The test build is for a private Local Classic host on PC build 7784 with EHR 8.1.2. The host chooses the number of AI guests. EHR sets the lobby limit, team requirements, rules and selection of maps. The original 1.0 reference is Standard on The Skeld.

## Choosing a ship

Use the regular map selector, then open the red helmet in Edit or choose the lobby gear → General → EHR-AI. The host reads the ship that actually loads after countdown. Each guest receives room names and locations, its own task stations, its own prompts and observations. The planner requires a connected route across surveyed floor. Obstacles and changes in visibility are checked during the walk.

The six built-in map slots cover The Skeld, MIRA HQ, Polus, Dleks, The Airship and The Fungle. Availability depends on the game and EHR. Dleks uses discovered geometry. The four-camera viewer is specific to The Skeld.

Submerged and LevelImposter are optional. The host uses EHR's compatibility interfaces when present. Other maps can expose room colliders, task consoles and walkable ground through the ordinary ship interface. Room numbers alone never identify The Skeld. No map mod, map data or extra client handshake is bundled. Separate floors, lifts, ladders, scripted transfers, custom tasks, nonstandard servers and mechanics that require another mod on each guest may need dedicated implementation. A map that cannot start on the host needs a compatible version of that map first.

EHR 8.1.2 hides Natural Disasters on Submerged. It hides Capture the Flag, Quiz, Bed Wars and Deathrace on LevelImposter. The mod follows the host selection and leaves these restrictions intact. These integrations are experimental. An offline check of a map slot does not establish live compatibility.

The route planner can use ladders, a paired zipline, supported door panels and decontamination controls. It rechecks the guest's position after a transfer. A map using a different transit system can leave part of a route unreachable. The Submerged adapter needs the expected deck and lift interfaces on the installed version. Every action still requires the guest's own available control.

## How guests play

| EHR selection | What the controller attempts |
| --- | --- |
| Standard | Role actions, task routes, reports, repairs, discussion and votes |
| Solo PVP, Free For All | Close on visible opponents and give ground during cooldowns |
| Stop and Go | Follow the displayed movement signals while approaching tasks |
| Hot Potato | Pass the potato when holding it and move away from others when free |
| Hide and Seek | Seek visible opponents or complete assignments while avoiding contact |
| Speedrun | Finish task stages to renew the timer and watch for a newly unlocked attack |
| Capture the Flag | Approach a known enemy base, then return with the flag |
| Natural Disasters | Seek standing buildings during lightning and avoid collapsed rooms when marked |
| Room Rush | Follow the announced destination |
| King of the Zones | Move to a displayed zone and contest it |
| Quiz | Read the question and answer rooms, then walk to the chosen answer |
| The Mind Game | Use the displayed selection and the available ability |
| Bed Wars | Approach opposing beds, fight visible opponents and avoid teammates |
| Deathrace | Wait through the route preview, follow the next checkpoint, avoid wrong turns and use permitted shortcuts |
| Mingle | Compare displayed room sizes and avoid rooms that are already full |
| Snowdown | Aim at an opponent, throw, refill and use the upgrade menu |
| Doom Tag | Pursue a designated target only after identifying it in sight |

These are implementation targets. The offline checks exercise dispatch and validate observations. They cannot certify game results, every combination of settings, every map mechanic or every custom map. Special modes use local tactical logic. Quiz can use the local model for the visible question. Model-driven chat, meetings and strategic travel belong to Standard.

## Release checks

Run the map and mode simulations, source checks and cross-language tests. Install the signed-off pair from one Windows archive into an isolated game copy. Check the lobby, a real countdown, movement, objectives, return to lobby and cleanup. Record results per map and mode, with separate results for optional dependencies. Keep the original game and published release intact.

---

## Historical 1.0 release plan

Prepared before implementation from the beta.4 Cockpit lobby check. The candidate targets a private Local Classic host on Windows x64, PC build 7784, EHR 8.1.2, Standard mode on The Skeld. The host picks how many guests to add, from zero up to the remaining room capacity (14 maximum). Keep the original game and the published beta intact.

### 1. What players see

- Keep the main menu clear. Keep the orbital helmet in Edit and General, the artist credit to TierneyJunior, and a deliberate Back route to EHR. Fit both editor sizes. Never put private observations on the host display.
- Make the first click explain Local play and optional Crew preferences. Make the guest controls legible before the first join. Distinguish reserved, connected and free seats with words as well as lights. Show which chat settings are usable, why a control is locked and what to do when a session ends.
- Give setup and troubleshooting a clear path from the ZIP. Replace launcher-specific copy, offer a privacy-safe local readiness report, give exact removal instructions, preserve notices and prepare the README and web showcase with one consistent build identity.

### 2. Engineering

- Build one Windows drop-in and one matching source archive from selected committed files. Keep game files, EHR, credentials, local records and development history out of both. Include a pinned public model and redistributable engines in the Windows package only. Preserve license checks, pin the controller to the host and report the installed DLL. Ensure identical bytes from independent extractions.
- Keep the controller and model off Unity's update thread. Bind to the correct local host and prevent duplicate sessions. Bound startup and recovery, fail safely for wrong versions, missing files, low resources and lost authority. Keep shutdown under the host's control.
- Fix the observed case of a guest introducing itself as another color. Keep bluffing and public discussion free-form, use only the speaker's observations, and discard stale work. Improve route usefulness under contention, keep basic movement responsive and measure results. Do not grant extra sight or fabricate support for untested roles.
- Keep optional cloud calls, retained history, replays and spectator mode opt-in. Preserve manual guest management and a local rules-only path. No Actions, automatic downloads during play, public matchmaking or paid model calls in testing.

### 3. Offline acceptance before any game launch

Run the setup and AI regression suites, source inventory, host lifetime and simulated room checks, library and privacy checks, package corruption tests and independent reproducibility comparison. Check docs, links and bundled runtime identity. Inspect the complete release candidate before installing it in the disposable VM copy. No live trial while feature work remains.

### 4. Live acceptance after implementation

1. Verify both menu entry points, ordinary EHR tabs, room state, manual add/remove, pause and changing models in an isolated game. Keep the mod stamp visible.
2. Exercise a small Local Classic match including movement, tasks or abilities where available, discussion, ballots, result and Play Again. Record evidence from the current candidate only.
3. Repeat with a full room of 14 AI guests and one host. Observe performance, stale decisions, disconnects and return. End the session normally and verify shutdown, local evidence, and removal of only the preview files.
4. Stop a trial on wrong game identity, loss of private authority, low resources, blocked prompts or an unresponsive game. Preserve the evidence. For defects, finish the repair and offline checks before retesting. Separate old builds and partial results from acceptance of a new build.
5. Record outstanding external checks, including a second PC and platform guidance for headless guests. A VM run cannot establish those. Prepare local release materials and leave publication to a separate release decision.

### Evidence

Record revision, archive hashes, exact checks, lobby and round outcomes and remaining gaps separately. A clean rebuild proves reproducibility. It does not prove gameplay, broad compatibility, multiplayer fairness or approval by the game publisher.

### Integrated edition update requested before coding

One extraction into a working EHR copy must suffice. Carry portable Python and .NET and a pinned CPU model with its runner and licenses. No Setup.cmd, terminal, separate control panel, model pull, installer or machine-wide changes in the player's path. Validate locally on a worker and report actionable status in the helmet. Provide integrated crew styles and opt-in local history, a post-round review, a silent option and optional use of existing local Ollama. Avoid entering API keys or showing private plans in a live competitive lobby. Keep experimental paid provider and live debug windows confined to the old development tools. Check that the shipped path can play without system Python, .NET or Ollama.

### Main menu revision after the first VM lobby check

The first four guests joined and the host could remove one or end the crew. The small helmet sits high and to the right of the colored tab. Center it from the visible button bounds, including the nonuniform scale. Leave the neighboring settings and EHR tabs intact.

Use the free space beside the title screen for a flight poster with the existing orbital illustration, a short interactive first-game guide, a few subtle star glints and a clearly labeled GitHub button for TierneyJunior/AmongUs-AI. Add TierneyJunior to the top rail alongside the existing developer and version. Preserve the original GitHub, Discord and Website destinations, the game version, seasonal text and mod stamp. Hide the poster under panels, notifications and other game screens. The link must require a click. Menu artwork must never start a crew.

Build and check the revised package before reopening the VM copy. Inspect the title page, guide, external link, native menu transitions, both in-game entry points and a new session from the same room. Complete the small and full matches against the revised package.

### Crew Wanted revision after the menu comparison

The illustrated window worked, but the three polished treatments felt like web controls. Retain the approved red helmet, creator credits, project link and menu boundaries. Draw a fresh recruitment notice with uneven ink lettering, worn tape, a vent and two tear-off tabs. Use the game's own typeface for controls, with a folded state and an optional visual gag confined to the title. Carry matching ink outlines and a handwritten strip into the guest console. The artwork must leave inputs, networking and the playable area alone.

In the last full trial, the crew joined but meeting deadlines expired with the game running. Reduce duplicated context, test realistic evidence and a large ballot, and allow the built-in worker time only while observations stay valid. Count model decisions separately from fallback. Distinguish reservations from the permission to add more guests and an explicit local host exit from an unexplained group disconnect. Rebuild, verify and rehearse before another live game.

### Left menu revision after checking the offline title

The open page obscures the artwork on signed-in accounts. Start closed on all accounts. Avoid any login check or background edits. Give the left buttons hand-inked ticket faces and add a yellow EHR AI ticket just under Play. Preserve the native icons, translations, notification badges, click targets, navigation and EHR links. Fit to measured button bounds, with a conservative fallback when a layout is unfamiliar. Keep the credits on the original bar.

Let the ticket open the paper on demand. Slide it away immediately when Play takes over, while the left ticket stays on screen. Animate the paper and the vent at frame rate, separate from room polling. Disable paper clicks during travel or native dialogs. Let the player reopen the guide from the left menu. Leave account actions, the right panel's animation and the signed-in background to the game and EHR.

Verify the drawing, compile and test the full package before reopening the local VM copy. Check Play, Settings, credits, return, rapid clicks, the guide and project link. Log the number of rendered updates per transition and distinguish the offline VM observations from an unverified signed-in session.

### Public 1.0 playability pass

The baseline on a six-core Windows guest exposed three problems. The controller and model inherited the game's two-core limit, so most route suggestions arrived too late. The lobby kept announcing readiness, even in response to a question. Several players treated passing somebody as a reason to clear them. Measure each issue against the same scenarios before choosing the shipping model.

1. Give the bundled model its own modest CPU budget when the game limits its children. Respect operating system limits. Leave Unity and every pre-existing process alone. Time inference and keep all fallback decisions distinguishable from accepted model decisions.
2. Give each guest a consistent voice and a private account of its own actions, what it saw, what others said and what it wants to do. Make a question easy to answer in context. Keep the room open to anyone, including a witness or a challenged player. A model can bluff, correct itself, argue or stay quiet. No dialogue trees or automatic messages.
3. Ask for a compact, open-ended goal while the guest is moving or working. Let the next legal trip serve that goal. Treat new danger and visible evidence as reasons to reconsider. Track confirmed arrivals separately from requests, fallback trips and emergency responses. Improve turns and measure pauses during actual walks. Preserve each collision sweep, local speed and room restriction.
4. Keep the seat display accurate during joins. Check the left ticket, creator credit, settings, guide, exit and rematch. Keep player observations and chat out of diagnostics and release material. Explain limitations in ordinary language.
5. Compare the actual runners on synthetic cases, exercise private knowledge boundaries and check motion against sampled paths. Build the entire package before reopening the game. Play small and full private rooms, examine public chat, record what actually ran and verify removal. Repeat clean builds, verify the player and source downloads, then publish the supported Windows scope with checksums and beginner instructions.
