using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using AmongUs.GameOptions;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private static long lastChoice;
    private static IGameOptions[] changedOptions;
    private static int originalSeats, chosenSeats;

    // EHR installs an individual copy in LogicOptions and CurrentGameOptions
    // during play. After Play Again the original host options can be distinct.
    // Keep each object in place. Never replace a settings object with a copy
    // from a previous round (or copy the host's personal role settings).
    private static IGameOptions[] LobbyOptions(GameOptionsManager manager)
    {
        var current = manager.CurrentGameOptions;
        var host = manager.GameHostOptions;
        var applied = GameManager.Instance.LogicOptions.currentGameOptions;
        if (current == null || host == null || applied == null ||
            manager.currentNormalGameOptions?.Pointer != current.Pointer) return null;
        var options = new List<IGameOptions>(3);
        foreach (var opt in new[] { current, host, applied })
        {
            if (opt.GameMode != GameModes.Normal || opt.MapId != current.MapId) return null;
            if (!options.Exists(x => x.Pointer == opt.Pointer)) options.Add(opt);
        }
        return options.ToArray();
    }

    // Only called on the game thread after the Local mode, version, map and
    // exact member checks. No admission hook, save, network RPC or start.
    private static Room HandleSeatChoice(Room room)
    {
        var choice = map.Choice();
        if (choice.Tick <= lastChoice) return room;
        lastChoice = choice.Tick;
        int actual = 0;
        try
        {
            if (!choice.Applies(room, Environment.TickCount64)) return room;
            foreach (var registration in requests)
                if (registration.Valid(room, room.Tick)) return room;
            var manager = GameOptionsManager.Instance;
            var logic = GameManager.Instance.LogicOptions;
            var options = LobbyOptions(manager);
            if (options == null || logic.MaxPlayers != choice.From ||
                Array.Exists(options, o => o.MaxPlayers != choice.From))
            {
                events?.LogWarning("Private room size unchanged. Local game options disagree.");
                return room;
            }

            bool applied = false;
            try
            {
                foreach (var opt in options) opt.SetInt(Int32OptionNames.MaxPlayers, choice.To);
                applied = logic.MaxPlayers == choice.To && manager.CurrentGameOptions.MaxPlayers == choice.To &&
                    manager.GameHostOptions.MaxPlayers == choice.To &&
                    Array.TrueForAll(options, o => o.MaxPlayers == choice.To);
            }
            finally
            {
                if (!applied) RestoreValues(options, choice.To, choice.From);
            }
            if (!applied) return default;
            if (changedOptions == null || chosenSeats != choice.From ||
                !Array.Exists(options, o => Array.Exists(changedOptions, x => x.Pointer == o.Pointer)))
                originalSeats = choice.From;
            changedOptions = originalSeats == choice.To ? null : options;
            chosenSeats = actual = choice.To;
            events?.LogInfo("Confirmed private room size " + actual + " across " + options.Length + " option set(s).");
            return room with { Capacity = actual };
        }
        finally { map.Answer(new SeatReceipt(choice.Tick, actual)); }
    }

    private static void RestoreValues(IGameOptions[] options, int expected, int original)
    {
        foreach (var opt in options)
        {
            try
            {
                if (opt.MaxPlayers == expected) opt.SetInt(Int32OptionNames.MaxPlayers, original);
            }
            catch (Exception ex) { Warn("seat-rollback", ex, Environment.TickCount64); }
        }
    }

    private static void RestoreLobbySeats()
    {
        var previous = changedOptions;
        changedOptions = null;
        if (previous == null) return;
        try
        {
            // Never undo another owner's later change or touch a new room.
            var manager = GameOptionsManager.Instance;
            if (manager == null) return;
            var active = Array.FindAll(previous, o => manager.CurrentGameOptions?.Pointer == o.Pointer ||
                manager.GameHostOptions?.Pointer == o.Pointer);
            RestoreValues(active, chosenSeats, originalSeats);
        }
        catch (Exception ex) { Warn("seats", ex, Environment.TickCount64); }
    }
}
