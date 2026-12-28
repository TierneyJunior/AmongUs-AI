using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using E = global::EHR;
using GM = global::EHR.Gamemodes;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        // A LevelImposter level may consist of a spawn, walls and tasks.
        // EHR needs two or more room objects for some of its games. On an
        // open floor use the same marked, non-solid targets for everyone.
        private static void InstallFloorGames(Harmony harmony)
        {
            try
            {
                harmony.Patch(AccessTools.Method(typeof(TaskPanelBehaviour), "SetTaskText", new[] { typeof(string) }),
                    prefix: new HarmonyMethod(typeof(Slot), nameof(AddFloorKey)));
            }
            catch (Exception ex) { events?.LogWarning("Local floor guide unavailable: " + ex.GetType().Name); }
            foreach (var (type, entry) in new[] {
                (typeof(GM.NaturalDisasters), "OnGameStart"),
                (typeof(GM.Snowdown), "Init"),
                (typeof(GM.KingOfTheZones), "Init") })
            {
                try
                {
                    harmony.Patch(AccessTools.Method(type, entry, Type.EmptyTypes),
                        prefix: new HarmonyMethod(typeof(Slot), nameof(TryOpenFloor)));
                }
                catch (Exception ex) { events?.LogWarning("Cannot mark open floor for " + type.Name + ": " + ex.GetType().Name); }
            }
        }

        private static bool IsLocalGuestGame(AmongUsClient c)
        {
            if (map == null || !c || !c.AmHost || c.NetworkMode != NetworkModes.LocalGame ||
                lastLocal.Session != session || lastLocal.Host != c.ClientId ||
                lastLocal.Phase is not (RoomPhase.Countdown or RoomPhase.Intro or RoomPhase.Playing) ||
                c.allClients == null || c.allClients.Count < 2 || c.allClients.Count > 15) return false;
            // Markers are rendered here. A second PC would not see them.
            int count = 0;
            foreach (var client in c.allClients)
            {
                if (client.Id == c.ClientId) continue;
                var p = client.Character;
                if (!p || p.AmOwner || p.OwnerId != client.Id || !slots.Any(slot =>
                    slot.character == p.Pointer && slot.bound.Client == client.Id && slot.bound.Control == p.NetId &&
                    slot.bound.Player == p.PlayerId)) return false;
                count++;
            }
            return count > 0;
        }

        private static readonly SystemTypes[] Markers = [
            SystemTypes.Admin, SystemTypes.Cafeteria, SystemTypes.Storage, SystemTypes.Weapons,
            SystemTypes.Nav, SystemTypes.Shields, SystemTypes.Security, SystemTypes.LowerEngine ];

        private static ShipStatus markedFloor;
        private static readonly Dictionary<int, string> floorSigns = new();
        private static Sprite chalk;
        private static readonly List<(string Name, Vector2 Center, float Half)> padGuide = new(6);
        private static long guideAfter;
        private static string floorKey = "";

        // The custom level has no map key for our chalk marks. Show the
        // direction of EVERY mark, even without a target or arrow enabled.
        // Use only the host's own feet. No hidden assignment, positions of
        // other people, or edits to the text sent to guests.
        private static void AddFloorKey(TaskPanelBehaviour __instance, ref string __0)
        {
            if (padGuide.Count == 0 || string.IsNullOrEmpty(__0)) return;
            try
            {
                if (!markedFloor || !ShipStatus.Instance || ShipStatus.Instance != markedFloor)
                {
                    padGuide.Clear();
                    floorKey = "";
                    return;
                }
                if (lastLocal.Phase != RoomPhase.Playing || !__instance ||
                    __instance.gameObject.name != "RolePanel" || !PlayerControl.LocalPlayer ||
                    !CurrentStructure() || MeetingHud.Instance || ExileController.Instance ||
                    __0.Length > 1600 || __0.Contains("<color=#63F5E3>")) return;
                long now = Environment.TickCount64;
                if (now >= guideAfter)
                {
                    guideAfter = now + 180;
                    Vector2 me = PlayerControl.LocalPlayer.GetTruePosition();
                    var key = new System.Text.StringBuilder("\n<size=67%>");
                    for (int i = 0; i < padGuide.Count; ++i)
                    {
                        var (name, center, half) = padGuide[i];
                        var offset = center - me;
                        string pointer = DeckGrid.PadBearing(offset.x, offset.y, half);
                        if (pointer.Length == 0) { floorKey = ""; return; }
                        key.Append((i & 1) == 0 ? "\n" : "<pos=52%>")
                            .Append("<color=#63F5E3>").Append(pointer).Append("</color> ").Append(name);
                    }
                    floorKey = key.Append("</size>").ToString();
                }
                if (floorKey.Length > 0) __0 += floorKey;
            }
            catch (Exception ex)
            {
                padGuide.Clear();
                events?.LogWarning("Local floor guide closed: " + ex.GetType().Name);
            }
        }
        private static void DrawPad(Transform root, SystemTypes id, float half)
        {
            if (!chalk)
            {
                var white = Texture2D.whiteTexture;
                chalk = Sprite.Create(white, new Rect(0, 0, white.width, white.height),
                    new Vector2(.5f, .5f), white.width, 0, SpriteMeshType.FullRect);
            }
            Color ink = new(.32f, .92f, .90f, .9f);
            void Stripe(float x, float y, float w, float h, float alpha)
            {
                var bar = new GameObject("Edge");
                bar.transform.SetParent(root, false);
                bar.transform.localPosition = new Vector3(x, y, .05f);
                bar.transform.localScale = new Vector3(w, h, 1f);
                var layer = bar.AddComponent<SpriteRenderer>();
                layer.sprite = chalk;
                layer.color = new Color(ink.r, ink.g, ink.b, alpha);
            }
            Stripe(0, 0, 2 * half, 2 * half, .11f);
            foreach (int side in new[] { -1, 1 })
            {
                Stripe(side * half, 0, .06f, half * 2, .9f);
                Stripe(0, side * half, half * 2, .06f, .9f);
            }
            var caption = new GameObject("Sign").AddComponent<TextMeshPro>();
            caption.transform.SetParent(root, false);
            caption.transform.localPosition = new Vector3(0, .68f * half, .03f);
            caption.rectTransform.sizeDelta = new(1.88f * half, .52f);
            caption.font = PlayerControl.LocalPlayer.cosmetics.nameText.font;
            caption.enableAutoSizing = true;
            caption.fontSizeMax = 3.5f;
            caption.fontSizeMin = 1.1f;
            caption.alignment = TextAlignmentOptions.Center;
            caption.richText = false;
            caption.color = ink;
            caption.text = E.Translator.GetString(id);
        }

        private static void TryOpenFloor()
        {
            // The three early hooks run before EHR takes a snapshot of
            // the rooms. Room Rush and Mingle are covered at discovery.
            var added = new List<GameObject>();
            bool attached = false;
            try
            {
                int selected = (int)E.Main.CurrentMap;
                var mode = E.Options.CurrentGameMode;
                if (!Playfield.ReadsRoomList(selected, mode.ToString()) ||
                    !IsLocalGuestGame(AmongUsClient.Instance)) return;
                if (selected == 7 && E.Modules.LevelImposterCompatibility.IsInstalled)
                {
                    if (!E.Modules.LevelImposterCompatibility.IsLevelImposterMap) return;
                }
                else if (!GameManager.Instance || GameManager.Instance.LogicOptions.MapId != selected) return;
                var s = ShipStatus.Instance;
                if (!s || !PlayerControl.LocalPlayer || !PlayerControl.LocalPlayer.cosmetics ||
                    !PlayerControl.LocalPlayer.cosmetics.nameText) return;
                var rooms = s.AllRooms;
                if (rooms == null || rooms.Length > 1 || (rooms.Length == 1 && (!rooms[0] || !rooms[0].roomArea))) return;
                int mask = (Constants.ShipAndObjectsMask | Constants.ShipAndAllObjectsMask)
                    & ~(Constants.PlayersOnlyMask | Constants.LivingPlayersOnlyMask);
                if (mask == 0) return;
                Vector2 origin = s.InitialSpawnCenter;
                var hits = new Il2CppStructArray<RaycastHit2D>(4);
                var blocked = new Il2CppReferenceArray<Collider2D>(4);
                var filter = new ContactFilter2D();
                filter.SetLayerMask(mask);
                filter.useTriggers = false;
                bool Fits(float x, float y, float half)
                {
                    Vector2 center = new(x, y);
                    if (rooms.Length != 0 &&
                        (center - rooms[0].roomArea.ClosestPoint(center)).sqrMagnitude < 2.1f * half * half) return false;
                    Vector2 delta = center - origin;
                    return Physics2D.CircleCast(origin, .38f, delta.normalized, filter, hits, delta.magnitude) == 0 &&
                        Physics2D.OverlapCircle(center, half * 1.43f, filter, blocked) == 0;
                }
                var pads = DeckGrid.FloorPads(origin.x, origin.y, 6 - rooms.Length, Fits);
                if (pads.Length + rooms.Length < 2)
                {
                    events?.LogWarning("Local custom floor has no space for two marked rooms");
                    return;
                }
                var ids = Markers.Where(code => rooms.Length == 0 || rooms[0].RoomId != code).Take(pads.Length).ToArray();
                var combined = new Il2CppReferenceArray<PlainShipRoom>(rooms.Length + pads.Length);
                if (rooms.Length > 0) combined[0] = rooms[0];
                markedFloor = s;
                floorSigns.Clear();
                padGuide.Clear();
                guideAfter = 0;
                floorKey = "";
                for (int i = 0; i < pads.Length; ++i)
                {
                    var (x, y, half) = pads[i];
                    var pad = new GameObject("Local goal " + ids[i]);
                    added.Add(pad);
                    pad.transform.position = new Vector3(x, y, y / 1000f + .02f);
                    pad.transform.SetParent(s.transform, true);
                    var shape = pad.AddComponent<BoxCollider2D>();
                    shape.isTrigger = true;
                    shape.size = new Vector2(2 * half, 2 * half);
                    var room = pad.AddComponent<PlainShipRoom>();
                    room.RoomId = ids[i];
                    room.roomArea = shape;
                    DrawPad(pad.transform, ids[i], half);
                    string label = E.Translator.GetString(ids[i]);
                    if (Landmark.PublicSign(label) is { } name) floorSigns[room.GetInstanceID()] = name;
                    // Keep the translated game label on the host. Only the
                    // vetted public name above is eligible for a model view.
                    if (label is { Length: > 0 and <= 24 } &&
                        label.All(c => !char.IsControl(c) && c != '<' && c != '>'))
                        padGuide.Add((label, new Vector2(x, y), half));
                    combined[rooms.Length + i] = room;
                }
                s.AllRooms = combined;
                attached = true;
                events?.LogInfo($"Local open floor mode={mode} existing={rooms.Length} marked={pads.Length}");
            }
            catch (Exception ex) { events?.LogWarning("Open floor unavailable: " + ex.GetType().Name); }
            finally
            {
                if (!attached)
                {
                    if (added.Count > 0) padGuide.Clear();
                    foreach (var pad in added) if (pad) UnityEngine.Object.Destroy(pad);
                }
            }
        }
    }
}
