using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using UnityEngine;
using HarmonyLib;
using E = global::EHR;
using GM = global::EHR.Gamemodes;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private void InstallModeFeedback()
    {
        Slot.InstallStages(patches);
        // These hooks only adjust local presentation in rounds where an
        // AI view was actually created. Leave game results and RPCs alone.
        foreach (var type in new[] { typeof(GM.RoomRush), typeof(GM.Mingle) })
            patches.Patch(AccessTools.Method(type, "GetSurvivalTime", new[] { typeof(byte) }),
                postfix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(SurvivalLabel)));
        var ext = typeof(E.Main).Assembly.GetType("EHR.ExtendedPlayerControl");
        var flash = ext?.GetMethod("ReactorFlash", new[] { typeof(PlayerControl), typeof(float), typeof(float), typeof(bool) });
        if (flash != null)
            patches.Patch(flash, prefix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(ShowLocalFlash)));
        else events?.LogWarning("Local custom map flash unavailable");
    }

    // The world label is clipped by walls and shadows on several maps.
    // Mirror only the local player's own long instructions on their HUD.
    // Keep the original text and transform intact for EHR and other mods.
    private static TMPro.TextMeshPro modeCaption;
    private static Renderer hiddenLabel;
    private static readonly List<Renderer> hiddenGlyphs = new();
    private static int labelChildren = -1;
    private static Sprite captionPixel;
    private static Transform captionShade;
    private static string originalCaption;
    private static long layoutAfter;
    private static bool reportedLayout;
    private static readonly Regex BlankRows = new(@"\n(?:[ \t\r]*\n)+");

    private static void RestoreModeLabel(bool destroy)
    {
        if (hiddenLabel) hiddenLabel.forceRenderingOff = false;
        hiddenLabel = null;
        foreach (var part in hiddenGlyphs)
            if (part) part.forceRenderingOff = false;
        hiddenGlyphs.Clear();
        labelChildren = -1;
        if (modeCaption && modeCaption.gameObject.activeSelf) modeCaption.gameObject.SetActive(false);
        if (!destroy) return;
        if (modeCaption) UnityEngine.Object.Destroy(modeCaption.gameObject);
        modeCaption = null;
        captionShade = null;
        originalCaption = null;
    }

    private static void PlaceModeLabel(bool playing)
    {
        if (!playing && ReferenceEquals(modeCaption, null) && ReferenceEquals(hiddenLabel, null)) return;
        try
        {
            long now = Environment.TickCount64;
            if (playing && now < layoutAfter) return;
            layoutAfter = now + 100;
            var mode = playing ? Slot.CurrentCrewField()?.Mode : null;
            if (string.IsNullOrEmpty(mode) || mode == "Standard" || !Slot.CurrentStructure())
            {
                RestoreModeLabel(true);
                return;
            }
            var me = PlayerControl.LocalPlayer;
            var text = me && me.cosmetics ? me.cosmetics.nameText : null;
            var hud = HudManager.InstanceExists ? HudManager.Instance : null;
            var eye = hud ? hud.UICamera : null;
            if (!eye || !eye.orthographic || !hud.TaskStuff || MeetingHud.Instance || ExileController.Instance ||
                hud.GameMenu && hud.GameMenu.IsOpen || hud.Chat && hud.Chat.IsOpenOrOpening ||
                MapBehaviour.Instance && MapBehaviour.Instance.IsOpen || Minigame.Instance ||
                !text || !text.isActiveAndEnabled || !text.font ||
                mode != "TheMindGame" && !(text.textInfo?.lineCount >= 4) ||
                text.text is not { Length: > 0 and <= 12288 } raw)
            {
                RestoreModeLabel(false);
                return;
            }
            var source = text.GetComponent<Renderer>();
            float height = eye.orthographicSize, width = height * eye.aspect;
            int layer = hud.TaskStuff.transform.gameObject.layer;
            if ((eye.cullingMask & (1 << layer)) == 0 && hud.KillButton)
                layer = hud.KillButton.gameObject.layer;
            if (!source || !source.enabled || source.forceRenderingOff && source != hiddenLabel ||
                !(height is > .25f and < 20f && width is > .25f and < 40f) ||
                (eye.cullingMask & (1 << layer)) == 0)
            {
                RestoreModeLabel(false);
                return;
            }
            if (modeCaption && modeCaption.transform.parent != eye.transform) RestoreModeLabel(true);
            if (hiddenLabel && source != hiddenLabel) RestoreModeLabel(false);
            if (!modeCaption)
            {
                var board = new GameObject("Local mode instructions") { layer = layer };
                board.transform.SetParent(eye.transform, false);
                modeCaption = board.AddComponent<TMPro.TextMeshPro>();
                modeCaption.font = text.font;
                modeCaption.alignment = TMPro.TextAlignmentOptions.Center;
                modeCaption.richText = true;
                modeCaption.enableWordWrapping = true;
                // Keep map labels legible over both snow and dark corridors.
                if (!captionPixel)
                {
                    var white = Texture2D.whiteTexture;
                    captionPixel = Sprite.Create(white, new Rect(0, 0, white.width, white.height),
                        new Vector2(.5f, .5f), white.width, 0, SpriteMeshType.FullRect);
                }
                var shade = new GameObject("Backing") { layer = layer };
                captionShade = shade.transform;
                captionShade.SetParent(board.transform, false);
                var surface = shade.AddComponent<SpriteRenderer>();
                surface.sprite = captionPixel;
                surface.sortingOrder = -1;
                surface.color = new Color(.018f, .035f, .07f, .78f);
                originalCaption = null;
                events?.LogInfo($"Local instructions on HUD layer={layer} mode={mode}");
            }
            bool refresh = !modeCaption.gameObject.activeSelf;
            if (refresh) modeCaption.gameObject.SetActive(true);
            var size = new Vector2(width * 1.42f, height * 1.6f);
            if (refresh || raw != originalCaption || modeCaption.rectTransform.sizeDelta != size ||
                modeCaption.color != text.color)
            {
                modeCaption.rectTransform.sizeDelta = size;
                modeCaption.fontSize = height * .69f;
                modeCaption.color = text.color;
                // Bed Wars inserts up to sixteen empty rows for world-space
                // positioning. They must not shrink the visible inventory.
                string copy = BlankRows.Replace(raw, "\n").Trim();
                if (mode == "BedWars") copy = copy.Replace("<#000000>", "<#94AFC3>");
                if (mode == "CaptureTheFlag")
                    copy = copy.Replace("#0000FF", "#6BBAFF", StringComparison.OrdinalIgnoreCase);
                modeCaption.text = copy;
                modeCaption.ForceMeshUpdate();
                originalCaption = raw;
            }
            var ink = modeCaption.textBounds;
            if (!(ink.size.y > 0 && ink.size.x > 0)) { RestoreModeLabel(false); return; }
            float fit = Mathf.Min(1f, Mathf.Min(size.x / ink.size.x, height * .414f / ink.size.y));
            captionShade.localPosition = new Vector3(ink.center.x, ink.center.y, .05f);
            captionShade.localScale = new Vector3(ink.size.x + .21f, ink.size.y + .09f, 1f);
            // Below the suit and above the action buttons and room name.
            var label = modeCaption.transform;
            float depth = eye.transform.InverseTransformPoint(hud.TaskStuff.transform.position).z;
            if (!(depth > eye.nearClipPlane && depth < eye.farClipPlane)) depth = eye.nearClipPlane + 1f;
            label.localScale = Vector3.one * fit;
            label.localPosition = new Vector3(-ink.center.x * fit, -height * .405f - ink.center.y * fit, depth);
            // TMP renders fallback glyphs (coins, hearts and item dividers)
            // separately. Suppress only the original label's own submeshes,
            // never unrelated children or renderers hidden by another mod.
            if (labelChildren != text.transform.childCount)
            {
                labelChildren = text.transform.childCount;
                for (int i = 0; i < labelChildren; ++i)
                {
                    var glyph = text.transform.GetChild(i).GetComponent<TMPro.TMP_SubMesh>();
                    if (!glyph || glyph.textComponent != text) continue;
                    var part = glyph.GetComponent<Renderer>();
                    if (!part || part.forceRenderingOff) continue;
                    hiddenGlyphs.Add(part);
                    part.forceRenderingOff = true;
                }
            }
            if (!hiddenLabel)
            {
                hiddenLabel = source;
                source.forceRenderingOff = true;
            }
        }
        catch (Exception ex)
        {
            layoutAfter = Environment.TickCount64 + 2000;
            if (!reportedLayout) events?.LogWarning("Local instruction layout unavailable: " + ex.GetType().Name);
            reportedLayout = true;
            try { RestoreModeLabel(true); } catch (Exception) { }
        }
    }

    private static void SurvivalLabel(byte __0, ref int __result)
    {
        // The results transition can mark a winner dead with an unset
        // timestamp. EHR uses zero for “survived until the end”.
        if (__result != int.MinValue) return;
        try
        {
            if (Slot.CurrentCrewField()?.Mode is "RoomRush" or "Mingle" &&
                E.CustomWinnerHolder.WinnerIds?.Contains(__0) == true)
                __result = 0;
        }
        catch (Exception) { /* The original label remains available. */ }
    }

    private static bool ShowLocalFlash(PlayerControl __0, float __1, float __2)
    {
        try
        {
            // EHR uses a brief simulated reactor alarm for e.g. collapse
            // warnings. Only replace the effect on our own screen, never a
            // real emergency, a remote player's flash or an active blackout.
            if (!__0 || !__0.AmOwner || __0 != PlayerControl.LocalPlayer ||
                Slot.CurrentCrewField() is not { Provider: "LevelImposter" } f ||
                (f.Systems & (1L << (int)SystemTypes.Reactor)) != 0 ||
                !Slot.CurrentStructure() || !HudManager.InstanceExists || !HudManager.Instance.FullScreen ||
                E.Utils.IsActive(SystemTypes.Reactor)) return true;
            var span = float.IsNaN(__2) ? E.Options.KillFlashDuration.GetFloat() : __2;
            E.Utils.FlashColor(Color.red, Math.Clamp(span + __1, .12f, 4f));
            events?.LogInfo("Local map warning displayed without a reactor task");
            return false;
        }
        catch (Exception) { return true; }
    }

    private sealed partial class Slot
    {
        internal static Playfield CurrentCrewField()
        {
            if (map == null || session != layoutSession || layoutRound <= 0 || layoutRound != round) return null;
            var c = AmongUsClient.Instance;
            return c && c.AmHost && c.NetworkMode == NetworkModes.LocalGame ? field : null;
        }

        internal static bool CurrentStructure() => ShipStatus.Instance && ShipStatus.Instance.Pointer == layoutObject &&
            ShipStatus.Instance.NetId == layoutShip && lastLocal.Phase == RoomPhase.Playing;

        // Public base locations from EHR's CTF rules. Do not track a dropped
        // flag or the other team's carrier through walls.
        private static void AddBases(int id, List<Landmark> points)
        {
            (int blue, float bx, float by, int yellow, float yx, float yy) = id switch
            {
                0 => (5, 16.5f, -4.8f, 3, -20.5f, -5.5f),
                1 => (19, -4.5f, 2f, 24, 17.8f, 23f),
                2 => (7, 9.5f, -12.5f, 21, 36.5f, -7.5f),
                3 => (5, -16.5f, -4.8f, 3, 20.5f, -5.5f),
                4 => (31, -23.5f, -1.6f, 36, 33.5f, -1.5f),
                5 => (33, -15.5f, -7.5f, 14, 22.2f, 13.7f),
                // EHR 8.1.2 calls the yellow site Comms, but its published
                // flag position is by Electrical on the opposite deck.
                6 => ((int)SystemTypes.Engine, -13.31f, -34.56f, (int)SystemTypes.Electrical, 12.98f, -25.68f),
                _ => (0, 0f, 0f, 0, 0f, 0f)
            };
            if (blue == 0 || !points.Exists(p => p.Room == blue && Math.Abs(p.X - bx) <= 7 && Math.Abs(p.Y - by) <= 7)
                || !points.Exists(p => p.Room == yellow && Math.Abs(p.X - yx) <= 7 && Math.Abs(p.Y - yy) <= 7)) return;
            points.Add(new(120, blue, "BlueBase", bx, by, .43f));
            points.Add(new(121, yellow, "YellowBase", yx, yy, .43f));
        }

        // Only the published base sites in the 8.1.2 rulebook. Bed
        // status, owners and enemy positions never come from mode state.
        private static readonly int[] BedColors = [10, 5, 0, 11];
        private static void AddBeds(int id, List<Landmark> points)
        {
            // EHR's fixed bed and starting squares are map features. Publish
            // all four pairs, even for absent teams. Never query occupants.
            (SystemTypes room, float x, float y, float sx, float sy)[] sites = id switch
            {
                0 or 3 => [
                    (SystemTypes.Reactor, -20.29f, -5.31f, -22.56f, -2.91f),
                    (SystemTypes.MedBay, -9.04f, -1.79f, -5.67f, -5.31f),
                    (SystemTypes.Comms, 5.08f, -14.71f, 5.63f, -16.71f),
                    (SystemTypes.Nav, 14.54f, -4.61f, 17.57f, -4.07f)],
                1 => [
                    (SystemTypes.Launchpad, 2.81f, -1.43f, -4.45f, 2.4f),
                    (SystemTypes.Balcony, 22.37f, 1.5f, 23.77f, -1.58f),
                    (SystemTypes.Greenhouse, 17.8f, 23.17f, 17.85f, 25.55f),
                    (SystemTypes.Reactor, 6.12f, 12.12f, 2.47f, 11.9f)],
                2 => [
                    (SystemTypes.LifeSupp, 3.32f, -21.65f, 0.89f, -16.03f),
                    (SystemTypes.Admin, 21.21f, -23f, 24.94f, -20.67f),
                    (SystemTypes.Laboratory, 31.43f, -7.53f, 40.41f, -6.73f),
                    (SystemTypes.Dropship, 16.72f, -3.16f, 16.69f, -0.6f)],
                4 => [
                    (SystemTypes.Cockpit, -17.47f, -1.09f, -22.1f, -1.15f),
                    (SystemTypes.Security, 6.04f, -10.45f, 10.29f, -16.15f),
                    (SystemTypes.CargoBay, 33.7f, -0.88f, 37.37f, -3.46f),
                    (SystemTypes.MeetingRoom, 4.54f, 15.61f, 16.11f, 15.26f)],
                5 => [
                    (SystemTypes.Jungle, 15.18f, -11.91f, 15.15f, -16.06f),
                    (SystemTypes.Comms, 19.83f, 11.07f, 24.24f, 14.41f),
                    (SystemTypes.Dropship, -7.39f, 8.81f, -11.21f, 12.5f),
                    (SystemTypes.Kitchen, -15.55f, -7.04f, -22.83f, -7.19f)],
                6 => [
                    (SystemTypes.Engine, -12.69f, -27.88f, -14.6f, -30.96f),
                    (SystemTypes.Electrical, 9.84f, -27.66f, 12.29f, -29.15f),
                    ((SystemTypes)E.SubmergedCompatibility.SubmergedSystemTypes.Ballast, -8.36f, -40.06f, -9.44f, -41.55f),
                    ((SystemTypes)E.SubmergedCompatibility.SubmergedSystemTypes.LowerLobby, 5.71f, -38.68f, 8.79f, -38.3f)],
                _ => []
            };
            for (int k = 0; k < sites.Length; k++)
            {
                var (room, x, y, sx, sy) = sites[k];
                if (id == 3) (x, sx) = (-x, -sx); // EHR mirrors the Skeld bases for Dleks.
                // The native Fungle has no room collider at the Jungle
                // camp. EHR uses coordinates for that camp during grace.
                // ShipLayout has already checked FungleShipStatus, Lookout
                // and Mining Pit and excluded replacement maps.
                bool jungle = id == 5 && room == SystemTypes.Jungle;
                if (!jungle && !points.Exists(p => p.Room == (int)room &&
                    Math.Abs(p.X - x) < 9 && Math.Abs(p.Y - y) < 9)) continue;
                points.Add(new(116 + k, (int)room, "Bed" + BedColors[k], x, y, .53f));
                points.Add(new(110 + k, (int)room, "Start" + BedColors[k], sx, sy, .56f));
            }
        }

        private static void StopSignals(int stop, ref int axes, ref int lengths, ref int separating, ref int approach)
        {
            axes &= ~stop;
            separating &= ~stop;
            for (int i = 0; i < 4; i++)
                if ((stop & (1 << i)) != 0)
                {
                    lengths &= ~(15 << (4 * i));
                    approach &= ~(15 << (4 * i));
                }
        }

        private static readonly Regex ModeNumber = new(@"\b(\d{1,2})(?:\s*/\s*(\d{1,2}))?\b");
        private static readonly Regex AnswerLine = new(@"^[\s➡]*[A-E]:\s*(.{1,88})\s+\(([^()]{1,48})\)\s*$");
        private static readonly Regex GreenArrow = new(@"<(?:color=)?#00ff00(?:ff)?>([⬅⇅➡])", RegexOptions.IgnoreCase);
        private int brokenSeen;
        private string lastModeText;
        private long lastModeRound;
        private Playfield lastModeField, lastModeSource;
        private static string LocalName(Landmark spot) =>
            field.Provider is "Submerged" or "LevelImposter" || Enum.IsDefined(typeof(SystemTypes), (SystemTypes)spot.Room)
                ? E.Translator.GetString((SystemTypes)spot.Room) : "";

        // Read only the player's own rendered prompts. Keep freeform names
        // and full formatted messages out of the IPC view. For Quiz the
        // question comes from the public quiz screen, never the answer key.
        private long modeRetryAt;
        private Playfield PersonalField(PlayerControl p, bool meeting, Encounter[] nearby, Vector2 feet, float radius)
        {
            // A custom map can add unlabeled rooms or leave an EHR cue
            // unavailable during transitions. Keep ordinary observation alive.
            if (Environment.TickCount64 >= modeRetryAt)
            {
                try
                {
                    var visible = ReadModeScreen(p, meeting, nearby);
                    // The bulletin may be cached. A warning sprite can come
                    // into view or go behind a wall between any two frames.
                    if (visible.Cue != null && !meeting && !p.Data.IsDead && radius > 0 &&
                        (field.Mode == "NaturalDisasters" || E.Options.IntegrateNaturalDisasters.GetBool()) &&
                        EscapeWarning(feet, radius) is int escape)
                        return visible with { Cue = visible.Cue with { Escape = escape } };
                    return visible;
                }
                catch (Exception e)
                {
                    events?.LogWarning($"Local {field.Mode} prompt unavailable " + e.GetType().Name);
                    modeRetryAt = Environment.TickCount64 + 3000;
                    lastModeField = null;
                }
            }
            return field.Mode == "StopAndGo" ? field with
                { Cue = new ModeCue(Array.Empty<ModeGoal>(), StopAxes: 15) } : field;
        }

        private int? EscapeWarning(Vector2 feet, float radius)
        {
            // EHR broadcasts NaturalDisaster's countdown sprite to everyone.
            // Read only a spawned, still-counting-down marker in sight. Do
            // not consult future spawns, damage radii, targets or their IDs.
            int? direction = null;
            float closest = Math.Min(radius, 3.5f);
            foreach (var obj in E.CustomNetObject.AllObjects)
            {
                if (obj is not E.NaturalDisaster marker || !marker.SpawnTimer.IsRunning ||
                    !marker.playerControl || !marker.playerControl.NetTransform ||
                    marker.Position is { x: 50f, y: 50f }) continue;
                var there = marker.Position;
                var away = feet - there;
                float range = away.magnitude;
                if (!float.IsFinite(range) || range > closest ||
                    ((Vector2)marker.playerControl.transform.position - there).sqrMagnitude > 1 ||
                    !Line(feet, there, Constants.ShadowMask)) continue;
                closest = range;
                direction = ModeCue.EscapeSector(away.x, away.y);
            }
            return direction;
        }

        private Playfield ReadModeScreen(PlayerControl p, bool meeting, Encounter[] nearby)
        {
            if (field.Mode == "Standard" || meeting || p.Data.IsDead) return field;
            byte id = p.PlayerId;
            if (!E.Main.LastNotifyNames.TryGetValue((id, id), out var raw) ||
                string.IsNullOrEmpty(raw) || raw.Length > 4096) raw = "";
            if (lastModeSource == field && lastModeField != null && lastModeText == raw &&
                lastModeRound == layoutRound && field.Mode is not ("CaptureTheFlag" or "DoomTag" or "Quiz" or "HotPotato"))
                return lastModeField;
            var goals = new List<ModeGoal>();
            MindTurn mind = null;
            SnowHand snow = null;
            int[] shortcut = null;
            int stop = 0, target = -1, selection = -1;
            bool carrier = false;
            string question = "";
            string shown = Tags.Replace(raw, "");
            switch (field.Mode)
            {
                case "Snowdown":
                    string PowerUp(string item) => Tags.Replace(E.Translator.GetString("Snowdown.PowerUp." + item), "").Trim();
                    snow = SnowHand.Read(shown, [PowerUp("FillUp"), PowerUp("IncreaseCapacity"), PowerUp("FasterPickup")]);
                    if (snow != null && layoutRound == snowRound) snow = snow with { Thrown = ownThrows };
                    // Public starting options only. Hidden lobby settings are
                    // never recovered from a live player's private inventory.
                    if (snow != null && !E.Options.HideGameSettings.GetBool())
                    {
                        int Setting(int key, string name, int max) =>
                            E.OptionItem.FastOptions.TryGetValue(key, out var option) &&
                            option.Name == "Snowdown." + name && !option.IsCurrentlyHidden() &&
                            option.GetInt() is int value && value > 0 && value <= max ? value : 0;
                        snow = snow with
                        {
                            Capacity = Setting(69225004, "MaxCoinsInHandOption", 20),
                            Interval = Setting(69225002, "SnowballGainFrequencyOption", 30)
                        };
                    }
                    break;
                case "StopAndGo":
                    stop = 15;
                    foreach (Match match in GreenArrow.Matches(raw))
                        stop &= ~(match.Groups[1].Value switch { "⬅" => 1, "➡" => 2, "⇅" => 12, _ => 0 });
                    break;
                case "HideAndSeek":
                    // Count only the red/yellow squares in this guest's own
                    // five-segment meter. It does not reveal who is nearby.
                    foreach (string row in shown.Split('\n'))
                    {
                        string bar = row.Trim();
                        if (bar.Length == 5 && bar.All(c => c is '■' or '□'))
                            selection = bar.Count(c => c == '■');
                    }
                    break;
                case "HotPotato":
                    string hint = Tags.Replace(E.Translator.GetString("HotPotato_HoldingNotify"), "").Trim();
                    carrier = (hint.Length > 0 && shown.Contains(hint)) || shown.Contains('♨');
                    if (carrier)
                    {
                        // Cyan means previous holder. Compare only labels
                        // visible in this player's current line of sight.
                        foreach (var q in nearby)
                        {
                            if (!q.Visible || q.Id is < 0 or > 14 || q.Color < 0) continue;
                            var name = GameData.Instance.GetPlayerById((byte)q.Id)?.DefaultOutfit?.PlayerName;
                            if (NameTone((byte)q.Id, id, name) != "00ffff") continue;
                            target = q.Id;
                            break;
                        }
                    }
                    selection = ModeCue.PotatoDisplay(shown,
                        Tags.Replace(E.Translator.GetString("HotPotato_TimeLeftSuffix"), "").Trim(), carrier);
                    break;
                case "NaturalDisasters":
                {
                    // This is the bulletin EHR prints above every survivor.
                    // Only act on a bulletin present in this player's own HUD.
                    var bulletin = Tags.Replace(GM.NaturalDisasters.SuffixText ?? "", "").Trim();
                    if (bulletin.Length is 0 or > 2000 || !shown.Contains(bulletin, StringComparison.Ordinal)) break;
                    string Prefix(string key) => Tags.Replace(E.Translator.GetString(key), "").Split('{')[0].Trim();
                    string standing = Prefix("AvailableBuildings"), ruined = Prefix("CollapsedBuildings");
                    string storm = Prefix("OngoingThunderstorm");
                    string list = bulletin.Split('\n')[0].Trim();
                    bool available = standing.Length > 0 && list.StartsWith(standing, StringComparison.Ordinal);
                    bool collapsed = ruined.Length > 0 && list.StartsWith(ruined, StringComparison.Ordinal);
                    bool thunder = storm.Length > 0 && bulletin.Contains(storm, StringComparison.Ordinal);
                    if (!available && !collapsed && !thunder) break;
                    selection = thunder ? 1 : 0;
                    foreach (var place in field.Places)
                    {
                        if (goals.Count >= 16) break;
                        if ((SystemTypes)place.Room is SystemTypes.Hallway or SystemTypes.Outside or
                            SystemTypes.Decontamination2 or SystemTypes.Decontamination3) continue;
                        var label = Tags.Replace(E.Translator.GetString(((SystemTypes)place.Room).ToString()), "");
                        if (string.IsNullOrWhiteSpace(label)) continue;
                        bool listed = list.Contains(label, StringComparison.OrdinalIgnoreCase);
                        if (available && !listed || collapsed && listed) continue;
                        goals.Add(new(place.Id));
                    }
                    break;
                }
                case "BedWars":
                {
                    string grace = Tags.Replace(E.Translator.GetString("Bedwars.GracePeriod"), "").Trim();
                    int own = Array.IndexOf(BedColors, (int)p.Data.DefaultOutfit.ColorId);
                    if (lastModeRound != layoutRound) brokenSeen = 0;
                    if (own < 0 || shown.Length == 0) break;
                    if (grace.Length > 0 && shown.Contains(grace, StringComparison.Ordinal)) selection = 1;
                    else if (shown.Contains('♥'))
                    {
                        selection = 0;
                        // Remember only public notifications delivered to this
                        // guest. The server's private list of beds is off limits.
                        string loss = Tags.Replace(E.Translator.GetString("Bedwars.BedStatus.EnemyBroken"), "").Trim();
                        if (loss.Contains("{0}"))
                        {
                            string[] teams = ["Blue", "Yellow", "Red", "Green"];
                            for (int i = 0; i < teams.Length; i++)
                            {
                                if (i == own || (brokenSeen & (1 << i)) != 0) continue;
                                string name = Tags.Replace(E.Translator.GetString("Bedwars." + teams[i] + "Team"), "").Trim();
                                if (name.Length == 0 || !shown.Contains(loss.Replace("{0}", name), StringComparison.Ordinal)) continue;
                                brokenSeen |= 1 << i;
                                selection = 2 + i;
                            }
                        }
                    }
                    else break; // Lobby colours can still be present before base assignment.
                    foreach (var site in field.Places)
                        if (site.Id is >= 116 and <= 119 && (site.Id == 116 + own) == (selection == 1) &&
                            (brokenSeen & (1 << (site.Id - 116))) == 0) goals.Add(new(site.Id));
                    break;
                }
                case "CaptureTheFlag":
                    carrier = GM.CaptureTheFlag.IsCarrier(id);
                    int team = p.Data.DefaultOutfit.ColorId;
                    if (team is 1 or 5 && field.Places.Any(a => a.Id == 120))
                        goals.Add(new((team == 1) == carrier ? 120 : 121));
                    break;
                case "Deathrace":
                {
                    string next = ModeCue.RaceGate(shown);
                    if (next.Length == 0) break;
                    string RaceText(string key) => Tags.Replace(E.Translator.GetString("Deathrace." + key), "").Trim();
                    if (next == RaceText("CoordinateCheck"))
                    {
                        var markers = field.Places.Where(spot => spot.Id is >= 110 and <= 112 &&
                            ModeCue.RaceMarker(shown, RaceText("CoordinateCheckInfo." + spot.Room))).ToArray();
                        if (markers.Length == 1) goals.Add(new(markers[0].Id));
                    }
                    else if (!Named(next))
                    {
                        // EHR prints the enum's string key on this screen.
                        foreach (var spot in field.Places)
                            if (spot.Id < 110 && Tags.Replace(E.Translator.GetString(((SystemTypes)spot.Room).ToString()), "")
                                .Trim() == next) { goals.Add(new(spot.Id)); break; }
                    }
                    if (goals.Count == 1 && field.Provider == "Stock" && field.Map == 1 &&
                        RaceText("VentUse") is { Length: > 0 } allowed && shown.Contains(allowed, StringComparison.Ordinal))
                    {
                        var room = (SystemTypes)field.Places.First(x => x.Id == goals[0].Place).Room;
                        shortcut = room switch
                        {
                            SystemTypes.MedBay or SystemTypes.Balcony => [1, 8],
                            SystemTypes.Office or SystemTypes.Laboratory => [4, 5],
                            _ => null
                        };
                    }
                    selection = 0;
                    string[] names = ["Smoke", "Taser", "EnergyDrink", "Grenade", "Ice"];
                    const string icons = "♨〄∂♁☃";
                    for (int i = 0; i < names.Length; ++i)
                        if (shown.Contains(icons[i]) && RaceText("PowerUpInfo." + names[i]) is { Length: > 0 } tip &&
                            tip.Contains("{0}") && shown.Contains(tip.Replace("{0}", icons[i].ToString()),
                                StringComparison.Ordinal))
                        {
                            selection = i + 1;
                            break;
                        }
                    break;
                }
                case "RoomRush":
                    foreach (var item in shown.Split('\n', '|')) Named(item.Trim());
                    break;
                case "KingOfTheZones":
                {
                    var one = Tags.Replace(E.Translator.GetString("KOTZ.SuffixHelp.Zones.Single"), "").Trim();
                    var many = Tags.Replace(E.Translator.GetString("KOTZ.SuffixHelp.Zones.Plural"), "").Trim();
                    foreach (var item in shown.Split('\n', '|'))
                    {
                        string zone = ModeCue.ZoneLabel(item, one, many);
                        if (!Named(zone)) Named(ModeCue.WithoutTimer(zone));
                    }
                    break;
                }
                case "Mingle":
                    foreach (var line in shown.Split('\n'))
                    {
                        // EHR prints one bare timer after its list of rooms.
                        // Never infer counts when the host turned those off.
                        if (goals.Count > 0 && selection == -1 && int.TryParse(line.Trim(),
                            System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                            out int seconds)) selection = Math.Min(99, seconds);
                        int colon = line.IndexOf(':');
                        if (colon is < 1 or > 50) continue;
                        Match m = ModeNumber.Match(line[(colon+1)..]);
                        if (!m.Success) continue;
                        int count = m.Groups[2].Success ? int.Parse(m.Groups[1].Value) : -1;
                        int need = int.Parse(m.Groups[m.Groups[2].Success ? 2 : 1].Value);
                        if (count <= 15 && need is >= 1 and <= 15) Named(line[..colon].Trim(), need, count);
                    }
                    break;
                case "Quiz":
                    var quiz = GM.Quiz.GetSuffix(p);
                    if (!string.IsNullOrEmpty(quiz) && quiz.Length <= 2300)
                    {
                        if (ModeCue.QuizArena(quiz, E.Translator.GetString("Quiz.Notify.FFAOngoing")) is string hints)
                        {
                            selection = 1;
                            foreach (var area in Tags.Replace(hints, "").Split(',')) Named(area.Trim());
                            break;
                        }
                        foreach (var line in Tags.Replace(quiz, "").Split('\n'))
                        {
                            Match m = AnswerLine.Match(line);
                            if (m.Success)
                                Named(m.Groups[2].Value.Trim(), count: line.TrimStart().StartsWith("➡", StringComparison.Ordinal) ? 1 : 0,
                                    answer: Clean(m.Groups[1].Value, 80));
                            // Only the visible countdown below the answer rows.
                            // A number in the question is never a deadline.
                            else if (goals.Count >= 2 && selection == -1 && question.Length > 0 &&
                                int.TryParse(line.Trim(), System.Globalization.NumberStyles.None,
                                    System.Globalization.CultureInfo.InvariantCulture, out int remaining))
                                selection = Math.Min(99, remaining);
                            else if (goals.Count == 0 && question.Length < 184)
                                question = Clean(question + " " + line, 184);
                        }
                        if (goals.Count < 2) question = "";
                    }
                    break;
                case "DoomTag":
                    var marker = ModeCue.TagPrompt(shown, E.Translator.GetString("Target"));
                    selection = marker.Sector;
                    if (marker.Name.Length == 0) break;
                    // Only a target already in view can receive the marker.
                    foreach (var q in nearby)
                    {
                        if (!q.Visible || q.Id is < 0 or > 14 || q.Color < 0) continue;
                        string name = GameData.Instance.GetPlayerById((byte)q.Id)?.DefaultOutfit?.PlayerName;
                        if (string.IsNullOrWhiteSpace(name) || name.Length > 32 || name.Contains('<')) continue;
                        if (!string.Equals(name, marker.Name, StringComparison.Ordinal)) continue;
                        if (target != -1) { target = -1; break; }
                        target = q.Id;
                    }
                    break;
                case "TheMindGame":
                {
                    string Text(string suffix) => Tags.Replace(E.Translator.GetString("TMG.Suffix." + suffix), "").Trim();
                    string[] rows = shown.Split('\n');
                    int pick = MindTurn.Read(rows, Text("YourPick"));
                    int bid = MindTurn.Read(rows, Text("YourBid"));
                    int lot = MindTurn.Read(rows, Text("AuctionValue"));
                    int money = MindTurn.Read(rows, Text("Points"));
                    if (pick is >= 1 and <= 15 && bid < 0)
                    {
                        mind = new MindTurn("pick");
                        selection = pick;
                    }
                    else if (lot is >= 1 and <= 10 && money is >= 0 and <= 102 && bid >= 0 && bid <= money && pick < 0)
                    {
                        mind = new MindTurn("bid", money, lot);
                        selection = bid;
                    }
                    else if (Text("BuyItemHint") is { Length: > 0 } shopHint && shown.Contains(shopHint))
                        mind = new MindTurn("shop");
                    break;
                }
            }
            lastModeSource = field;
            lastModeText = raw;
            lastModeRound = layoutRound;
            return lastModeField = field with
            {
                Cue = new ModeCue(goals.ToArray(), stop, carrier, target, question, selection, mind, Shortcut: shortcut, Snow: snow)
            };

            static string Clean(string s, int max)
            {
                var value = new string(s.Where(c => !char.IsControl(c) && c is not ('<' or '>' or '\\')).Take(max).ToArray());
                return value.Trim();
            }
            bool Named(string label, int need = 0, int count = -1, string answer = "")
            {
                if (label.Length == 0 || goals.Count >= 16) return false;
                if (field.Mode == "Quiz" && field.Provider == "Stock" && field.Map is 0 or 2 or 3 &&
                    string.Equals(label, E.Translator.GetString(SystemTypes.Outside), StringComparison.OrdinalIgnoreCase))
                {
                    if (!Array.Exists(field.Places, p => p.Id == 109)) return false;
                    if (!goals.Exists(g => g.Place == 109)) goals.Add(new(109, need, count, answer));
                    return true;
                }
                foreach (var place in field.Places)
                {
                    if (place.Id >= 110 || string.Compare(label, LocalName(place), StringComparison.OrdinalIgnoreCase) != 0)
                        continue;
                    if (!goals.Exists(g => g.Place == place.Id)) goals.Add(new(place.Id, need, count, answer));
                    return true;
                }
                return false;
            }
        }
    }
}
