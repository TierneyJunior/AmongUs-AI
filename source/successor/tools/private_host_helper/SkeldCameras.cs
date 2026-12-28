using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Versioning;
using UnityEngine;
using E = global::EHR;
using Host = global::EHR.Main;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        private static IntPtr cameraShip;
        private static long cameraRound;
        private static SystemConsole desk;
        private static Lens[] lenses;
        private static string[] corridors;
        private static List<byte> deviceBlocks;
        private static bool cameraWarning, cameraEligible;

        private static void IndexCameras(ShipStatus ship)
        {
            if (cameraShip == ship.Pointer && cameraRound == round) return;
            cameraShip = ship.Pointer;
            cameraRound = round;
            desk = null;
            lenses = null;
            cameraWarning = cameraEligible = false;
            deviceBlocks = null;
            var panels = UnityEngine.Object.FindObjectsOfType<SystemConsole>();
            foreach (var c in panels)
                if (c && c.name == "SurvConsole" && c.MinigamePrefab &&
                    c.MinigamePrefab.TryCast<SurveillanceMinigame>() != null)
                {
                    if (desk) { desk = null; return; }
                    desk = c;
                }
            // EHR can simulate a broken Comms panel just for this recipient.
            // Read its own eligibility only. Never include the list in a view.
            deviceBlocks = typeof(Host).Assembly.GetType("EHR.DisableDevice")?
                .GetField("DesyncComms", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as List<byte>;
            var cams = ship.AllCameras;
            events?.LogInfo($"Skeld monitor: console {(bool)desk}, feeds {cams?.Length ?? 0}, " +
                $"device filter {deviceBlocks != null}, controls {SecurityCameraSystemType.IncrementOp}/{SecurityCameraSystemType.DecrementOp}");
            if (!desk || cams == null || cams.Length != 4 || deviceBlocks == null) return;
            var views = new Lens[4];
            var names = new string[4];
            var distinct = new HashSet<string>();
            for (int i = 0; i < views.Length; i++)
            {
                var cam = cams[i];
                if (!cam || !cam.gameObject.activeInHierarchy) return;
                var center = cam.transform.position + cam.Offset;
                views[i] = new Lens(center.x, center.y, cam.CamSize, cam.CamAspect);
                names[i] = center.x < -12 ? "Reactor junction" : center.x < -4 ? "MedBay corridor" :
                           center.x < 5 ? "Admin corridor" : "Navigation junction";
                events?.LogInfo(FormattableString.Invariant($"Skeld camera {i}: {center.x:F2},{center.y:F2}, size {cam.CamSize:F2}, aspect {cam.CamAspect:F2}"));
                if (!views[i].Contains(center.x, center.y) || !distinct.Add(names[i])) return;
            }
            corridors = names;
            lenses = views;
        }

        private CameraImage[] WatchCameras(PlayerControl owner)
        {
            var suits = new List<int>[4];
            var bodies = new List<int>[4];
            for (int i = 0; i < 4; i++) { suits[i] = new List<int>(); bodies[i] = new List<int>(); }
            bool InFrame(int i, Vector2 where)
            {
                var cam = lenses[i];
                return cam.Contains(where.x, where.y) &&
                    Line(new Vector2(cam.X, cam.Y), where, Constants.ShadowMask);
            }
            if (!E.Camouflage.IsCamouflage)
            {
                foreach (var q in Host.AllPlayerControlsToList)
                {
                    if (!q || q == owner || !q.Data || q.Data.Disconnected || q.Data.IsDead ||
                        !q.Visible || q.inVent || q.walkingToVent || !q.Collider || !q.Collider.enabled ||
                        !q.gameObject.activeInHierarchy || q.shouldAppearInvisible || Host.Invisible.Contains(q.PlayerId) ||
                        q.CurrentOutfitType != PlayerOutfitType.Default || q.CurrentOutfit == null ||
                        q.Data.DefaultOutfit == null || q.CurrentOutfit.ColorId != q.Data.DefaultOutfit.ColorId ||
                        q.CurrentOutfit.ColorId is < 0 or >= 18 ||
                        (Host.CheckShapeshift.TryGetValue(q.PlayerId, out bool changed) && changed)) continue;
                    Vector2 there = q.transform.position;
                    for (int i = 0; i < 4; i++)
                        if (InFrame(i, there) && InFrame(i, q.GetTruePosition())) suits[i].Add(q.CurrentOutfit.ColorId);
                }
            }
            // Remains refreshes this collection once per scene sample interval.
            if (bodiesInScene != null && GameData.Instance)
                foreach (var b in bodiesInScene)
                {
                    if (!b || b.Reported || !b.isActiveAndEnabled || b.ParentId >= 15) continue;
                    for (int i = 0; i < 4; i++)
                    {
                        if (!InFrame(i, b.TruePosition)) continue;
                        var data = GameData.Instance.GetPlayerById(b.ParentId);
                        if (data) bodies[i].Add(RenderedBodyColor(data));
                    }
                }
            var result = new CameraImage[4];
            for (int i = 0; i < 4; i++)
            {
                // Sort by appearance to avoid encoding internal player order.
                suits[i].Sort();
                bodies[i].Sort();
                result[i] = new CameraImage(corridors[i], suits[i].ToArray(), bodies[i].ToArray());
            }
            return result;
        }

        private CameraConsole Cameras(PlayerControl p, Vector2 feet, Vector2 shift, bool blind,
            RoleSignals signals, WalkSurface walk)
        {
            bool watching = false;
            byte release = 0;
            try
            {
                var ship = ShipStatus.Instance;
                if (!ship || field?.Skeld != true || Host.NormalOptions.MapId != 0 ||
                    !ship.Systems.TryGetValue(SystemTypes.Security, out var raw) ||
                    raw?.TryCast<SecurityCameraSystemType>() is not { } system || system.PlayersUsing == null) return null;
                watching = system.PlayersUsing.Contains(p.PlayerId);
                release = SecurityCameraSystemType.DecrementOp;
                IndexCameras(ship);
                if (SecurityCameraSystemType.IncrementOp != 1 || release != 2) return null;
                if (!desk || lenses == null || !desk.isActiveAndEnabled || !desk.gameObject.activeInHierarchy ||
                    desk.FreeplayOnly || desk.UsableDistance is < .25f or > 3f ||
                    !desk.GetComponent<Collider2D>() || !desk.GetComponent<Collider2D>().enabled ||
                    E.Options.DisableSkeldCamera.GetBool() || E.Utils.IsActive(SystemTypes.Comms) ||
                    E.Camouflage.IsCamouflage || deviceBlocks.Contains(p.PlayerId) ||
                    p.inVent || p.Data.IsDead || blind || signals.Blocked || signals.Hold || signals.Restricted == 11)
                    return new CameraConsole(null, watching, release, null);
                if (!cameraEligible)
                {
                    cameraEligible = true;
                    events?.LogInfo("Skeld monitor available for permitted guests");
                }
                Vector2 there = desk.transform.position;
                float range = Math.Min(1.8f, desk.UsableDistance);
                bool close = Vector2.Distance(feet, there) <= range &&
                    (!desk.onlyFromBelow || feet.y <= there.y) && Line(feet, there, Constants.ShipAndObjectsMask);
                var panel = new Station(11, 11, there.x + shift.x, there.y + shift.y, range, desk.onlyFromBelow, close);
                bool read = close && watching && walk is { Stable: >= 6, DurationMs: >= 150, Queue: 0 or 1 };
                return new CameraConsole(panel, watching, release, read ? WatchCameras(p) : null);
            }
            catch (Exception e)
            {
                if (!cameraWarning) events?.LogWarning("Skeld monitor unavailable: " + e.GetType().Name);
                cameraWarning = true;
                return watching ? new CameraConsole(null, true, release, null) : null;
            }
        }
    }
}
