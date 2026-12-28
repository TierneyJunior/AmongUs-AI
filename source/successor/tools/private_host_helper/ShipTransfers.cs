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
        private static readonly List<Ladder> ladders = new();
        private static readonly List<ZiplineConsole> cables = new();

        private static void IndexTransfers(ShipStatus vessel, bool submerged)
        {
            ladders.Clear();
            cables.Clear();
            try
            {
                var steps = vessel.Ladders;
                if (steps != null && steps.Length is > 0 and <= 24)
                {
                    var unique = new HashSet<byte>();
                    foreach (var step in steps)
                    {
                        if (!step || !step.Destination || step.Destination == step) continue;
                        if (!unique.Add(step.Id)) { ladders.Clear(); break; }
                        ladders.Add(step);
                    }
                }
                // The native zipline check identifies an end by direction,
                // so a level with several cables requires its own adapter.
                var pair = vessel.GetComponentsInChildren<ZiplineConsole>(true);
                if (GameManager.Instance.LogicOptions.MapId >= 5 && pair is { Length: 2 } && pair[0] && pair[1] && pair[0].zipline &&
                    pair[0].zipline == pair[1].zipline && pair[0].atTop != pair[1].atTop &&
                    pair[0].destination == pair[1] && pair[1].destination == pair[0])
                {
                    cables.Add(pair[0]);
                    cables.Add(pair[1]);
                }
            }
            catch (Exception)
            {
                ladders.Clear();
                cables.Clear();
                events?.LogWarning("Travel endpoints unavailable for this layout");
            }
            // Lift doors are controlled by the car, not the ship's manual
            // switches. An initial survey often sees them closed on one deck.
            // Include both doorways in path search only. All actual strides
            // must still clear the live wall and player footprint checks.
            Submarine.IndexLifts(vessel, submerged, door =>
            {
                if (door && door.myCollider) MapDoor(door, door.myCollider);
            });
            if (ladders.Count + cables.Count != 0)
                events?.LogInfo($"Travel endpoints ladders={ladders.Count} zipline={cables.Count}");
        }

        private static TransferStop[] TravelOptions(PlayerControl p, Vector2 pos)
        {
            if (ladders.Count + cables.Count == 0 && !Submarine.HasLifts) return null;
            try
            {
                Vector2 shift = pos - p.GetTruePosition();
                var result = new List<TransferStop>();
                foreach (var step in ladders)
                {
                    if (!step || !step.isActiveAndEnabled || !step.Destination ||
                        !step.Destination.gameObject.activeInHierarchy) continue;
                    Vector2 a = (Vector2)step.transform.position + shift;
                    Vector2 b = (Vector2)step.Destination.transform.position + shift;
                    bool ready = false;
                    if (Vector2.Distance(a, pos) <= step.UsableDistance + .15f && !step.IsCoolingDown())
                    {
                        step.CanUse(p.Data, out var can, out var could);
                        ready = can && could;
                    }
                    var stop = new TransferStop(TransferKind.Ladder, step.Id, a.x, a.y, b.x, b.y,
                        step.UsableDistance, ready, p.MyPhysics.lastClimbLadderSid);
                    if (stop.Valid) result.Add(stop);
                }
                foreach (var end in cables)
                {
                    if (!end || !end.isActiveAndEnabled || !end.destination ||
                        !end.destination.gameObject.activeInHierarchy || !end.zipline) continue;
                    Vector2 a = (Vector2)end.transform.position + shift;
                    Vector2 b = (Vector2)end.destination.transform.position + shift;
                    bool ready = false;
                    if (Vector2.Distance(a, pos) <= end.UsableDistance + .15f && !end.IsCoolingDown())
                    {
                        end.CanUse(p.Data, out var can, out var could);
                        ready = can && could;
                    }
                    var stop = new TransferStop(TransferKind.Zipline, end.atTop ? 1 : 0, a.x, a.y, b.x, b.y,
                        end.UsableDistance, ready);
                    if (stop.Valid) result.Add(stop);
                }
                Submarine.LiftOptions(result, p, pos, shift);
                return result.Count is > 0 and <= 32 ? result.ToArray() : null;
            }
            catch (Exception) { return null; }
        }
    }
}
