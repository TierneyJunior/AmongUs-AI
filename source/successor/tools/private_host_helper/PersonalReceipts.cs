using System;
using System.Runtime.Versioning;
using AmongUs.GameOptions;
using HarmonyLib;
using UnityEngine;
using E = global::EHR;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    // The player's own accepted button cycles Frost Gaze / Encourage.
    // EHR cancels the vanilla invisibility, so its animation is not an
    // acknowledgement. Count the guest's own accepted activations only.
    private static void SpellSwitched(E.Roles.Empress __instance, PlayerControl __0, bool __runOriginal)
    {
        if (!__runOriginal || map == null || !__0) return;
        try
        {
            foreach (var slot in slots)
                if (slot.Matches(__0))
                {
                    if (!ReferenceEquals(slot.spellOwner, __instance))
                    {
                        slot.spellOwner = __instance;
                        slot.spellSwitches = 0;
                    }
                    ++slot.spellSwitches;
                    slot.InvalidateDisplay();
                }
        }
        catch (Exception ex) { Warn("own-spell-input", ex, Environment.TickCount64); }
    }

    private static void Spoken(PlayerControl __0, string __1)
    {
        if (map == null || !__0) return;
        bool lobby = lastLocal.Phase == RoomPhase.Lobby && lastLocal.Ship == 0 && !MeetingHud.Instance;
        if (!lobby && !MeetingHud.Instance) return;
        try
        {
            foreach (var slot in slots)
                if (slot.Matches(__0))
                {
                    if (lobby)
                    {
                        slot.lobbyTag = Pose.LineTag(__1);
                        ++slot.lobbySerial;
                        continue;
                    }
                    slot.speechMark = UseState.Mark(__1);
                    ++slot.speechSeen;
                }
        }
        catch (Exception ex) { Warn("public-speech", ex, Environment.TickCount64); }
    }

    private static void Murdered(PlayerControl __instance, PlayerControl __0)
    {
        if (map == null || !__instance || !__0 || __instance.Pointer == __0.Pointer) return;
        try
        {
            if (!__0.Data || !__0.Data.IsDead) return;
            foreach (var slot in slots)
                if (slot.Matches(__instance))
                {
                    ++slot.killsSeen;
                    slot.killed = __0.NetId;
                }
        }
        catch (Exception ex) { Warn("own-result", ex, Environment.TickCount64); }
    }

    private sealed partial class Slot
    {
        public E.Roles.Empress spellOwner;
        public int spellSwitches;
        public void InvalidateDisplay() => lastHud = null;

        // The second click is a conditional part of one deliberate action. The
        // planner cannot inspect this server-side safety interlock or rearm it.
        private static readonly System.Reflection.FieldInfo first = AccessTools.Field(
            typeof(E.Main).Assembly.GetType("EHR.DoubleTrigger"), "FirstTriggerTarget");
        private static readonly System.Reflection.FieldInfo timer = AccessTools.Field(
            typeof(E.Main).Assembly.GetType("EHR.DoubleTrigger"), "FirstTriggerTimer");
        private static int ArmedTarget(byte player)
        {
            if (timer?.GetValue(null) is System.Collections.Generic.Dictionary<byte, float> times &&
                times.TryGetValue(player, out float left) && left > .35f &&
                first?.GetValue(null) is System.Collections.Generic.Dictionary<byte, byte> selected &&
                selected.TryGetValue(player, out byte target)) return target;
            return -1;
        }
        public long speechSeen, killsSeen;
        public string speechMark = "";
        public uint killed;
        private UseState ReadUse(PlayerControl player, OwnPowers powers, RoleSignals signals)
        {
            var systems = ShipStatus.Instance.Systems;
            ushort next = VentilationSystem.OP_ID_START;
            if (systems.TryGetValue(SystemTypes.Ventilation, out var r) &&
                r.TryCast<VentilationSystem>() is { } ventilation &&
                ventilation.SeqBuffers != null && ventilation.SeqBuffers.TryGetValue(player.PlayerId, out var seq))
                next = unchecked((ushort)(seq.LastSid + 1));
            var pet = powers.Pet ? player.GetPet() : null;
            Vector2 petPosition = pet ? pet.transform.position : Vector2.zero;
            int types = 0, hand = -1;
            if (powers.Sabotage)
                foreach (var alarm in new[] { SystemTypes.LifeSupp, SystemTypes.Comms, SystemTypes.Electrical, SystemTypes.Reactor })
                    if (E.SabotageSystemTypeUpdateSystemPatch.CheckDisabledSabotage(alarm)) types |= 1 << (int)alarm;
            if (systems.TryGetValue(SystemTypes.Reactor, out var re) &&
                re.TryCast<ReactorSystemType>() is { } reactor && reactor.IsActive && reactor.UserConsolePairs != null)
                foreach (var entry in reactor.UserConsolePairs)
                    if (entry.Item1 == player.PlayerId) hand = entry.Item2;
            return new UseState(next, MedScanSystem.Request, MedScanSystem.Release, player.scannerCount,
                pet && !player.petting, petPosition.x, petPosition.y, speechSeen, killsSeen, killed, types,
                GameOptionsManager.Instance.CurrentGameOptions.GetBool(BoolOptionNames.VisualTasks) ? 1 : 0, hand,
                Access.Judge(player), Access.MeetingShift(player), signals, ArmedTarget(player.PlayerId), speechMark);
        }
    }
}
