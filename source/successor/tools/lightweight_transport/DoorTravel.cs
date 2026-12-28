using System.Runtime.Versioning;
using EHR.PrivateHost;
using Place = EHR.LightweightTransport.LocalSkeldRoute.Place;

namespace EHR.LightweightTransport;

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    private long doorCooldown;

    // Match the route to the actual door leaf, not every use prompt near
    // the guest. A turn before the door or a parallel path needs no press.
    internal static bool CrossesDoor(DoorPanel d, float x, float y, List<Place> path, int at)
    {
        if (!d.Valid || at < 0 || at >= path.Count) return false;
        float side = d.Horizontal ? y - d.Y : x - d.X;
        if (Math.Abs(side) < .015f || Math.Abs(side) > 1.95f) return false;
        float since = 0;
        for (int i = at; i < path.Count && i <= at + 3; ++i)
        {
            var p = path[i];
            float a = d.Horizontal ? y - d.Y : x - d.X;
            float b = d.Horizontal ? p.Y - d.Y : p.X - d.X;
            float step = MathF.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
            if (a * side > 0 && b * side <= 0)
            {
                float f = a / (a - b);
                float delta = d.Horizontal ? x + f * (p.X - x) - d.X : y + f * (p.Y - y) - d.Y;
                return since + f * step <= 3.5f && Math.Abs(delta) <= d.Half + .17f;
            }
            since += step;
            if (since > 3.5f) break;
            x = p.X;
            y = p.Y;
        }
        return false;
    }

    // Count a crossing only after the normal movement receipt verifies a
    // step through this leaf. Pressing a button does not imply it opened.
    internal static bool CrossedDoor(DoorPanel d, float startSide, float x, float y, float endX, float endY)
    {
        float a = d.Horizontal ? y - d.Y : x - d.X;
        float b = d.Horizontal ? endY - d.Y : endX - d.X;
        if (!d.Valid || startSide == 0 || a * startSide < 0 || b * startSide >= 0) return false;
        float f = a / (a - b);
        float delta = d.Horizontal ? x + f * (endX - x) - d.X : y + f * (endY - y) - d.Y;
        return Math.Abs(delta) <= d.Half + .17f;
    }

    internal static bool MustWaitAtDoor(DoorPanel door, float x, float y) =>
        Math.Abs(door.Horizontal ? door.Y - y : door.X - x) <= .6f;

    // An interrupted chase can stop the guest on the threshold as an
    // airlock shuts. The next goal can even be on this same side. In that
    // case there is no crossing segment, and marking all eight neighbours
    // as obstacles before using the panel would strand us indefinitely.
    internal static DoorPanel? PinnedAt(WalkSurface w)
    {
        if (w.Doors == null || w.Lengths != 0 || w.Axes != 0 || w.Separating != 0 ||
            w.Restricted != null || !Stopped(w)) return null;
        DoorPanel? found = null;
        float best = .46f;
        foreach (var d in w.Doors)
        {
            if (!d.Valid || d.System == 16 || !d.Ready && !d.Cycling) continue;
            float normal = Math.Abs(d.Horizontal ? w.Y - d.Y : w.X - d.X);
            float along = Math.Abs(d.Horizontal ? w.X - d.X : w.Y - d.Y);
            if (normal > best || along > d.Half + .16f) continue;
            found = d;
            best = normal;
        }
        return found;
    }

    private bool HandleDoor(Journey j, MatchView v, WalkSurface w, long now,
        ref Send? send, ref float tx, ref float ty)
    {
        DoorPanel? chosen = null;
        float best = float.MaxValue;
        if (w.Doors != null)
        foreach (var d in w.Doors)
        {
            if (!CrossesDoor(d, w.X, w.Y, j.Path, j.At)) continue;
            float gap = Math.Abs(d.X - w.X) + Math.Abs(d.Y - w.Y);
            float cost = gap + (d.Ready ? 0 : .05f);
            if (cost >= best) continue;
            best = cost;
            chosen = d;
        }
        if (chosen == null)
        {
            j.GateHeld = 0;
            return false;
        }

        return OperateDoor(j, v, w, now, chosen, ref send, ref tx, ref ty);
    }

    private bool OperateDoor(Journey j, MatchView v, WalkSurface w, long now, DoorPanel door,
        ref Send? send, ref float tx, ref float ty, bool pinned = false)
    {
        if (j.Gate != door.Passage)
        {
            j.Gate = door.Passage;
            j.GateAt = now;
            j.GateUses = 0;
            j.GateHeld = 0;
        }
        if (now - j.GateAt > (door.System == 16 ? 14500 : 18500))
        {
            EndJourney("blocked", "door-timeout");
            return true;
        }
        if (!door.Ready)
        {
            j.GateHeld = 0;
            // Keep entering the chamber while the opposite leaf cycles.
            // The unchanged live cast prevents stepping through a closed
            // door. Wait only when we are already at that door.
            if (door.Cycling) return MustWaitAtDoor(door, w.X, w.Y);
            if (now < doorCooldown) return true;
            // Approach the control from this side using ordinary cleared steps.
            // The host still checks CanUse and the live collider afterwards.
            tx = door.PanelX;
            ty = door.PanelY;
            if (door.Horizontal)
                ty = door.Y + MathF.CopySign(Math.Max(.38f, Math.Abs(ty - door.Y)), w.Y - door.Y);
            else
                tx = door.X + MathF.CopySign(Math.Max(.38f, Math.Abs(tx - door.X)), w.X - door.X);
            return false;
        }
        j.Wait = 0;
        j.WaitingAt = null;
        if (now < doorCooldown || j.GateUses >= 2) return true;
        if (j.GateHeld == 0) j.GateHeld = now;
        // Use the normal panel interaction and wait for observed clearance.
        int dwell = door.System == 16 ? (v.Field?.Map switch { 4 => 2300, 5 => 2500, _ => 1650 }) : 180;
        if (now - j.GateHeld < dwell || map.ReadMatch(slot)?.Revision != v.Revision ||
            incoming.Reader.TryPeek(out _)) return true;
        send = new(peer.SystemUse(door.System, door.Command));
        if (pinned)
        {
            // Keep the endpoint, retry budget and deadline. Plan again on
            // the fresh footprint after the door opens. A press alone
            // never counts as a crossing.
            j.Path.Clear();
            j.At = 0;
        }
        j.LastPress = door;
        j.GateSide = door.Horizontal ? w.Y - door.Y : w.X - door.X;
        j.GateUses++;
        doorCooldown = now + 1800;
        j.GateHeld = 0;
        ResultFor(j.Request.Id, "door", "sent", door.System == 16 ? "manual" : pinned ? "decon-rescue" : "decon");
        return true;
    }
}
