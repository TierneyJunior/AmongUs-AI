using System;
using System.Runtime.Versioning;
using AmongUs.GameOptions;
using HarmonyLib;
using InnerNet;
using UnityEngine;
using E = global::EHR;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    // A Local lobby preference. The exact set of seats must qualify at
    // every countdown, including after a cancelled start or rematch.
    private static long quietSession, quietWarning;
    private static RoomMembers quietRoster;
    private static int quietTalk, quietVote, quietShown;
    private static uint quietHud;
    private static readonly BallotClock quietClock = new();
    private static GameObject hiddenComposer, hiddenQuickButton, hiddenQuickPreview, hiddenKeyboard;

    private void InstallQuietVote()
    {
        patches.Patch(AccessTools.Method(typeof(MeetingHud), "Update"),
            prefix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(AdvanceQuietVote))
            { priority = Priority.First, before = new[] { "com.gurge44.endlesshostroles" } });
        // The native timer is drawn after our controls' Update. Keep the
        // role clock and the visible countdown on the currently active phase.
        patches.Patch(AccessTools.Method(typeof(MeetingHud), "UpdateTimerText"),
            prefix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(QuietSeconds)),
            postfix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(UpdateQuietDisplay))
            { priority = Priority.Last, after = new[] { "com.gurge44.endlesshostroles" } });
        // Only restrict local user input. Leave receipts, chat history,
        // role notices, voting, early finishes and tallying alone.
        foreach (var name in new[] { "SendChat", "SendFreeChat", "SendQuickChat", "OpenQuickChat" })
            patches.Patch(AccessTools.Method(typeof(ChatController), name),
                prefix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(AllowMeetingInput))
                { priority = Priority.First, before = new[] { "com.gurge44.endlesshostroles" } });
    }

    private static void DisarmQuietVote()
    {
        RestoreMeetingInput();
        quietRoster = default;
        quietHud = 0;
        quietTalk = quietVote = quietShown = 0;
        quietClock.Reset();
    }

    private static void TrackQuietVote(Room room)
    {
        if (quietRoster.Count > 0 && (room.Phase == RoomPhase.Lobby ||
            room.Members != quietRoster || quietSession != room.Session)) DisarmQuietVote();
        if (quietClock.Started)
        {
            if (room.Phase == RoomPhase.Meeting) UpdateMeetingInput();
            else RestoreMeetingInput();
        }
        if (!RegularVote || quietSession == 0 || quietSession != room.Session || room.Phase != RoomPhase.Countdown ||
            quietRoster.Count != 0 || panel?.ReadyForQuiet(room) != true ||
            !BallotClock.LocalSeats(room, requests)) return;
        quietRoster = room.Members;
        events?.LogInfo($"Quiet vote armed guests={room.Occupied - 1}");
    }

    private static bool QuietGame()
    {
        if (map == null || quietSession != session || quietRoster.Count < 2) return false;
        var c = AmongUsClient.Instance;
        return c && c.AmHost && c.NetworkMode == NetworkModes.LocalGame &&
            c.GameState == InnerNetClient.GameStates.Started && c.allClients?.Count == quietRoster.Count &&
            GameManager.Instance && GameManager.Instance.LogicOptions != null &&
            E.Options.CurrentGameMode == E.CustomGameMode.Standard;
    }

    private static void ReadMeetingTimes(IGameOptions opt)
    {
        if (!QuietGame()) return;
        int talk = opt.GetInt(Int32OptionNames.DiscussionTime);
        int vote = opt.GetInt(Int32OptionNames.VotingTime);
        if (talk == quietTalk && vote == quietVote) return;
        quietTalk = talk;
        quietVote = vote;
        events?.LogInfo($"Quiet vote clock discussion={talk} vote={vote} ballot={BallotClock.Duration}");
        if (!BallotClock.Supported(talk, vote))
        {
            RestoreMeetingInput();
            quietClock.Reset();
        }
    }

    private static bool PendingGuest(MeetingHud h)
    {
        if (!PlayerControl.LocalPlayer || h.playerStates == null || !GameData.Instance) return false;
        foreach (var row in h.playerStates)
        {
            if (!row || row.AmDead || row.DidVote || row.PlayerId == PlayerControl.LocalPlayer.PlayerId ||
                E.Roles.Silencer.ForSilencer.Contains(row.PlayerId)) continue;
            var p = GameData.Instance.GetPlayerById(row.PlayerId);
            if (p && !p.Disconnected && !p.IsDead) return true;
        }
        return false;
    }

    private static void AdvanceQuietVote(MeetingHud __instance)
    {
        if (quietRoster.Count == 0 || !BallotClock.Supported(quietTalk, quietVote)) return;
        long now = Environment.TickCount64;
        try
        {
            var h = __instance;
            if (!h || !h.isActiveAndEnabled || h.NetId == 0 || !QuietGame()) return;
            int stage = (int)h.CurrentState;
            if (stage is < 1 or > 3) return;
            if (quietHud != h.NetId)
            {
                RestoreMeetingInput();
                quietHud = h.NetId;
                quietShown = 0;
                quietClock.Reset(h.NetId);
            }
            if (stage == 1) return;
            if (!quietClock.Started)
            {
                // The game resolves missing votes on the frame that runs
                // out of time. Transfer that frame to one fresh clock.
                if (!BallotClock.Due(quietTalk, quietVote, h.discussionTimer, Time.deltaTime) ||
                    !quietClock.Begin(h.NetId, stage, now, PendingGuest(h))) return;
                events?.LogInfo($"Quiet vote started at={now} remaining={BallotClock.Duration} " +
                    $"after={Math.Round(h.discussionTimer, 2)}");
            }
            // No new MeetingHud, reset of votes, replayed role hooks or
            // changes to GameOptions. Only the active ballot uses this time.
            h.discussionTimer = quietClock.VotingElapsed(quietTalk, quietVote, now);
        }
        catch (Exception ex)
        {
            DisarmQuietVote();
            Warn("quiet-clock", ex, now);
        }
    }

    // Leave history and game notices accessible. The send guard also covers
    // keyboard shortcuts and a submission on the frame the ballot starts.
    private static void HideMeetingControl(GameObject control, ref GameObject hidden)
    {
        if (!control || !control.activeSelf) return;
        hidden = control;
        control.SetActive(false);
    }

    private static void RestoreMeetingControl(ref GameObject hidden)
    {
        if (hidden is null) return;
        var original = hidden;
        hidden = null;
        try { if (original) original.SetActive(true); }
        catch (Exception ex) { Warn("quiet-restore", ex, Environment.TickCount64); }
    }

    private static void RestoreMeetingInput()
    {
        bool changed = hiddenComposer is not null;
        RestoreMeetingControl(ref hiddenComposer);
        RestoreMeetingControl(ref hiddenQuickButton);
        RestoreMeetingControl(ref hiddenQuickPreview);
        RestoreMeetingControl(ref hiddenKeyboard);
        if (changed) events?.LogInfo("Quiet vote controls restored");
    }

    private static void UpdateMeetingInput()
    {
        try
        {
            var h = MeetingHud.Instance;
            if (!h || quietClock.Phase(h.NetId, (int)h.CurrentState) != 2 || !HudManager.Instance)
            {
                RestoreMeetingInput();
                return;
            }
            var chat = HudManager.Instance.Chat;
            if (!chat || !chat.IsOpenOrOpening) return;
            if (chat.quickChatMenu && chat.quickChatMenu.IsOpen) chat.quickChatMenu.CloseImmediately();
            var field = chat.freeChatField;
            if (field && field.textArea && field.textArea.hasFocus) field.Unfocus();
            bool first = hiddenComposer is null;
            HideMeetingControl(field ? field.gameObject : null, ref hiddenComposer);
            HideMeetingControl(chat.quickChatButton ? chat.quickChatButton.gameObject : null, ref hiddenQuickButton);
            HideMeetingControl(chat.quickChatField ? chat.quickChatField.gameObject : null, ref hiddenQuickPreview);
            HideMeetingControl(chat.openKeyboardButton, ref hiddenKeyboard);
            if (first && hiddenComposer) events?.LogInfo("Quiet vote history only");
        }
        catch (Exception ex) { Warn("quiet-controls", ex, Environment.TickCount64); }
    }

    private static bool AllowMeetingInput()
    {
        if (!quietClock.Started) return true;
        long now = Environment.TickCount64;
        try
        {
            var h = MeetingHud.Instance;
            if (!h || !QuietGame() || quietClock.Phase(h.NetId, (int)h.CurrentState) != 2) return true;
            if (now >= quietWarning)
            {
                events?.LogInfo("Quiet vote blocked host chat");
                quietWarning = now + 3000;
            }
            return false;
        }
        catch (Exception ex) { Warn("quiet-input", ex, now); return true; }
    }

    private static void QuietSeconds(MeetingHud __instance, ref int __1)
    {
        if (!quietClock.Started || !__instance) return;
        if (quietClock.Phase(__instance.NetId, (int)__instance.CurrentState) == 2)
            __1 = (int)Math.Ceiling(quietClock.Remaining(Environment.TickCount64));
    }

    private static void UpdateQuietDisplay(MeetingHud __instance, int __1)
    {
        if (quietRoster.Count == 0 || !__instance) return;
        try
        {
            var h = __instance;
            int stage = (int)h.CurrentState;
            int phase = quietClock.Phase(h.NetId, stage);
            if (phase == 0 || !h.TimerText) return;
            if (phase != quietShown)
            {
                quietShown = phase;
                events?.LogInfo($"Quiet vote display phase={phase} remaining={__1}");
                if (phase == 2 && HudManager.Instance && HudManager.Instance.Chat &&
                    HudManager.Instance.Chat.IsOpenOrOpening) HudManager.Instance.Chat.ForceClosed();
            }
            if (phase == 2)
            {
                if (h.TitleText) h.TitleText.text = "<color=#FFDB65>Voting only</color>";
                h.TimerText.text = $"Chat closed   {__1}s left";
            }
            else if (stage != 1) h.TimerText.text = $"Chat closes in {__1}s";
        }
        catch (Exception ex) { Warn("quiet-display", ex, Environment.TickCount64); }
    }
}
