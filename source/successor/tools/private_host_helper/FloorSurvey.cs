using System;
using System.Diagnostics;
using System.Runtime.Versioning;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        private static readonly byte[] floor = new byte[FloorGrid.Cells / 8];
        private static string chart = "";
        private static long chartRound;
        private static int chartCursor, chartFrame, chartMask;
        private static Vector2 offset;
        private static float padding;
        private static bool chartChecked;
        private static Il2CppReferenceArray<Collider2D> contact;
        private static string Floor(long room) => chartRound == room && chartChecked ? chart : "";

        // A hint for choosing paths through known level geometry. The live personal
        // footprint sweep is still required at each stride. No player or trigger
        // layer, collider identity, dynamic player position or task data is stored.
        private static void SurveyFloor(PlayerControl p, long roundId, bool intro = false)
        {
            bool confirm = !intro && !chartChecked;
            if (roundId == chartRound && chart.Length != 0 && !confirm || chartFrame == Time.frameCount) return;
            chartFrame = Time.frameCount;
            if (!p.Collider || !p.NetTransform.body ||
                Constants.ShipAndObjectsMask == 0 || Constants.ShipAndAllObjectsMask == 0) return;
            if (chartRound != roundId || confirm)
            {
                var shape = p.Collider.TryCast<CircleCollider2D>();
                if (!shape || !shape.gameObject.activeInHierarchy || (!intro && !shape.enabled)) return;
                var scale = shape.transform.lossyScale;
                float radius = shape.radius * Math.Max(Math.Abs(scale.x), Math.Abs(scale.y));
                Vector2 origin = shape.transform.TransformPoint(shape.offset);
                // Both positions must be from the same rendered frame. A
                // transform minus an earlier physics tick can shift a whole map.
                Vector2 anchor = p.NetTransform.body.transform.position;
                Vector2 relative = origin - anchor;
                if (!(radius > 0 && radius <= 1 && relative.magnitude <= 1)) return;
                // A ship-only chart misses furniture that collides with the
                // feet but doesn't occlude sight. Include the same physical
                // layers as the live sweep, excluding players and moving bodies.
                int feetLayer = shape.gameObject.layer;
                int geometry = Constants.ShipAndObjectsMask | Constants.ShipAndAllObjectsMask;
                for (int i = 0; i < 32; ++i)
                    if (!Physics2D.GetIgnoreLayerCollision(feetLayer, i)) geometry |= 1 << i;
                int mask = geometry & ~(Constants.PlayersOnlyMask | Constants.LivingPlayersOnlyMask |
                    (1 << feetLayer));
                if (mask == 0) return;
                float extent = radius + .085f;
                bool same = chartRound == roundId && FloorGrid.SameFootprint(
                    offset.x, offset.y, padding, chartMask, relative.x, relative.y, extent, mask);
                if (!intro)
                    events?.LogInfo(same ? "Intro floor verified in play" :
                        chartRound == roundId ? "Rebuilding floor after intro" : "Starting floor survey in play");
                chartChecked = !intro;
                if (same && chart.Length != 0) return;
                if (!same)
                {
                    chartMask = mask;
                    offset = relative;
                    padding = extent;
                    chartRound = roundId;
                    chartCursor = 0;
                    chart = "";
                    Array.Clear(floor, 0, floor.Length);
                }
            }
            contact ??= new Il2CppReferenceArray<Collider2D>(8);
            var filter = new ContactFilter2D();
            filter.SetLayerMask(chartMask);
            filter.useTriggers = false;
            long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
            int end = Math.Min(chartCursor + 512, FloorGrid.Cells);
            do
            {
                int cell = chartCursor++;
                var pos = offset + new Vector2(FloorGrid.X(cell), FloorGrid.Y(cell));
                int count = Physics2D.OverlapCircle(pos, padding, filter, contact);
                bool clear = count >= 0 && count < contact.Length;
                for (int i = 0; clear && i < count; ++i)
                {
                    var other = contact[i];
                    if (!other) { clear = false; break; }
                    var body = other.attachedRigidbody;
                    if (!body || body.bodyType == RigidbodyType2D.Static) clear = false;
                }
                if (clear) floor[cell / 8] |= (byte)(1 << (cell % 8));
            }
            while (chartCursor < end && ((chartCursor & 15) != 0 || Stopwatch.GetTimestamp() < deadline));
            if (chartCursor == FloorGrid.Cells) chart = Convert.ToBase64String(floor);
        }
    }
}
