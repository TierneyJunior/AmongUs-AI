using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using EHR.Modules;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using E = global::EHR;
using Host = global::EHR.Main;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        private static long bodiesAt;
        private static Il2CppArrayBase<DeadBody> bodiesInScene;
        private static bool Ally(OwnPowers powers, int id)
        {
            foreach (var ally in powers.Allies) if (ally.Id == id) return true;
            return false;
        }

        private static float Sight(PlayerControl p, Settings opt, string basis, bool blackout)
        {
            if (blackout || !p.Data || p.shouldAppearInvisible || !ShipStatus.Instance) return 0;
            var s = ShipStatus.Instance;
            // CalculateLightRadius on the graphical host uses its local options.
            // Use the actual recipient's light modifiers and the Skeld switch level.
            float limit;
            if (p.Data.IsDead) limit = s.MaxLightRadius;
            else if (ImpBasis(basis)) limit = s.MaxLightRadius * opt.Imp;
            else
            {
                if (s.Systems.TryGetValue(SystemTypes.Electrical, out var sys))
                {
                    if (sys?.TryCast<SwitchSystem>() is not { } lights) return 0;
                    limit = Mathf.Lerp(s.MinLightRadius, s.MaxLightRadius, lights.Value / 255f) * opt.Crew;
                }
                else limit = s.MaxLightRadius * opt.Crew; // No light switch system (e.g. Fungle).
            }
            return Math.Min(6f, Math.Max(0, limit - 0.15f));
        }

        private bool Line(Vector2 from, Vector2 to, int mask)
        {
            if (mask == 0) return false;
            var filter = new ContactFilter2D();
            filter.SetLayerMask(mask);
            filter.useTriggers = false;
            hits ??= new Il2CppStructArray<RaycastHit2D>(16);
            return Physics2D.Linecast(from, to, filter, hits) == 0;
        }

        // Resolve only positions already visible to the observer. Several
        // people may see the same spot in one Unity frame. Store only the
        // public landmark index, never who or what occupied the position.
        private static readonly Dictionary<(float, float), int> seenPlaces = new();
        private static int placeFrame;
        private static int VisiblePlace(Vector2 from)
        {
            if (field == null || roomOutlines.Count == 0) return -1;
            int frame = UnityEngine.Time.frameCount;
            if (frame != placeFrame)
            {
                seenPlaces.Clear();
                placeFrame = frame;
            }
            var key = (from.x, from.y);
            if (seenPlaces.TryGetValue(key, out int place)) return place;
            place = 0;
            foreach (var (room, area) in roomOutlines)
            {
                if (!area || !area.enabled || !area.gameObject.activeInHierarchy || !area.OverlapPoint(from)) continue;
                // Some maps overlap broad corridor colliders with a named
                // room. Keep the corridor only if no room covers this spot.
                place = room.Id;
                if ((SystemTypes)room.Room is not (SystemTypes.Hallway or SystemTypes.Outside)) break;
            }
            if (seenPlaces.Count < 64) seenPlaces[key] = place;
            return place;
        }

        private static string RoomName(Vector2 from)
        {
            int index = VisiblePlace(from) - 64;
            return index >= 0 && index < roomOutlines.Count ? roomOutlines[index].Origin.Name : "Hallway";
        }

        private Encounter[] See(PlayerControl p, OwnPowers powers, Vector2 from, Vector2 shift, float limit)
        {
            var list = new List<Encounter>();
            bool obscured = E.Camouflage.IsCamouflage || OutfitsMixed();
            foreach (var q in Host.AllPlayerControlsToList)
            {
                if (!q || !q.Data || q.PlayerId == p.PlayerId || q.PlayerId >= 15 || q.Data.Disconnected ||
                    q.Data.IsDead || q.inVent || q.walkingToVent || !q.Visible || !q.Collider || !q.Collider.enabled ||
                    q.shouldAppearInvisible || Host.Invisible.Contains(q.PlayerId)) continue;
                Vector2 there = q.GetTruePosition();
                float distance = Vector2.Distance(from, there);
                if (distance > limit || !Line(from, there, Constants.ShadowMask)) continue;
                // A different appearance is not an identification. A masked encounter
                // never carries the actor's player number, network ID or allegiance.
                bool identified = !obscured && q.CurrentOutfitType == PlayerOutfitType.Default &&
                    q.CurrentOutfit != null && q.CurrentOutfit.ColorId == q.Data.DefaultOutfit.ColorId &&
                    !(Host.CheckShapeshift.TryGetValue(q.PlayerId, out bool shifted) && shifted);
                int color = identified ? q.CurrentOutfit.ColorId : -1;
                identified &= color is >= 0 and < 18;
                bool target = identified && !q.onLadder && q.MyPhysics && !q.MyPhysics.DoingCustomAnimation &&
                    Line(from, there, Constants.ShipAndObjectsMask);
                list.Add(new Encounter(identified ? q.PlayerId : -1, identified ? q.NetId : 0,
                    identified ? color : -1, there.x + shift.x, there.y + shift.y,
                    distance, identified && (field?.Mode is "CaptureTheFlag" or "KingOfTheZones" or "BedWars"
                        ? color == p.Data.DefaultOutfit.ColorId : field?.Mode == "Standard" && Ally(powers, q.PlayerId)),
                    target, true, identified && field?.Mode == "Standard" ? VisiblePlace(there) : -1));
            }
            return list.ToArray();
        }

        // Mirror EHR's body anonymisation at the host boundary. Killer and
        // modifier data never leave this filter, even for the reporter.
        private static int RenderedBodyColor(NetworkedPlayerInfo data)
        {
            if (E.Options.AnonymousBodies.GetBool() || E.Camouflage.IsCamouflage || OutfitsMixed() ||
                !data.Object || data.DefaultOutfit == null || data.Object.CurrentOutfit == null ||
                data.Object.CurrentOutfit.ColorId != data.DefaultOutfit.ColorId ||
                data.DefaultOutfit.PlayerName == E.Translator.GetString("Dead") ||
                !Host.PlayerStates.TryGetValue(data.PlayerId, out var subject) ||
                subject.SubRoles.Contains(E.CustomRoles.Hidden)) return -1;
            var source = Access.BodySource(data.Object);
            if (source && (!Host.PlayerStates.TryGetValue(source.PlayerId, out var actor) ||
                actor.SubRoles.Contains(E.CustomRoles.Concealer))) return -1;
            return data.DefaultOutfit.ColorId;
        }

        private BodyMarker[] Remains(PlayerControl p, Vector2 from, Vector2 shift, float limit)
        {
            long now = Environment.TickCount64;
            if (bodiesInScene == null || now >= bodiesAt)
            {
                bodiesInScene = UnityEngine.Object.FindObjectsOfType<DeadBody>();
                bodiesAt = now + 180;
            }
            var list = new List<BodyMarker>();
            foreach (var body in bodiesInScene)
            {
                if (!body || body.Reported || !body.isActiveAndEnabled || body.ParentId >= 15) continue;
                Vector2 there = body.TruePosition;
                float distance = Vector2.Distance(from, there);
                if (distance > limit || !Line(from, there, Constants.ShadowMask)) continue;
                var data = GameData.Instance.GetPlayerById(body.ParentId);
                if (!data) continue;
                int color = RenderedBodyColor(data);
                // Network address stays in the managed runtime, including anonymous bodies.
                list.Add(new BodyMarker(body.ParentId, color, there.x + shift.x, there.y + shift.y,
                    distance <= p.MaxReportDistance && Line(from, there, Constants.ShipAndObjectsMask),
                    VisiblePlace(there)));
                if (list.Count == 15) break;
            }
            return list.ToArray();
        }

        private static readonly System.Reflection.FieldInfo talkLimit = typeof(Host).Assembly
            .GetType("EHR.Roles.Talkative")?.GetField("MaxMessagesPerMeeting",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

        private static int MessageLimit(OwnPowers powers)
        {
            if (Array.IndexOf(powers.Modifiers, "Talkative") < 0) return 0;
            if (talkLimit?.GetValue(null) is E.OptionItem option)
            {
                int limit = option.GetInt();
                if (limit is >= 1 and <= 100) return limit;
            }
            return 1; // Smallest supported setting if the add-on option is unavailable.
        }

        private Debate ReadMeeting(PlayerControl p, Settings opt, OwnPowers powers, long now)
        {
            var h = MeetingHud.Instance;
            if (!h || !h.isActiveAndEnabled || h.NetId == 0 || h.playerStates == null ||
                h.playerStates.Length is < 1 or > 15 || !GameData.Instance) return null;
            if (previousMeeting != h.NetId)
            {
                previousMeeting = h.NetId;
                meetingSince = now;
                votingSince = 0;
            }
            bool voted = false, present = false;
            var visible = new List<Voter>();
            var ids = new HashSet<int>();
            foreach (var row in h.playerStates)
            {
                if (!row) continue;
                byte id = row.PlayerId;
                if (id >= 15 || !ids.Add(id)) return null;
                var data = GameData.Instance.GetPlayerById(id);
                if (!data) continue;
                if (id == p.PlayerId)
                {
                    present = !row.AmDead && !data.Disconnected;
                    voted = row.DidVote;
                }
                int colour = row.AmDead || data.IsDead ? RenderedBodyColor(data) :
                    data.DefaultOutfit?.ColorId ?? -1;
                // Match a direct clue against one current, visible name. The
                // managed client omits the key and raw name from player JSON.
                string name = colour >= 0 && !data.Disconnected ? data.DefaultOutfit?.PlayerName : null;
                string key = name is { Length: > 0 and <= 32 } && name.IndexOf('<') < 0
                    ? UseState.Mark(name.ToLowerInvariant()) : "";
                visible.Add(new Voter(id, colour, row.AmDead, data.Disconnected,
                    row.DidReport || h.reporterId == id, Ally(powers, id), data.NetId, key));
            }
            int stage = (int)h.CurrentState;
            bool eligible = present && !p.Data.IsDead && !E.Roles.Silencer.ForSilencer.Contains(p.PlayerId);
            bool voting = stage is 2 or 3;
            if (!voting) votingSince = 0;
            else if (votingSince == 0) votingSince = now;
            int ballotPhase = quietClock.Phase(h.NetId, stage);
            float time = ballotPhase == 2 ? quietClock.Remaining(now) :
                Debate.Remaining(opt.Talk, opt.Vote, h.discussionTimer,
                MeetingTimeManager.VotingTimeLeft, voting ? now - votingSince : 0);
            if (now - meetingSince > 600000) eligible = false;
            bool vote = eligible && !voted && voting && time > 0.2f;
            return new Debate(h.NetId, stage, time, eligible && ballotPhase != 2 && (stage == 1 || voting) && time > 1f,
                vote, vote && h.SkipVoteButton, voted, E.MeetingStates.IsEmergencyMeeting, visible.ToArray(),
                MessageLimit(powers), ballotPhase);
        }
    }
}
