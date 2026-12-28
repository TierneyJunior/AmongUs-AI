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
        private static byte[] floor = Array.Empty<byte>();
        private static string chart = "";
        private static long chartRound;
        private static int chartCursor, chartFrame, chartMask;
        private static Vector2 offset;
        private static float padding, feetRadius;
        private static bool chartChecked;
        private static Il2CppReferenceArray<Collider2D> contact;
        private static readonly int[] stairTurns = new int[32];
        private static int turnsFound, bendsChecked;

        private static readonly (int First, int Last, int Step, bool Pinch)[] aisles = new (int, int, int, bool)[8];
        private static readonly int[] pinchShifts = { -3, 3, -2, 2, -4, 4, -1, 1 };
        private static int corridorCount, corridorIndex, corridorOffset, corridorsClear;
        private static SlopedAisle[] slopes = Array.Empty<SlopedAisle>();

        private static bool FloorClear(Vector2 pos, ContactFilter2D filter, float radius)
        {
            int count = Physics2D.OverlapCircle(pos, radius, filter, contact);
            if (count < 0 || count >= contact.Length) return false;
            for (int i = 0; i < count; ++i)
            {
                var other = contact[i];
                if (!other) return false;
                if (panelLeaves.Contains(other.Pointer)) continue;
                var body = other.attachedRigidbody;
                if (!body || body.bodyType == RigidbodyType2D.Static) return false;
            }
            return true;
        }

        private static string Floor(long room) => chartRound == room && chartChecked ? chart : "";

        // A hint for choosing paths through known level geometry. The live personal
        // footprint sweep is still required at each stride. No player or trigger
        // layer, collider identity, dynamic player position or task data is stored.
        private static void SurveyFloor(PlayerControl p, long roundId, bool intro = false)
        {
            Discover(roundId);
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
                // Allow narrow hatches with room for live turn clearance.
                // The straight and turn casts require .012 and .035 units.
                // Keep the original margin on the original Skeld grid.
                float extent = radius + (field.Skeld ? .085f : .045f);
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
                    feetRadius = radius;
                    chartRound = roundId;
                    chartCursor = 0;
                    turnsFound = bendsChecked = 0;
                    slopes = Array.Empty<SlopedAisle>();
                    corridorCount = corridorIndex = corridorOffset = corridorsClear = 0;
                    chart = "";
                    Array.Clear(floor, 0, floor.Length);
                    IndexRace();
                }
            }
            contact ??= new Il2CppReferenceArray<Collider2D>(8);
            var filter = new ContactFilter2D();
            filter.SetLayerMask(chartMask);
            filter.useTriggers = false;
            // Keep timed courses on their own legal-room mask. Limit
            // extra work even on a map full of tiny diagonal obstacles.
            bool refine = !field.Skeld && field.Mode != "Deathrace" && grid.Unit == .25f;
            Func<float, float, bool> fine = (x, y) => FloorClear(offset + new Vector2(x, y), filter, padding);
            void Consider(int last, int step)
            {
                if (corridorCount >= aisles.Length) return;
                int first = grid.AisleStart(floor, last, step);
                if (first >= 0) aisles[corridorCount++] = (first, last - 2 * step, step, false);
                else if (field is { Provider: "Stock", Map: 2 } && (first = grid.PinchStart(floor, last, step)) >= 0)
                    aisles[corridorCount++] = (first, last - 2 * step, step, true);
            }
            long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
            int end = Math.Min(chartCursor + 512, grid.Cells);
            while (chartCursor < end)
            {
                int cell = chartCursor++;
                var pos = offset + new Vector2(grid.X(cell), grid.Y(cell));
                if (FloorClear(pos, filter, padding))
                {
                    floor[cell / 8] |= (byte)(1 << (cell % 8));
                    if (raceZones.Count > 0) IndexRaceCell(cell, pos);
                }
                if (refine && corridorCount < aisles.Length)
                {
                    // All side samples have been measured by this point.
                    Consider(cell - grid.Width, 1);
                    Consider(cell, grid.Width);
                }
                if (refine && bendsChecked < stairTurns.Length && grid.DiagonalPair(floor, cell))
                {
                    ++bendsChecked;
                    int elbow = grid.StairTurn(floor, cell, fine);
                    if (elbow >= 0) stairTurns[turnsFound++] = elbow;
                    if (Stopwatch.GetTimestamp() >= deadline) break;
                }
                if ((chartCursor & 15) == 0 && Stopwatch.GetTimestamp() >= deadline) break;
            }
            if (chartCursor != grid.Cells) return;
            if (corridorCount > 0)
            {
                bool Clear(float x, float y) => FloorClear(offset + new Vector2(x, y), filter, feetRadius + .029f);
                bool Ramp(float x, float y) => FloorClear(offset + new Vector2(x, y), filter, feetRadius + .031f);
                while (corridorIndex < corridorCount)
                {
                    if (Stopwatch.GetTimestamp() >= deadline) return;
                    var passage = aisles[corridorIndex];
                    int n = corridorOffset++;
                    bool ramp = n >= 9;
                    int shift = passage.Pinch ? pinchShifts[n] :
                        ramp ? (n == 9 ? 4 : -4) : n % 2 == 0 ? n / 2 : -(n + 1) / 2;
                    if (grid.ClearAisle(passage.First, passage.Last, passage.Step, shift, ramp ? Ramp : Clear, ramp))
                    {
                        aisles[corridorsClear++] = passage;
                        if (ramp || passage.Pinch)
                        {
                            Array.Resize(ref slopes, slopes.Length + 1);
                            slopes[^1] = new(passage.First, passage.Last, passage.Step,
                                ramp ? Math.Sign(shift) : 0, ramp ? 0 : shift);
                        }
                    }
                    else if (corridorOffset < (passage.Pinch ? pinchShifts.Length : 11)) continue;
                    ++corridorIndex;
                    corridorOffset = 0;
                }
                for (int i = 0; i < corridorsClear; ++i)
                {
                    var passage = aisles[i];
                    for (int k = passage.First; k <= passage.Last; k += passage.Step)
                        floor[k / 8] |= (byte)(1 << (k % 8));
                }
                events?.LogInfo($"Local narrow aisles={corridorsClear}/{corridorCount} sloped={slopes.Length}");
            }
            // Defer changes so that a refined hint can never supply
            // an endpoint for a second turn.
            for (int i = 0; i < turnsFound; ++i)
            {
                int at = stairTurns[i];
                floor[at / 8] |= (byte)(1 << (at % 8));
            }
            if (bendsChecked != 0) events?.LogInfo($"Local narrow turns={turnsFound}/{bendsChecked}");
            // On the native Airship the three ladders connect every playable
            // surface. Empty space outside the hull is much larger than the
            // ship and also overlaps the bounds of several public rooms.
            if (refine && field is { Provider: "Stock", Map: 4 } && ladders.Count == 6)
            {
                var recesses = grid.Recesses(floor, (x, y) =>
                    FloorClear(offset + new Vector2(x, y), filter, feetRadius + .029f), 8 - slopes.Length);
                foreach (var gap in recesses)
                    floor[gap.First / 8] |= (byte)(1 << (gap.First % 8));
                if (recesses.Length > 0)
                {
                    int first = slopes.Length;
                    Array.Resize(ref slopes, first + recesses.Length);
                    Array.Copy(recesses, 0, slopes, first, recesses.Length);
                    events?.LogInfo($"Local short passages={recesses.Length}");
                }
                var ends = new (float X, float Y, float Reach)[ladders.Count];
                for (int i = 0; i < ends.Length; ++i)
                {
                    var ladder = ladders[i];
                    if (!ladder || !ladder.isActiveAndEnabled || !ladder.Destination) break;
                    var point = (Vector2)ladder.transform.position - offset;
                    ends[i] = (point.x, point.y, ladder.UsableDistance);
                }
                if (grid.LadderDecks(floor, ends) is { } inside)
                {
                    floor = inside;
                    events?.LogInfo("Airship floor linked to six ladder ends");
                }
            }
            FinishSurvey();
        }
    }
}
