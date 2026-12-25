using System.Runtime.Versioning;
using EHR.LightweightPeer;
using EHR.PrivateHost;
using Place = EHR.LightweightTransport.LocalSkeldRoute.Place;
using WalkPart = EHR.LightweightPeer.PeerCodec.WalkPart;

namespace EHR.LightweightTransport;

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    // Smooth, two-key input across open floor. The grid identifies an
    // optional shortcut, never a clearance. Require the current guest's
    // fresh padded disk to contain the entire outstanding polyline.
    internal static (Stride Next, int Length)? BeginDiagonal(Stride s, MotionSample m, Place turn,
        Place beyond, long now)
    {
        if (s.Across != 0 || s.LeavingContact || s.StreamSamples <= 0 || turn.OpenTurn is < .5f or > 1.75f ||
            turn.Below || beyond.Below || m.Separating != 0 || m.FreeRadius < .55f) return null;
        var (ux, uy) = s.Heading.Unit();
        float dx = turn.X - s.EndX, dy = turn.Y - s.EndY;
        float ahead = ux * dx + uy * dy;
        float bx = beyond.X - turn.X, by = beyond.Y - turn.Y;
        if (!(ahead >= .43f && ahead <= turn.OpenTurn && Math.Abs(dx * uy - dy * ux) < .11f &&
              Math.Abs(ux * bx + uy * by) < .01f && Math.Abs(bx * uy - by * ux) >= ahead + .35f))
            return null;
        StepHeading across = ux == 0 ? (bx < 0 ? StepHeading.Left : StepHeading.Right) :
            (by < 0 ? StepHeading.Down : StepHeading.Up);
        // Use the ordinary turn checks as well. An actor still on a
        // previous leg cannot start a second turn while the first plays.
        if (Extension(s, m, beyond.X, beyond.Y, out float travel, across) == 0 ||
            travel < s.Arc * .01f - .009f) return null;
        return DiagonalStep(s, m, across, ahead, travel, now);
    }

    internal static (Stride Next, int Length)? ContinueDiagonal(Stride s, MotionSample m,
        Place beyond, long now)
    {
        if (s.Across == 0 || m.Separating != 0 || s.Arc != 0 || s.StreamSamples <= 0 ||
            beyond.Below || s.Entry != s.Heading || !Inside(m, s.EndX, s.EndY)) return null;
        var (ux, uy) = s.Heading.Unit();
        var (vx, vy) = s.Across.Unit();
        float dx = m.X - s.From.X, dy = m.Y - s.From.Y;
        float a = dx * ux + dy * uy, b = dx * vx + dy * vy;
        // Account for the tail of the original straight, then require
        // the real feet to agree with both components of the diagonal.
        bool entering = a < -.006f;
        if (entering ? Math.Abs(b) > .009f || s.LastTravel > .009f || !Inside(m, s.From.X, s.From.Y)
                     : Math.Abs(a - b) > .013f) return null;
        float travel = entering ? a : (a + b) * PeerCodec.DiagonalUnit;
        if (!Progress(s, m, travel)) return null;
        float ahead = ux * (beyond.X - s.EndX) + uy * (beyond.Y - s.EndY);
        float exit = vx * (beyond.X - s.EndX) + vy * (beyond.Y - s.EndY);
        if (!(exit >= ahead + .18f && exit < 44f)) return null;
        if (ahead > .055f) return DiagonalStep(s, m, s.Across, ahead, travel, now);
        if (ahead < -.055f || entering || travel < .015f) return null;
        // Once on the diagonal, coast onto the outbound straight. The
        // endpoint of this packet will still require normal confirmation.
        var feet = MovingFeet(m);
        foreach (int n in PeerCodec.RefillHundredths)
        {
            if (n > feet.Clear((int)s.Across) * 10 || n * .01f > exit) continue;
            int count = ContinuationSamples(m, n);
            if (count == 0 || !ClearEnd(m, s.EndX + vx * n * .01f, s.EndY + vy * n * .01f)) continue;
            var from = s.From with { X = s.EndX, Y = s.EndY };
            return (new(s.Action, from, s.Across, n, now, s.Samples + count, travel - s.Length,
                m.Frame, s.Heading, s.PreviousHundredths + s.Hundredths, Bends: s.Bends,
                FromDiagonal: true, Diagonals: s.Diagonals), n);
        }
        return null;
    }

    private static (Stride Next, int Length)? DiagonalStep(Stride s, MotionSample m,
        StepHeading across, float ahead, float travel, long now)
    {
        var feet = MovingFeet(m);
        int limit = 10 * Math.Min(feet.Clear((int)across), feet.Clear((int)s.Heading));
        var (ux, uy) = PeerCodec.WalkDirection(s.Heading, across);
        foreach (int n in PeerCodec.RefillHundredths)
        {
            if (n > limit || n * .01f * PeerCodec.DiagonalUnit > ahead + .035f) continue;
            int count = ContinuationSamples(m, n);
            if (count == 0 || !ClearEnd(m, s.EndX + ux * n * .01f, s.EndY + uy * n * .01f)) continue;
            if (s.Across != 0)
                return (s with { Hundredths = s.Hundredths + n, StreamSamples = s.Samples + count,
                    LastFrame = m.Frame, LastTravel = travel, At = now }, n);
            var from = s.From with { X = s.EndX, Y = s.EndY };
            return (new(s.Action, from, s.Heading, n, now, s.Samples + count, travel - s.Length,
                m.Frame, s.Heading, s.PreviousHundredths + s.Hundredths, Bends: s.Bends,
                Across: across, Diagonals: s.Diagonals + 1), n);
        }
        return null;
    }

    private static bool ClearEnd(MotionSample m, float x, float y) =>
        x is > -23 and < 19 && y is > -19 and < 7 && Inside(m, x, y);
}
