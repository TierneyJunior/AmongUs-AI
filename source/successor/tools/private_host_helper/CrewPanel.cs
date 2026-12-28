using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class ControlDesk
    {
        private enum Surface { None, Editor, Settings }
        private enum Page { Guests, Remove, ConfirmClear, ConfirmEnd, Models, Profiles, Debrief, Guide, Choices }
        private sealed class Row
        {
            public ToggleButtonBehaviour Widget;
            public PassiveButton Button;
            public bool Enabled;
            public Action Click;
            public string Caption;
            public Color32 Tint;
#if EHR_DROPIN
            public float Width;
            public SpriteRenderer Face;
#endif
        }
        private readonly List<Row> rows = new();
        private readonly List<TextMeshPro> labels = new();
        private GameObject sheet;
        private Surface showing;
        private Page page;
        private int count = 3, selected, joinGoal, oldBatch;
        private long messageUntil;
        private string message = "";
        private static readonly string[] PaceName = { "Calm", "Social", "Lively" };
        private static readonly string[] BrainName = { "Rules only", "Qwen 0.6B", "Qwen 4B", "Qwen Hybrid", "Built-in Qwen" };
        private bool Activity(int flag) => (LobbyActivity & flag) != 0;

        private void OpenSheet(Surface where, Transform parent, Vector3 center)
        {
            showing = where;
            sheet = new GameObject("EHR-AI");
            sheet.transform.SetParent(parent, false);
            sheet.transform.localPosition = center;
            sheet.transform.localScale = where == Surface.Editor ? Vector3.one : new Vector3(1.12f, 1.12f, 1f);
            page = Page.Guests;
            selected = 0;
            CreateRows();
            RefreshSheet();
            events?.LogInfo("Opened EHR-AI from " + where);
        }

        private void CreateRows()
        {
            var owner = menu ? menu : HudManager.Instance.GameMenu;
            if (!owner || !owner.DisableMouseMovement)
                throw new InvalidOperationException("Cannot find the game's option template");
            var template = owner.DisableMouseMovement;
            var box = template.GetComponent<BoxCollider2D>();
            var size = box ? box.size : new Vector2(2.2f, .42f);
            void Add(string name, float x, float y, float w, Action click)
            {
                var row = new Row { Click = click };
                var widget = Object.Instantiate(template, sheet.transform);
                widget.name = "EHRAI_" + name;
                widget.transform.localPosition = new(x, y, 0f);
                // Scale the native hit area and sprite together. Keep the
                // original typeface at a constant width, even on +/-.
                var scale = new Vector3(w / size.x, .425f / size.y, 1f);
                widget.transform.localScale = scale;
                var label = widget.Text;
                label.transform.localScale = new(1 / scale.x, 1 / scale.y, 1);
                label.alignment = TextAlignmentOptions.Center;
                label.enableAutoSizing = true;
                label.fontSizeMin = 1.35f;
                label.fontSizeMax = 2.25f;
                label.enableWordWrapping = false;
                label.rectTransform.sizeDelta = new(w - .10f, .38f);
                row.Widget = widget;
#if EHR_DROPIN
                row.Width = w;
#endif
                row.Button = widget.GetComponent<PassiveButton>();
                row.Button.OnClick = new();
                row.Button.OnClick.AddListener((Action)(() => Press(row)));
                rows.Add(row);
            }
            void Text(string name, float x, float y, float w, float size)
            {
                var label = Object.Instantiate(rows[0].Widget.Text, sheet.transform);
                label.name = "EHRAI_" + name;
                label.transform.localPosition = new(x, y, -.1f);
                label.transform.localScale = Vector3.one;
                label.alignment = TextAlignmentOptions.Center;
                label.enableAutoSizing = true;
                label.color = Color.white;
                label.enableWordWrapping = false;
                label.rectTransform.sizeDelta = new(w, .5f);
                label.fontSizeMin = 1.45f;
                label.fontSize = label.fontSizeMax = size;
                label.text = "";
                label.gameObject.SetActive(true);
                labels.Add(label);
            }
            Add("Minus", -2.48f, .98f, .57f, () => --count);
            Add("Plus", -.48f, .98f, .57f, () => ++count);
            Add("Max", .43f, .98f, .95f, () => count = free);
            Add("Add", 1.91f, .98f, 1.79f, () =>
            {
                joinGoal = Math.Min(14, active + count);
                Send(Command.AddRun, count);
            });
            Add("Pause", -1.88f, .44f, 1.78f, () => Send(stage == Running ? Command.Pause : Command.Resume));
            Add("Remove", 0, .44f, 1.76f, () => { page = Page.Remove; selected = 0; });
            Add("Seats", 1.88f, .44f, 1.78f, () => Send(Command.Seats, 25-capacity));
            Add("Pace", -1.42f, -.18f, 2.69f, () => Send(Command.Pace, (pace+1)%3));
            Add("Models", 1.42f, -.18f, 2.69f, () => page = Page.Models);
            Add("Walk", -1.42f, -.72f, 2.69f, () => ToggleActivity(Pose.WalkInLobby, "walk"));
            Add("Chat", 1.42f, -.72f, 2.69f, () => ToggleActivity(Pose.TalkInLobby, "chat"));
            Add("End", -1.42f, -1.68f, 2.69f, () => page = Page.ConfirmEnd);
            Add("Back", 1.42f, -1.68f, 2.69f, Back);
            for (int i = 0; i < 14; ++i)
            {
                int number = i+1;
                Add("Pick_" + number, -.0f + (i%5-2)*1.12f, .98f - (i/5)*.54f, 1.02f, () => selected = number);
            }
            Add("One", -1.42f, -.72f, 2.69f, () => { Send(Command.Remove, selected); page = Page.Guests; });
            Add("All", 1.42f, -.72f, 2.69f, () => page = Page.ConfirmClear);
            Add("Confirm", -1.42f, -.72f, 2.69f, () =>
            {
                Send(page == Page.ConfirmEnd ? Command.Stop : Command.Clear);
                page = Page.Guests;
            });
            Add("Cancel", 1.42f, -.72f, 2.69f, () => page = Page.Guests);
            Add("Previous", 0, -1.68f, 2.69f, () => page = Page.Guests);
            void Picker(string name, float y, Action<int> change)
            {
                Add(name + "Prev", -.68f, y, .47f, () => change(-1));
                Add(name, .93f, y, 2.55f, () => change(1));
                Add(name + "Next", 2.54f, y, .47f, () => change(1));
            }
            Picker("LobbyVoice", .92f, delta => ChangeVoice(Command.LobbyVoice, lobbyIndex, delta));
            Picker("MeetingVoice", .30f, delta => ChangeVoice(Command.MeetingVoice, meetingIndex, delta));
            Picker("Strategy", -.32f, ChangeBrain);
            Add("Remember", -1.42f, -1.68f, 2.69f, () => Send(Command.Remember));
            Add("Done", 1.42f, -1.68f, 2.69f, () => page = Page.Guests);
            Add("QuietVote", 0, -.86f, 5.52f, () =>
            {
                quietSession = quietSession == seenSession ? 0 : seenSession;
                events?.LogInfo("Quiet vote requested=" + (quietSession != 0));
            });
#if EHR_DROPIN
            Add("Onboard", 0, .16f, 5.52f, () => BeginLocal("builtin"));
            Add("Silent", -1.42f, -.42f, 2.69f, () => BeginLocal("silent"));
            Add("Ollama", 1.42f, -.42f, 2.69f, () => BeginLocal("ollama"));
            Add("Profiles", -1.42f, -1.68f, 2.69f, () => page = Page.Profiles);
            Add("PrevGuest", -2.46f, .91f, .59f, () => profileIndex = (profileIndex+13)%14);
            Add("NextGuest", 2.46f, .91f, .59f, () => profileIndex = (profileIndex+1)%14);
            Add("Personality", 0, .91f, 4.03f, () => crewStyles[profileIndex] = (crewStyles[profileIndex]+1)%6);
            Add("Memory", -1.42f, -.25f, 2.69f, () => keepHistory = !keepHistory);
            Add("Replay", 1.42f, -.25f, 2.69f, () => keepReplay = !keepReplay);
            Add("Defaults", -1.42f, -1.68f, 2.69f, ResetProfiles);
            Add("EndCrew", -1.88f, -1.68f, 1.78f, () => page = Page.ConfirmEnd);
            Add("Recap", 0, -1.68f, 1.76f, () => page = Page.Debrief);
            Add("Return", 1.88f, -1.68f, 1.78f, Back);
            Add("Guide", 0, -.93f, 5.52f, () => page = Page.Guide);
            Add("GuideStart", -1.42f, -1.68f, 2.69f, () => BeginLocal("builtin"));
            Add("Choices", -1.42f, -1.68f, 2.69f,
                () => page = page == Page.Debrief ? Page.Choices : Page.Debrief);
            AddOrbital(sheet.transform, -2.52f, 1.65f, .69f);
#else
            AddOrbital(sheet.transform, -2.62f, 1.56f, .48f);
#endif
            Text("Summary", .24f, 1.56f, 5.21f, 2.6f);
            Text("Count", -1.48f, .98f, 1.42f, 2.55f);
            Text("Hint", 0, -1.25f, 5.8f, 1.85f);
            Text("Description", 0, .37f, 5.8f, 2.15f);
            Text("LobbyLabel", -1.90f, .92f, 1.79f, 2.10f);
            Text("MeetingLabel", -1.90f, .30f, 1.79f, 2.10f);
            Text("StrategyLabel", -1.90f, -.32f, 1.79f, 2.10f);
#if EHR_DROPIN
            Text("Headline", 0, 1f, 5.65f, 2.45f);
            Text("Intro", 0, .635f, 5.58f, 1.84f);
            Text("Detail", 0, -.81f, 5.58f, 1.82f);
            Text("Sub", 0, -1.115f, 5.58f, 1.70f);
            Text("Note", 0, -.19f, 5.58f, 1.95f);
            Text("Note2", 0, -.57f, 5.58f, 1.95f);
            Text("Engine", -1.42f, -1.68f, 2.65f, 1.85f);
            for (int i = 7; i < labels.Count; i++) labels[i].richText = true;
            try { DressSheet(); }
            catch (Exception ex) { events?.LogWarning("Crew art unavailable: " + ex.Message); }
#endif
        }

        private void ChangeVoice(Command command, int index, int delta)
        {
            if (voices > 1 && index >= 0) Send(command, (index + voices + delta) % voices);
        }

        private void ChangeBrain(int delta)
        {
            if (brains == 1) { Send(Command.Model, 3); return; }
            int index = model;
            for (int i = 0; i < BrainName.Length; ++i)
            {
                index = (index + BrainName.Length + delta) % BrainName.Length;
                if ((brains & (1 << index)) != 0) { Send(Command.Model, index); return; }
            }
        }

        private void Press(Row row)
        {
            try
            {
                if (!sheet || !sheet.activeInHierarchy || !row.Enabled || !row.Button.isActiveAndEnabled ||
                    !Current() || showing == Surface.Editor && phase != RoomPhase.Lobby) return;
                if (HudCovered())
                {
                    // Only the sheet's Back button can fire through a blocked HUD.
                    if (showing == Surface.Settings && row == rows[12]) Back();
                    return;
                }
                RefreshSheet();
                if (!row.Enabled || !row.Button.isActiveAndEnabled) return;
                row.Click();
                if (sheet) RefreshSheet();
            }
            catch (Exception ex) { events?.LogWarning("EHR-AI menu action: " + ex); Back(); }
        }

        private void Flash(string text)
        {
            message = text;
            messageUntil = now + 3700;
        }
        private void ToggleActivity(int flag, string label)
        {
            LobbyActivity ^= flag;
            Flash("Lobby " + label + (Activity(flag) ? " enabled" : " disabled"));
            events?.LogInfo(message);
        }
        private void RefreshSheet()
        {
            if (!sheet) return;
            void Show(int i, string caption, bool enabled, Color32 tint)
            {
                var row = rows[i];
                var b = row.Widget;
                if (!enabled) tint = new Color32(65, 68, 73, 255);
                if (!row.Tint.Equals(tint) || row.Enabled != enabled)
                {
                    row.Tint = tint;
                    row.Enabled = enabled;
                    b.Background.color = tint;
                    b.Rollover?.ChangeOutColor(tint);
                    b.Text.color = enabled ? Color.white : new Color32(166, 171, 176, 255);
#if EHR_DROPIN
                    if (row.Face) Paint(row, i);
#endif
                    var collider = row.Button.GetComponent<BoxCollider2D>();
                    if (collider) collider.enabled = enabled;
                }
                if (row.Caption != caption) { row.Caption = caption; b.Text.text = caption; }
            }
            void Set(int i, string text)
            {
#if EHR_DROPIN
                if (i == 0 && dressed) text = text == "EHR-AI" ? "LOCAL CREW" : text;
#endif
                if (labels[i].text != text) labels[i].text = text;
            }
            if (HudCovered())
            {
                // The message is behind the menu. Let the host review it.
                bool settings = showing == Surface.Settings;
                for (int i = 0; i < rows.Count; i++)
                {
                    bool visible = settings && i == 12;
                    var button = rows[i].Button.gameObject;
                    if (button.activeSelf != visible) button.SetActive(visible);
                }
                if (settings) Show(12, "Back", true, Accent);
#if EHR_DROPIN
                if (dressed) Gauges(false);
#endif
                for (int i = 0; i < labels.Count; ++i)
                    Set(i, i switch
                    {
                        0 => "EHR-AI",
#if EHR_DROPIN
                        7 => "<color=#FFE198><b>Lobby message waiting</b></color>",
#endif
                        3 => settings ? "Press Back, then Return To Game." : "Close Edit with the X in the top right.",
#if EHR_DROPIN
                        11 => "Check the message in the lobby.",
                        12 => settings ? "Reopen General and choose EHR-AI." : "Then open Edit and tap the red helmet again.",
#else
                        2 => settings ? "Check the lobby message, then reopen General." : "Check the lobby message, then reopen Edit.",
#endif
                        _ => ""
                    });
                return;
            }
            if (lobby && stage == Running && oldBatch > 0 && batch == 0 && !problem && active > 0)
                Flash(EHR.SubmergedCompatibility.Loaded && Room.SubmergedStart(displayedMap, displayedMode) is bool upper
                    ? active + (upper ? " AI ready. Pick Upper Deck at the start." : " AI ready. Pick Lower Deck at the start.")
                    : active + " AI ready. Start in the lobby.");
            oldBatch = batch;
            if (free > 0 && batch == 0 && !busy) count = Math.Clamp(count, 1, free);
            bool home = Live && page == Page.Guests, removing = Live && page == Page.Remove;
            bool models = Live && page == Page.Models;
#if EHR_DROPIN
            if (dressed) Gauges(home && lobby);
            if ((page is Page.Debrief or Page.Choices) && (!Live || !lobby || debrief[0] == 0))
            {
                page = Page.Guests;
                home = Live;
            }
            if (!Live || page is Page.Debrief or Page.Choices)
            {
                Landing(Show, Set);
                return;
            }
            for (int i = 7; i < labels.Count; i++)
                Set(i, i == 13 && models && (voiceFlags & 32) == 0
                    ? "<color=#7CF4D8>" + BrainName[model] + "   /   " + ((seconds+59)/60) + " min left</color>" : "");
            bool recapReady = home && lobby && debrief[0] > 0;
#endif
            bool confirm = Live && page is Page.ConfirmClear or Page.ConfirmEnd;
            for (int i = 0; i < rows.Count; ++i)
            {
                bool visible = i switch
                {
#if EHR_DROPIN
                    11 or 12 when recapReady => false,
                    54 or 55 or 56 => recapReady,
                    >= 44 => false,
                    41 when (voiceFlags & 32) == 0 => false,
#endif
                    12 => home || !Live,
                    4 or 7 or 8 or 11 => home,
                    < 13 => home && lobby,
                    < 29 => removing,
                    29 or 30 => confirm,
                    31 => removing,
                    _ => models
                };
                var obj = rows[i].Button.gameObject;
                if (obj.activeSelf != visible) obj.SetActive(visible);
            }
            if (!home || !lobby) Set(1, "");
            if (home || removing || models) Set(3, "");
            if (!models) for (int i = 4; i < labels.Count; ++i) Set(i, "");
#if !EHR_DROPIN
            if (!Live)
            {
                Set(0, "EHR-AI");
                Set(3, stage == Stopped ? "AI session ended" : stage == Failed ? "Check the session log" :
                    stage == 4 ? "Guests leaving..." : "Connecting to Local...");
                Set(2, ended ? "Quit and relaunch with PLAY to start again." : "Waiting for a stable lobby.");
                Show(12, "Back", true, Accent);
                return;
            }
#endif
            string info = Waiting ? "Sending..." : rejected || sequence != ack ? "Room changed. Try again." :
                problem && CanManage && joinGoal > active && free > 0 ?
                    active + " AI ready. Check the count and add again." :
                problem ? "Check guest counts and room settings." :
#if EHR_DROPIN
                lobby && (batch > 0 || pending > 0) ? active + " ready   /   " + Joining + " joining   /   " + OpenSeats + " free" :
#else
                lobby && (batch > 0 || pending > 0) ? active + " ready   /   " + pending + " joining   /   " + free + " free" :
#endif
                seconds < 180 ? "Session ending soon. Finish this round." :
                !lobby ? (stage == Paused ? "AI paused. The game clock keeps running." :
                          "Change guests and models in the lobby.") :
                now < messageUntil ? message :
                free == 0 && stage == Running ? "Room full. Remove a guest to make space." :
                active == 0 ? "Choose how many AI guests to add." :
                stage == Running ? "Pause to change the model." :
                "Paused. Resume before starting.";
            if (home)
            {
                bool adding = CanManage && free > 0 && MapClients.Blocker.Length == 0;
                bool seats = CanManage && stage == Paused && occupied == 1 && mask == 0 && capacity is 10 or 15;
                string state = stage == Paused ? "Paused" : pending > 0 || batch > 0 ? "Joining" :
                    active == 0 && lobby ? "Ready" : "Running";
                string guests = batch > 0 && joinGoal > 0 ? active + "/" + joinGoal : active.ToString();
#if EHR_DROPIN
                if (dressed)
                {
                    Set(0, "<color=#7CF4D8>" + state + "</color>   /   " + guests + " AI" +
                        (lobby ? "   /   " + OpenSeats + " free" : "   /   " + ((seconds+59)/60) + " min"));
                    if (lobby && !Waiting && !busy && !rejected && sequence == ack && !problem &&
                        batch == 0 && pending == 0 && seconds >= 180 && now >= messageUntil)
                    {
                        long tip = SeatDisplay.TipIndex(now - openedAt);
                        if (tip < 0)
                            info = BrainName[model] + "    /    " + occupied + " of " + capacity + " seats    /    " + ((seconds+59)/60) + " min left";
                        else if (active == 0 || stage == Running)
                            info = LobbyTip(active == 0, tip);
                    }
                }
                else
#endif
                Set(0, "EHR-AI    " + guests + " AI    " + state + (lobby ? "    " + occupied + "/" + capacity + " players" : ""));
#if EHR_DROPIN
                if (lobby) Set(1, (Joining > 0 ? Joining : free > 0 ? count : 0).ToString());
#else
                if (lobby) Set(1, (batch > 0 ? batch : free > 0 ? count : 0).ToString());
#endif
                var pause = rows[4].Widget.transform;
                float px = lobby ? -1.88f : 0;
                if (pause.localPosition.x != px) pause.localPosition = new(px, .44f, 0);
                Set(2, lobby && MapClients.Blocker.Length != 0 ? MapClients.Blocker : info);
                Show(0, "-", adding && count > 1, Off);
                Show(1, "+", adding && count < free, Off);
                Show(2, "Max", adding, Off);
                Show(3, pending > 0 || batch > 0 ? "Joining..." : free == 0 ? "Room full" :
                    stage == Running ? "Add guests" : "Add & run", adding, On);
                Show(4, stage == Running ? "Pause" : "Resume", stage == Running || CanEdit && active > 0, Accent);
                Show(5, "Remove...", CanManage && mask > 0, Off);
                Show(6, seats ? "Set " + (25-capacity) + " seats" : "Room size", seats, Off);
                Show(7, RegularVote ? "Meetings  " + PaceName[pace] : ModeLabel(displayedMode),
                    CanEdit && RegularVote, Accent);
                Show(8, RegularVote ? "Models & voting" : "AI settings", true, Accent);
                bool walk = Activity(Pose.WalkInLobby), chat = Activity(Pose.TalkInLobby);
                Show(9, "Lobby walk  " + (walk ? "On" : "Off"), true, walk ? On : Off);
                Show(10, model == 0 ? "Chat off" : "Lobby chat  " + (chat ? "On" : "Off"), model != 0, chat ? On : Off);
#if EHR_DROPIN
                Show(54, "End crew", true, Off);
                Show(55, "Last round", true, On);
                Show(56, "Back", true, Accent);
                Show(11, "End crew", true, Off);
#else
                Show(11, "End AI session...", true, Off);
#endif
                Show(12, "Back", true, Accent);
            }
            else if (models)
            {
                bool edit = CanManage && stage == Paused;
                bool speak = model > 0 && voices > 0;
                bool saved = (voiceFlags & 1) != 0;
                bool extra = (voiceFlags & 24) != 0;
                bool quiet = quietSession > 0 && quietSession == seenSession;
                bool localOnly = occupied == active + 1;
                Set(0, RegularVote ? "Models & voting" : "AI settings");
                Set(4, "Lobby voice");
                Set(5, "Meeting voice");
                Set(6, RegularVote ? "Routes & votes" : "Local model");
                Set(2, !lobby ? "Change models and voting in the lobby." :
                       Waiting || busy ? "Updating..." :
                       rejected || problem ? "Check the lobby and local models." :
                       !RegularVote ? "Quiet vote is available in Standard." :
                       !localOnly ? "Quiet vote needs just you and AI guests." :
                       quiet ? "Up to 75s for votes. Chat stays closed." :
                       brains == 1 ? "For chat, choose End crew, then Start built-in AI." :
                       stage != Paused ? "Pause guests to change models." :
                       (voiceFlags & 2) != 0 ? "Saved voices unavailable. Check changes." :
                       saved ? "Voices saved for the next launch." :
                       extra ? "Other local models are experimental." :
                       model == 0 ? "Rules only turns off all AI chat." :
                       !speak ? "No active voice. Check Qwen 4B and memory." :
                       brains == 17 ? "Built-in Qwen runs on this PC." :
                       (voiceFlags & 4) == 0 ? "Available voices depend on your local models." :
                       "Mixed assigns Qwen or LFM to each guest.");
                void Pick(int first, string value, bool enabled)
                {
                    Show(first, "<", edit && enabled, Off);
                    Show(first+1, value, edit && enabled, Accent);
                    Show(first+2, ">", edit && enabled, Off);
                }
                Pick(32, lobbyModel, speak && voices > 1);
                Pick(35, RegularVote ? meetingModel : "Standard only", RegularVote && speak && voices > 1);
                Pick(38, BrainName[model], brains != 1);
                Show(41, saved ? "Voices saved" : "Remember voices",
                     edit && speak && (voiceFlags & 32) != 0 && !saved, On);
                Show(42, "Back", true, Accent);
                Show(43, !RegularVote ? "Quiet vote   Standard only" : quiet ? "Quiet vote   On" : "Quiet vote   Off",
                     CanManage && RegularVote && (quiet || localOnly), RegularVote && quiet ? On : Off);
            }
            else if (removing)
            {
                Set(0, "Remove a guest");
                for (int i = 0; i < 14; ++i)
                    Show(13+i, (i+1).ToString("00"), CanManage && (mask & (1 << i)) != 0, selected == i+1 ? Accent : Off);
                Show(27, selected > 0 ? "Remove EHRAI" + selected.ToString("00") : "Remove selected",
                    CanManage && selected > 0 && (mask & (1 << (selected-1))) != 0, Danger);
                Show(28, "Remove all...", CanManage && mask > 0, Off);
                Show(31, "Back", true, Accent);
                Set(2, "Only your AI guests are listed.");
            }
            else
            {
                bool stop = page == Page.ConfirmEnd;
                Set(0, stop ? "End AI session?" : "Remove all AI guests?");
                Set(2, "");
                Set(3, stop ? "All AI guests will leave this game." : "You can add them again from Edit.");
                Show(29, stop ? "End session" : "Remove all", stop || CanManage && mask > 0, Danger);
                Show(30, "Cancel", true, Accent);
            }
        }
    }
}
