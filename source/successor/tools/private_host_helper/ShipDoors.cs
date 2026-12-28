using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using UnityEngine;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        // The route graph can cross a door with a working player control.
        // Live movement still tests the complete, unmodified physics mask.
        // No collider or other Unity component is ever modified here.
        private sealed record Handle(BoxCollider2D Leaf, Vector2 Center, bool Horizontal,
            float HalfWidth, int Channel, int Command, Vector2 Panel, float Range,
            DeconControl Decon, OpenDoorConsole Latch, bool Inside, DoorConsole Puzzle = null);
        private static readonly List<Handle> handles = new();
        private static readonly HashSet<IntPtr> panelLeaves = new();

        private static bool LeafShape(SomeKindaDoor door, out BoxCollider2D leaf, out Vector2 center,
            out bool horizontal, out float half)
        {
            leaf = door ? door.TryCast<ManualDoor>()?.myCollider ??
                door.TryCast<PlainDoor>()?.myCollider ?? door.TryCast<MushroomWallDoor>()?.wallCollider : null;
            center = default;
            horizontal = false;
            half = 0;
            if (!leaf) return false;
            var t = leaf.transform;
            center = t.TransformPoint(leaf.offset);
            Vector2 size = leaf.size;
            var dx = t.TransformVector(new Vector3(size.x, 0f, 0f));
            var dy = t.TransformVector(new Vector3(0f, size.y, 0f));
            float w = Math.Abs(dx.x) + Math.Abs(dy.x), h = Math.Abs(dx.y) + Math.Abs(dy.y);
            horizontal = w > h;
            half = Math.Max(w, h) * .5f;
            return DeckGrid.InWorld(center.x, center.y) && half is > .15f and <= 4f && Math.Min(w, h) <= 1.6f;
        }

        // Both colliders open with the same usable door. The shadow can be
        // on the survey's scenery layer even when the leaf is on another
        // layer. They remain fully active in every live movement cast.
        private static void MapDoor(SomeKindaDoor door, BoxCollider2D leaf)
        {
            panelLeaves.Add(leaf.Pointer);
            var shadow = door.TryCast<ManualDoor>()?.shadowCollider ?? door.TryCast<PlainDoor>()?.shadowCollider;
            if (shadow) panelLeaves.Add(shadow.Pointer);
            var mushroom = door.TryCast<MushroomWallDoor>();
            if (mushroom && mushroom.shadowColl) panelLeaves.Add(mushroom.shadowColl.Pointer);
            if (mushroom && mushroom.bottomColl) panelLeaves.Add(mushroom.bottomColl.Pointer);
        }

        private static void IndexDoors(ShipStatus s)
        {
            handles.Clear();
            panelLeaves.Clear();
            gateDiagnostics = 0;
            try
            {
                var controls = s.GetComponentsInChildren<DeconControl>(true);
                if (controls != null && controls.Length <= 32)
                foreach (var button in controls)
                {
                    if (!button || !button.System || !button.System.RoomArea ||
                        button.UsableDistance is not (>= .1f and <= 5f)) continue;
                    var airlock = button.System;
                    int channel = (int)airlock.TargetSystem;
                    if (channel is not (18 or 26 or 47) || !s.Systems.TryGetValue(airlock.TargetSystem, out var raw) ||
                        raw.TryCast<DeconSystem>()?.Pointer != airlock.Pointer ||
                        !LeafShape(airlock.UpperDoor, out var up, out var top, out var topH, out var topHalf) ||
                        !LeafShape(airlock.LowerDoor, out var down, out var bottom, out var bottomH, out var bottomHalf)) continue;
                    Vector2 panel = button.transform.position;
                    bool upper = Vector2.Distance(panel, top) < Vector2.Distance(panel, bottom);
                    bool inside = airlock.RoomArea.OverlapPoint(panel);
                    var leaf = upper ? up : down;
                    var center = upper ? top : bottom;
                    if (Vector2.Distance(center, panel) > 4f) continue;
                    // Keys are the game's own enter/exit controls. Verify the
                    // command vocabulary for this build before exposing them.
                    int cmd = inside ? (upper ? DeconSystem.HeadUpInsideCmd : DeconSystem.HeadDownInsideCmd) :
                        (upper ? DeconSystem.HeadDownCmd : DeconSystem.HeadUpCmd);
                    if (cmd is < 1 or > 4) continue;
                    handles.Add(new(leaf, center, upper ? topH : bottomH, upper ? topHalf : bottomHalf,
                        channel, cmd, panel, button.UsableDistance, button, null, inside));
                    MapDoor(upper ? airlock.UpperDoor : airlock.LowerDoor, leaf);
                }

                int panels = handles.Count;
                bool manual = s.Systems.TryGetValue(SystemTypes.Doors, out var doors) &&
                    doors.TryCast<DoorsSystemType>() != null && DoorsSystemType.OpenDoor == 64;
                int linked = 0, shaped = 0;
                var latches = s.GetComponentsInChildren<OpenDoorConsole>(true);
                var puzzles = s.GetComponentsInChildren<DoorConsole>(true);
                if (manual)
                {
                    void AddSwitch(OpenableDoor door, float range, Vector2 panel, OpenDoorConsole latch, DoorConsole puzzle)
                    {
                        if (!door || door.Id is < 0 or > 63 || range is not (>= .1f and <= 5f) ||
                            !DeckGrid.InWorld(panel.x, panel.y)) return;
                        ++linked;
                        if (!LeafShape(door, out var leaf, out var center, out var h, out var half)) return;
                        ++shaped;
                        if (Vector2.Distance(center, panel) > 4f) return;
                        handles.Add(new(leaf, center, h, half, 16, 64 | door.Id, panel,
                            range, null, latch, false, puzzle));
                        MapDoor(door, leaf);
                    }

                    if (latches != null && latches.Length <= 64)
                    foreach (var button in latches)
                        if (button) AddSwitch(button.myDoor, button.UsableDistance, button.transform.position, button, null);

                    // A map can supply its own console. Only the three known
                    // door puzzles have this completion contract.
                    if (puzzles != null && puzzles.Length <= 64)
                    foreach (var button in puzzles)
                    {
                        if (!button || !button.MinigamePrefab) continue;
                        var game = button.MinigamePrefab;
                        if (!game.TryCast<DoorBreakerGame>() && !game.TryCast<DoorCardSwipeGame>() &&
                            !game.TryCast<MushroomDoorSabotageMinigame>()) continue;
                        AddSwitch(button.MyDoor, button.UsableDistance, button.transform.position, null, button);
                    }
                }
                events?.LogInfo($"Local door controls airlock={panels} manual={handles.Count-panels} colliders={panelLeaves.Count}" +
                    $" switches={latches?.Length ?? 0}+{puzzles?.Length ?? 0}/{linked}/{shaped} supported={manual}");
            }
            catch (Exception e)
            {
                handles.Clear();
                panelLeaves.Clear();
                events?.LogWarning("Door survey unavailable " + e.GetType().Name);
            }
        }

        private readonly long[] closedAt = new long[6];
        private long seenGateRound;

        private void CheckOpenDoors(Vector2 feet, PlayerControl p, bool inMotion,
            ref int axes, ref int lengths, ref int separating, ref int approach, ref float free)
        {
            if (handles.Count == 0) return;
            if (seenGateRound != layoutRound)
            {
                Array.Clear(closedAt, 0, closedAt.Length);
                seenGateRound = layoutRound;
            }
            long now = Environment.TickCount64;
            foreach (var h in handles)
            {
                // Both buttons at a leaf share its collider. Inspect it only
                // once for this guest and only within local interaction range.
                if (h.Channel == 16 || h.Inside || h.Command is not (1 or 2) ||
                    (feet - h.Center).sqrMagnitude > 12.25f || !h.Leaf || !h.Leaf.enabled ||
                    !h.Leaf.gameObject.activeInHierarchy) continue;
                int key = (h.Channel == 18 ? 0 : h.Channel == 26 ? 2 : 4) + h.Command - 1;
                if (!h.Leaf.isTrigger) { closedAt[key] = now; continue; }
                float side = h.Horizontal ? feet.y - h.Center.y : feet.x - h.Center.x;
                float along = h.Horizontal ? feet.x - h.Center.x : feet.y - h.Center.y;
                float gap = Math.Abs(side);
                if (Math.Abs(along) > h.HalfWidth + .55f || gap > 1.8f ||
                    !h.Decon || !h.Decon.System || !DoorPanel.Late(gap, p.MyPhysics.TrueSpeed,
                    h.Decon.System.DoorOpenTime, closedAt[key] == 0 ? -1 : now - closedAt[key], inMotion))
                    continue;
                int axis = (h.Horizontal ? 2 : 0) + (side < 0 ? 1 : 0);
                DoorPanel.Limit(axis, gap, ref axes, ref lengths, ref separating, ref approach, ref free);
            }
        }

        private (int Channel, int Command, int State, bool Trigger, bool Enabled) lastGate;
        private static int gateDiagnostics;

        private DoorPanel[] DoorPrompts(PlayerControl p, Vector2 pos)
        {
            if (handles.Count == 0 || !p.CanMove || p.Data.IsDead || p.inVent) return null;
            Vector2 feet = p.GetTruePosition();
            var shift = pos - feet;
            List<DoorPanel> near = null;
            foreach (var h in handles)
            {
                if ((feet - h.Center).sqrMagnitude > 12.25f || !h.Leaf) continue;
                bool cycle = false, ready = false;
                if (h.Decon && h.Decon.System && h.Decon.System.RoomArea)
                {
                    var chamber = h.Decon.System.RoomArea;
                    if (h.Inside != chamber.OverlapPoint(feet)) continue;
                    if (!h.Inside)
                    {
                        var middle = chamber.bounds.center;
                        if (!(h.Horizontal
                            ? DoorPanel.FacesEntry(feet.y, h.Center.y, middle.y)
                            : DoorPanel.FacesEntry(feet.x, h.Center.x, middle.x))) continue;
                    }
                    if (gateDiagnostics < 48)
                    {
                        var state = (h.Channel, h.Command, (int)h.Decon.System.CurState,
                            h.Leaf.isTrigger, h.Leaf.enabled && h.Leaf.gameObject.activeInHierarchy);
                        if (state != lastGate)
                        {
                            lastGate = state;
                            ++gateDiagnostics;
                            events?.LogInfo($"Airlock slot={index+1} system={h.Channel} panel={h.Command} state={h.Decon.System.CurState} trigger={state.Item4} active={state.Item5}");
                        }
                    }
                    if (!h.Leaf.enabled || h.Leaf.isTrigger || !h.Leaf.gameObject.activeInHierarchy) continue;
                    cycle = h.Decon.System.CurState != DeconSystem.States.Idle;
                    if (!cycle && h.Decon.isActiveAndEnabled && Vector2.Distance(feet, h.Panel) <= h.Range)
                    {
                        h.Decon.CanUse(p.Data, out var can, out var could);
                        ready = can && could;
                    }
                }
                else if (h.Latch && h.Latch.myDoor && !h.Latch.myDoor.IsOpen &&
                    h.Command == (64 | h.Latch.myDoor.Id) &&
                    h.Leaf.enabled && !h.Leaf.isTrigger && h.Leaf.gameObject.activeInHierarchy)
                {
                    if (h.Latch.isActiveAndEnabled && Vector2.Distance(feet, h.Panel) <= h.Range)
                    {
                        h.Latch.CanUse(p.Data, out var can, out var could);
                        ready = can && could;
                    }
                }
                else if (h.Puzzle && h.Puzzle.MyDoor && !h.Puzzle.MyDoor.IsOpen &&
                    h.Command == (64 | h.Puzzle.MyDoor.Id) && h.Leaf.enabled && !h.Leaf.isTrigger &&
                    h.Leaf.gameObject.activeInHierarchy)
                {
                    if (h.Puzzle.isActiveAndEnabled && Vector2.Distance(feet, h.Panel) <= h.Range)
                    {
                        h.Puzzle.CanUse(p.Data, out var can, out var could);
                        ready = can && could;
                    }
                }
                else continue;
                Vector2 center = h.Center + shift, panel = h.Panel + shift;
                near ??= new List<DoorPanel>(2);
                near.Add(new(h.Channel, h.Command, center.x, center.y, h.Horizontal, h.HalfWidth,
                    panel.x, panel.y, ready, cycle));
                if (near.Count >= 8) break;
            }
            return near?.ToArray();
        }
    }
}
