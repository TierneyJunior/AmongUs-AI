using System;
using System.Runtime.Versioning;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    internal static int LobbyActivity = Pose.WalkInLobby | Pose.TalkInLobby;

    private sealed partial class Slot
    {
        public long lobbyTag, lobbySerial;
        private long nextLobbyCast;
        private void ResetLobby() { lobbyTag = lobbySerial = nextLobbyCast = 0; }

        private Pose ObserveLobby(Room room, Registration req, PlayerControl p)
        {
            // Keep name and appearance acknowledgements independent of movement.
            // Neither a missing collider nor a disabled walk may prevent admission.
            var receipt = new MotionSample(lobbyTag, lobbySerial, 0, 0, 0, 0, 0, 0, 0, -1, 0, 0);
            var result = new Pose(req, room.Tick, 0, 0, 0, 0, LobbyActivity, 0, 0, Motion: receipt);
            var n = p.NetTransform;
            if ((LobbyActivity & Pose.WalkInLobby) == 0 || !p.MyPhysics || p.MyPhysics.OwnerId != req.Actor.Client ||
                p.MyPhysics.NetId == 0 || !n.body || !p.Visible || p.Data.IsDead ||
                n.incomingPosQueue == null || n.incomingPosQueue.Count > MotionSample.RefillWindow)
            { ForgetMotion(); return result; }
            var here = n.body.position;
            var hold = MovementHold(p, here, false, lobby: true);
            if (hold == null) Sample(p, here, room.Tick);
            else ForgetMotion();
            if (hold is not (null or "unsettled-queue" or "velocity")) return result;
            // An idle lobby needs only occasional fresh casts. Never reuse
            // an idle sweep. During walking check every physics callback.
            if (ticks >= 6 && room.Tick < nextLobbyCast) return result;
            if (ticks >= 6) nextLobbyCast = room.Tick + 155;
            int axes = ClearPath(p, out int lengths, out int separating, null,
                ticks < 6, out float free, out _);
            var sample = new MotionSample(lobbyTag, lobbySerial, ++motionFrame, n.lastSequenceId,
                (short)n.incomingPosQueue.Count, here.x, here.y, p.MyPhysics.TrueSpeed,
                UnityEngine.Time.fixedDeltaTime, axes, lengths, separating, free);
            return result with { StableSamples = ticks, StableMilliseconds = (int)(last - since), Motion = sample };
        }
    }
}
