#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Versioning;
using BepInEx.Unity.IL2CPP;
using Hazel;
using UnityEngine;
using E = global::EHR;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    // The Unity side of each local guest runs in this process. Share the
    // loaded map and geometry, never the host player's movement, knowledge
    // or identity. A separate guest socket still has to pass Reactor's
    // ordinary mod checks. No registrations for unimplemented modules.
    private static class MapClients
    {
        private const string Reactor = "gg.reactor.api", Level = "com.DigiWorm.LevelImposter";
        private static bool inspected;
        private static PropertyInfo? current, lobby, mapId;
        private static MapModules? modules;
        private static long nextCheck;
        internal static string Notice { get; private set; } = "";

        internal static string Blocker => Notice.Length != 0 ? Notice :
            displayedMap == 6 && E.SubmergedCompatibility.Loaded && !localBoarding
                ? "Check the installed Submerged version." :
            displayedMap == 6 && E.SubmergedCompatibility.Loaded && modules?.Submarine != true
                ? "Check that Submerged finished loading." :
            displayedMap == 7 && current != null && modules?.Level == Guid.Empty
                ? "Choose a downloaded map at the blue crate." : "";

        private static byte[] Serialize(Assembly reactor, string message, params object[] args)
        {
            const string ns = "Reactor.Networking.Messages.";
            var writer = new MessageWriter(1024);
            try
            {
                reactor.GetType(ns + "ReactorHeader", true)!.GetMethod("Write")!.Invoke(null, new object[] { writer });
                object[] parameters = new object[args.Length + 1];
                parameters[0] = writer;
                Array.Copy(args, 0, parameters, 1, args.Length);
                reactor.GetType(ns + message, true)!.GetMethod("Serialize")!.Invoke(null, parameters);
                byte[] data = writer.ToByteArray(true);
                if (data.Length is < 9 or > 512) throw new InvalidOperationException();
                return data;
            }
            finally { writer.Recycle(); }
        }

        private static void Inspect()
        {
            var plugins = IL2CPPChainloader.Instance.Plugins;
            var x = NetHelpers.XRange;
            var y = NetHelpers.YRange;
            var axes = new MapModules(0, Environment.ProcessId, Array.Empty<byte>(), Array.Empty<byte>(),
                default, default, x.min, x.max, y.min, y.max);
            if (!axes.ValidAxes)
            {
                Notice = "This map uses an unsupported position range.";
                return;
            }
            if (!axes.StockAxes)
            {
                modules = axes;
                events?.LogInfo($"Local motion axes {x.min}..{x.max} / {y.min}..{y.max}");
            }
            if (!plugins.TryGetValue(Reactor, out var loaded)) return;
            var reactor = loaded.Instance!.GetType().Assembly;
            var list = reactor.GetType("Reactor.Networking.ModList", true)!.GetProperty("Current")!;
            var mod = list.PropertyType.GetGenericArguments()[0];
            var id = mod.GetProperty("Id")!;
            var required = mod.GetProperty("IsRequiredOnAllClients")!;
            var active = new List<object>();
            bool ready = false, hasLevel = false, submarine = false;
            foreach (object item in (IEnumerable)list.GetValue(null)!)
            {
                var key = (string)id.GetValue(item)!;
                if (key == Reactor) ready = true;
                else if (key == Level && E.Modules.LevelImposterCompatibility.IsInstalled)
                {
                    var api = plugins[key].Instance!.GetType().Assembly.GetType(
                        "LevelImposter.Core.Utils.GameConfiguration", true)!;
                    current = api.GetProperty("CurrentMap") ?? throw new MissingMemberException();
                    lobby = api.GetProperty("CurrentLobbyMap") ?? throw new MissingMemberException();
                    mapId = current.PropertyType.GetProperty("id") ?? throw new MissingMemberException();
                    hasLevel = true;
                }
                else if (key == E.SubmergedCompatibility.SubmergedGuid && E.SubmergedCompatibility.Loaded)
                {
                    var loader = plugins[key].Instance!.GetType().Assembly.GetType("Submerged.Loading.AssetLoader", true)!;
                    // All local clients share these loaded assets. A mod
                    // registration alone doesn't mean the map is available.
                    submarine = loader.GetProperty("Errored")?.GetValue(null) is false &&
                        loader.GetProperty("Submerged")?.GetValue(null) is GameObject map && map;
                    events?.LogInfo($"Local Submerged assets available: {submarine}");
                }
                else
                {
                    if ((bool)required.GetValue(item)!)
                    {
                        Notice = "Another mod requires a full game client.";
                        return;
                    }
                    continue;
                }
                if (!plugins.TryGetValue(key, out var module) || module.Instance == null)
                    throw new InvalidOperationException();
                active.Add(item);
            }
            if (!ready || active.Count is < 1 or > 3 || plugins.ContainsKey(Level) != hasLevel)
                throw new InvalidOperationException();
            var installed = Array.CreateInstance(mod, active.Count);
            for (int i = 0; i < active.Count; i++) installed.SetValue(active[i], i);
            var client = Serialize(reactor, "ModdedHandshakeC2S", (object)installed);
            var server = Serialize(reactor, "ModdedHandshakeS2C", "Among Us", Application.version, 0);
            modules = axes with { Client = client, Server = server, Submarine = submarine };
            events?.LogInfo($"Local map clients registered with Reactor: {active.Count} modules");
        }

        // Read the provider's public map legend once per ship. Identify a
        // room by the actual scene instance, since IDs can be reused.
        internal static Dictionary<int, string> VisibleLegend()
        {
            var legend = new Dictionary<int, string>();
            try
            {
                if (current == null || modules == null || modules.Level == Guid.Empty ||
                    !IL2CPPChainloader.Instance.Plugins.TryGetValue(Level, out var plugin)) return legend;
                var rooms = plugin.Instance!.GetType().Assembly.GetType("LevelImposter.Builders.Util.RoomBuilder");
                if (rooms?.GetProperty("RoomDB")?.GetValue(null) is not IList list ||
                    list.Count is < 1 or > 256) return legend;
                foreach (var entry in list)
                {
                    if (entry == null) continue;
                    var type = entry.GetType();
                    if (type.GetProperty("IsUIVisible")?.GetValue(entry) is not true ||
                        type.GetProperty("ShipRoom")?.GetValue(entry) is not PlainShipRoom room || !room ||
                        Landmark.PublicSign(room.name) is not { } sign) continue;
                    legend[room.GetInstanceID()] = sign;
                }
            }
            catch (Exception)
            {
                // A different map API must still get compass landmarks.
                legend.Clear();
            }
            return legend;
        }

        private static Guid Selected(PropertyInfo? selected)
        {
            if (selected?.GetValue(null) is not { } map) return default;
            if (mapId?.GetValue(map) is string s && Guid.TryParse(s, out var value)) return value;
            throw new InvalidOperationException();
        }

        internal static int Bind(SessionMap channel, Room room)
        {
            try
            {
                if (!inspected)
                {
                    inspected = true;
                    Inspect();
                }
                if (Notice.Length != 0) return -1;
                if (modules == null) return 0;
                if (modules.Session != room.Session || room.Tick >= nextCheck &&
                        room.Phase is RoomPhase.Lobby or RoomPhase.Countdown)
                {
                    nextCheck = room.Tick + 150;
                    var level = Selected(current);
                    var deck = Selected(lobby);
                    if (modules.Session != room.Session || modules.Level != level || modules.Lobby != deck)
                        modules = modules with { Session = room.Session, Level = level, Lobby = deck };
                }
                return channel.PublishModules(modules);
            }
            catch (Exception ex)
            {
                Notice = "Check your Reactor and map mod versions.";
                events?.LogWarning("Local map client unavailable: " + ex.GetType().Name);
                return -1;
            }
        }
    }
}
