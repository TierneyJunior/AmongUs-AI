using System;
using System.Runtime.Versioning;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        // Independently sweep the actual feet. A narrow table edge or a corner
        // may allow one tenth even if it does not allow a full stride.
        private static RoomLimit RestrictedArea(int forbidden)
        {
            if (forbidden == 0) return null;
            foreach (var room in ShipStatus.Instance.AllRooms)
            {
                if (!room || (int)room.RoomId != forbidden || !room.roomArea) continue;
                // Use the current ship's boundaries, never another actor's room.
                // Leave a margin where EHR checks contact with a room collider.
                var bounds = room.roomArea.bounds;
                float margin = forbidden is 2 or 7 or 8 or 10 ? .34f : .06f;
                return new RoomLimit(bounds.min.x - margin, bounds.max.x + margin,
                    bounds.min.y - margin, bounds.max.y + margin);
            }
            return null;
        }

        private Il2CppReferenceArray<Collider2D> turns;

        // Clearance of a disk around these actual feet, including the body's
        // radius. If a queued corner and its exit fit inside the disk, so does
        // the interpolation between them. Never infer a diagonal from two rays.
        private float TurnSpace(Collider2D body, Vector2 center, float radius, ContactFilter2D filter,
            Vector2 pos, RoomLimit avoid)
        {
            turns ??= new Il2CppReferenceArray<Collider2D>(16);
            float free = MotionSample.MaxRadius;
            const float padding = .035f;
            int count = Physics2D.OverlapCircle(center, free + radius + padding, filter, turns);
            if (count < 0 || count >= turns.Length) return 0;
            for (int i = 0; i < count; ++i)
            {
                var other = turns[i];
                if (!other) return 0;
                if (other.Pointer == body.Pointer) continue;
                var d = Vector2.Distance(center, other.ClosestPoint(center)) - radius - padding;
                if (!(d > 0)) return 0;
                free = Math.Min(free, d);
            }
            if (avoid != null)
            {
                var nearest = new Vector2(Math.Clamp(pos.x, avoid.Left, avoid.Right),
                    Math.Clamp(pos.y, avoid.Bottom, avoid.Top));
                free = Math.Min(free, Math.Max(0, Vector2.Distance(nearest, pos) - padding));
            }
            return free;
        }

        private ContactFilter2D WalkFilter(Collider2D shape)
        {
            if (layer != shape.gameObject.layer)
            {
                layer = shape.gameObject.layer;
                physical = 0;
                for (int i = 0; i < 32; ++i)
                    if (!Physics2D.GetIgnoreLayerCollision(layer, i)) physical |= 1 << i;
            }
            int scenery = (Constants.ShipAndObjectsMask | Constants.ShipAndAllObjectsMask) &
                ~(Constants.PlayersOnlyMask | Constants.LivingPlayersOnlyMask);
            var filter = new ContactFilter2D();
            filter.SetLayerMask(physical | scenery);
            filter.useTriggers = false;
            return filter;
        }

        private static int panelDiagnostics;

        // The usable edge of a recessed download can be narrower than one
        // grid step. Only issue an endpoint for a fresh, unobstructed sweep
        // of this player's real collider. Recheck contact at the endpoint.
        private bool PanelSweep(PlayerControl p, Vector2 delta)
        {
            var shape = p.Collider.TryCast<CircleCollider2D>();
            if (!shape || !shape.enabled || !shape.gameObject.activeInHierarchy ||
                Constants.ShipAndObjectsMask == 0 || Constants.ShipAndAllObjectsMask == 0 ||
                !(delta.magnitude is >= .005f and <= .2f)) return false;
            var scale = shape.transform.lossyScale;
            float radius = shape.radius * Math.Max(Math.Abs(scale.x), Math.Abs(scale.y));
            Vector2 origin = shape.transform.TransformPoint(shape.offset);
            if (!(radius > 0 && radius < 1 && Vector2.Distance(origin, p.NetTransform.body.position) < 1))
                return false;
            var filter = WalkFilter(shape);
            // The endpoint is already on the wire grid. Intermediate
            // samples round by at most sqrt(2) * 50 / 65535 = .00108.
            float buffer = radius + .00125f;
            // Bound local diagnostics. No actor, role, task or position
            // leaves the process when a narrow approach is rejected.
            bool Blocked(string test, Collider2D other)
            {
                if (panelDiagnostics < 2 && other)
                {
                    ++panelDiagnostics;
                    var end = origin + delta;
                    float gap = Vector2.Distance(end, other.ClosestPoint(end)) - buffer;
                    events?.LogInfo($"Local panel contact {test} margin={gap:F5} radius={radius:F5}");
                }
                return false;
            }
            hits ??= new Il2CppStructArray<RaycastHit2D>(16);
            int count = Physics2D.CircleCast(origin, buffer, delta.normalized, filter, hits, delta.magnitude);
            if (count < 0 || count >= hits.Length) return false;
            for (int i = 0; i < count; ++i)
                if (!hits[i].collider || hits[i].collider.Pointer != shape.Pointer)
                    return Blocked("sweep", hits[i].collider);
            turns ??= new Il2CppReferenceArray<Collider2D>(16);
            count = Physics2D.OverlapCircle(origin + delta, buffer, filter, turns);
            if (count < 0 || count >= turns.Length) return false;
            for (int i = 0; i < count; ++i)
                if (!turns[i] || turns[i].Pointer != shape.Pointer)
                    return Blocked("endpoint", turns[i]);
            return true;
        }

        private int ClearPath(PlayerControl p, out int lengths, out int separating, RoomLimit avoid,
            bool turning, out float free, out int approach)
        {
            lengths = separating = approach = 0;
            free = 0;
            var shape = p.Collider.TryCast<CircleCollider2D>();
            if (!shape || !shape.enabled || !shape.gameObject.activeInHierarchy ||
                Constants.ShipAndObjectsMask == 0 || Constants.ShipAndAllObjectsMask == 0) return 0;
            var scale = shape.transform.lossyScale;
            float radius = shape.radius * Math.Max(Math.Abs(scale.x), Math.Abs(scale.y));
            Vector2 origin = shape.transform.TransformPoint(shape.offset);
            if (!(radius > 0 && radius < 1 && Vector2.Distance(origin, p.NetTransform.body.position) < 1))
                return 0;
            var filter = WalkFilter(shape);
            if (turning) free = TurnSpace(shape, origin, radius, filter, p.NetTransform.body.position, avoid);
            hits ??= new Il2CppStructArray<RaycastHit2D>(16);
            int mask = 0;
            for (int i = 0; i < 4; ++i)
            {
                var dir = i == 0 ? Vector2.left : i == 1 ? Vector2.right : i == 2 ? Vector2.down : Vector2.up;
                int hundredths = ReachHundredths(shape, origin, radius, dir, filter, out bool leaving);
                int n = hundredths / 10;
                // Keep the same cast and both safety margins. Only a settled,
                // unrestricted, contact-free approach may use a partial step.
                if (!turning && avoid == null && !leaving && hundredths is >= 2 and <= 9)
                    approach |= hundredths << (4 * i);
                // If the new restriction includes the spawn point, allow
                // leaving during the grace period. Block entry along every leg.
                if (avoid != null)
                {
                    var pos = p.NetTransform.body.position;
                    if (!avoid.Within(pos.x, pos.y))
                        for (int j = 1; j <= n; ++j)
                        {
                            var end = pos + dir * (.1f * j);
                            if (avoid.Within(end.x, end.y)) { n = j - 1; break; }
                        }
                }
                if (n == 0) continue;
                if (leaving) separating |= 1 << i;
                if (n >= 3) mask |= 1 << i;
                lengths |= n << (4 * i);
            }
            CheckOpenDoors(origin, p, turning, ref mask, ref lengths, ref separating, ref approach, ref free);
            return mask;
        }

        private int ReachHundredths(Collider2D body, Vector2 origin, float radius, Vector2 dir,
            ContactFilter2D filter, out bool leaving)
        {
            leaving = false;
            const float padding = .012f, initial = .06f;
            int limit = WalkSurface.MaxTenths * 10;
            for (int pass = 0; pass < 2; ++pass)
            {
                float start = pass == 0 ? 0 : initial;
                int count = Physics2D.CircleCast(origin + dir * start, radius + padding, dir, filter, hits,
                    WalkSurface.MaxTenths * .1f + .02f - start);
                if (count < 0 || count >= hits.Length) return 0;
                for (int i = 0; i < count; ++i)
                {
                    var hit = hits[i];
                    var other = hit.collider;
                    if (!other) return 0;
                    if (other.Pointer == body.Pointer) continue;
                    if (!(hit.distance >= 0)) return 0;
                    if (pass == 0 && hit.distance < .001f)
                    {
                        // Never traverse the collider. At spawn the safety margin
                        // can already intersect a table. Require outward progress
                        // for the full contact segment, then sweep again beyond it.
                        float previous = Vector2.Distance(origin, other.ClosestPoint(origin));
                        if (!(previous >= radius - .015f)) return 0;
                        for (int sample = 1; sample <= 12; ++sample)
                        {
                            var point = origin + dir * (.005f * sample);
                            float gap = Vector2.Distance(point, other.ClosestPoint(point));
                            if (!(gap > previous + .0001f)) return 0;
                            previous = gap;
                        }
                        if (!(previous > radius + padding)) return 0;
                        leaving = true;
                        limit = Math.Min(limit, 20);
                        continue;
                    }
                    limit = Math.Min(limit, (int)Math.Floor((start + hit.distance - .012f) * 100));
                    if (limit < 1) return 0;
                }
                if (!leaving) break;
            }
            return limit;
        }
    }
}
