using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using UnityEngine;
using E = global::EHR;
using Host = global::EHR.Main;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        private static readonly Dictionary<Type, int> hooks = new();
        private static readonly string[] handlers = {
            "OnCheckMurder", "OnPet", "OnEnterVent", "OnExitVent", "OnShapeshift", "OnVanish",
            "OnJudge", "OnMeetingShapeshift", "OnVote", "OnSabotage", "CheckReportDeadBody",
            "OnTaskComplete", "OnReportDeadBody", "OnCheckMurderAsTarget", "OnMurder", "OnCheckPlayerPosition"
        };
        private static int OwnHooks(E.PlayerState state)
        {
            var type = state.Role.GetType();
            if (hooks.TryGetValue(type, out int value)) return value;
            foreach (var method in type.GetMethods())
            {
                int index = Array.IndexOf(handlers, method.Name);
                if (index >= 0 && method.DeclaringType != typeof(E.Roles.RoleBase)) value |= 1 << index;
            }
            hooks[type] = value;
            return value;
        }

        private static readonly string[] statusWords = {
            "warning", "ready", "danger", "immune", "shield", "protected", "blocked", "frozen", "poison",
            "infect", "recruit", "target", "marked", "deliver", "arson", "ignite", "douse", "explode", "bomb",
            "kill", "assist", "guard", "revive", "sacrifice", "reveal", "vent", "press", "timer", "time left",
            "win", "pet to", "charged", "check", "tracking", "cooldown", "available", "steal", "trap", "craft",
            "potion", "freeze", "teleport", "alert", "stolen", "task", "vote", "meeting", "report", "active",
            "mode", "attack", "place", "detonate", "bind", "activated", "defend", "next", "complete", "done",
            "hunt", "berserk", "collect", "soul", "speed", "curse", "switch", "judge", "convert", "help", "hack",
            "investigate", "suspicious", "reviving", "exposed", "body", "emergency", "use", "run", "eat", "starve",
            "knight", "shield", "order", "slow", "cool", "temperature", "overheat", "axe", "sword", "weapon",
            "frost", "encourage", "speed", "doors", "alert", "bullets", "bomb", "harvest", "plant", "auditing",
            "revive", "reviving", "lights", "arrow", "money", "milk", "rain", "mode", "sabotage", "spells",
            "hex", "detonate", "spell", "rampage", "mark", "trap", "plague", "enrage", "quarry", "card",
            "shoot", "sniper", "shielded", "charged", "shield", "trigger", "threat", "tired", "frame",
            "oxygen", "freeze", "curse", "company", "choose", "upgrade", "bonus", "door", "adm",
            "point", "tax", "shop", "drink", "lens", "spin", "risk", "ingredient", "recipe", "grenade",
            "camera", "vitals", "doom", "switch", "web", "silence", "hunt", "cursed", "bombs", "ghost",
            "potion", "boost", "shot", "fire", "harvest", "sword", "reporting", "negotiat", "jail", "realm",
            "tornado", "hurt", "death", "skill", "curse", "sus", "hot", "equipment", "portal", "strafe"
        };
        private static readonly Regex Clock = new(@"\b(\d{1,3})\s*(?:s|seconds?)\b", RegexOptions.IgnoreCase);
        // StopAndGo.Counter draws a separate green arrow and timer. Refuse
        // the two final seconds as well as a yellow/red or hidden timer.
        private static readonly Regex Green = new(
            @"#00ff00(?:ff)?>●</color>\s*<font[^>]{0,144}>\s*<(?:color=)?#00ff00(?:ff)?>\s*(\d{1,3})\s*</color>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Word = new(@"^[A-Z_][a-z_]{1,13}$", RegexOptions.CultureInvariant);
        private static readonly Dictionary<string, E.CustomRoles> titles = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Func<E.CustomRoles, E.CustomRoleTypes> classify =
            typeof(Host).Assembly.GetType("EHR.CustomRolesHelper").GetMethod("GetCustomRoleTypes",
                new[] { typeof(E.CustomRoles) }).CreateDelegate<Func<E.CustomRoles, E.CustomRoleTypes>>();
        private static readonly Regex Tags = new("<[^>]{1,128}>", RegexOptions.CultureInvariant);
        private static readonly Regex Ratios = new(@"\b(\d{1,2})\s*/\s*(\d{1,2})\b", RegexOptions.CultureInvariant);
        private static string Display(byte target, byte recipient)
        {
            if (!Host.LastNotifyNames.TryGetValue((target, recipient), out string raw) ||
                !RenderedName.Readable(raw)) return "";
            return Tags.Replace(raw, "");
        }

        // Only signs that are actually in this recipient's rendered text.
        // Identity may be compared privately, but no other player's text, name,
        // private role or internal status is included in the output.
        private static VisibleSign Sign(byte id, PlayerControl p, OwnPowers powers, string self, bool meeting = false,
            bool fallen = false)
        {
            var shown = Display(id, p.PlayerId);
            if (shown == "") return null;
            var other = GameData.Instance.GetPlayerById(id);
            if (!other || other.Disconnected || !other.Object || other.Object.Pointer == p.Pointer) return null;
            string marks = "";
            foreach (char glyph in "♥♦§●▲△○✚◆★♤☠■◀◇✖✘◉⌆†⚠✓⊗✿♠♧◈")
                if (shown.IndexOf(glyph) >= 0) marks += glyph;
            bool danger = false, friend = false, designated = false;
            string title = "", clue = "";
            if (powers.Role == "Decryptor")
                foreach (var part in shown.Split('\n'))
                {
                    string letters = part.Trim();
                    if (letters != other.DefaultOutfit.PlayerName && Regex.IsMatch(letters, @"\A[A-Z]( [A-Z]){1,26}\z"))
                        clue = letters.Replace(" ", "");
                }
            if (powers.Role == "NoteKiller")
                foreach (var part in shown.Split('\n'))
                {
                    var s = part.Trim();
                    if (Word.IsMatch(s) && s != other.DefaultOutfit.PlayerName &&
                        (s.Contains('_') || s != E.Utils.GetRoleName(E.CustomRoles.Crewmate))) clue = s;
                }
            if (powers.Role is "DoomTagPlayer" or "BountyHunter" or "HeadHunter" or "Postman" or "Bargainer" or "Rogue" or
                "SoulHunter" or "Quarry" or "EvilTracker" or "Innocent" or "QuizMaster")
            {
                string name = other.DefaultOutfit.PlayerName;
                string prefix = powers.Role switch
                {
                    "Postman" => @"(?:Target:\s*|Your new target is\s+)",
                    "Rogue" => @"Objective:\s*Kill\s+",
                    _ => @"(?<![\p{L}\p{N}])"
                };
                string end = powers.Role is "Postman" or "Rogue" ?
                    @"(?=\s*(?:[→↗↑↖←↙↓↘●.]|\r?\n|$))" : @"(?![\p{L}\p{N}])";
                if (name != null && name.Length is >= 2 and <= 32 && name.IndexOf('<') < 0 &&
                    Regex.IsMatch(self, prefix + Regex.Escape(name) + end,
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) designated = true;
            }
            if (!p.Data.IsDead && E.Utils.KnowsTargetRole(p, other.Object))
            {
                // Check the displayed label too. In particular never unmask
                // a Trickster or reveal a role hidden by the meeting settings.
                string label = E.Utils.GetDisplayRoleName(p.PlayerId, id, true, false);
                if (!string.IsNullOrWhiteSpace(label) && shown.Contains(Tags.Replace(label, ""), StringComparison.Ordinal))
                {
                    // Classify the rendered title, never the underlying assignment.
                    if (titles.Count == 0)
                        foreach (var role in Enum.GetValues<E.CustomRoles>())
                        {
                            var displayName = E.Utils.GetRoleName(role);
                            if (!string.IsNullOrEmpty(displayName)) titles.TryAdd(displayName, role);
                        }
                    string pure = Tags.Replace(label, "").Trim();
                    if (titles.TryGetValue(pure, out var displayed) && pure != other.DefaultOutfit.PlayerName)
                    {
                        title = displayed.ToString();
                        var team = classify(displayed).ToString();
                        danger = team is "Impostor" or "Coven";
                        friend = team == "Crewmate";
                        if (powers.Role == "Predator" && self.Contains(pure, StringComparison.Ordinal)) marks += "!";
                    }
                }
            }
            string tone = NameTone(id, p.PlayerId, other.DefaultOutfit.PlayerName);
            string badge = Badge(powers, tone, meeting, fallen);
            if (meeting && fallen)
            {
                if (Array.IndexOf(powers.Modifiers, "Necroview") >= 0)
                    badge = tone switch
                    {
                        "8cffff" => "fallen-crew",
                        "ff1919" or "ff0000" or "7b3fbb" => "fallen-hostile",
                        "ffab1b" => "fallen-neutral",
                        _ => badge
                    };
                // Use the printed suffix only. No access to PlayerState's
                // private reason, its killer or an undisplayed body identity.
                if (powers.Role == "Doctor" || Array.IndexOf(powers.Modifiers, "Autopsy") >= 0)
                {
                    var cause = Regex.Match(shown, @"\((Bitten|Poisoned|Exploded|Revenge|Misfire|Suicide)\)(?=\s|$)");
                    if (cause.Success && other.DefaultOutfit.PlayerName?.Contains(cause.Value) != true)
                        badge = cause.Groups[1].Value is "Bitten" or "Poisoned" ? "delayed-end" : "other-end";
                }
            }
            if (powers.Role == "Simon" && Regex.IsMatch(shown,
                    @"(?:^|\n)\s*Must (?:not )?do instruction\s*(?:$|\n)", RegexOptions.IgnoreCase))
                badge = "instruction";
            if (badge is "designated" or "partner") designated = true;
            if (title == "" && !designated && marks.Length == 0 && clue == "" && badge == "") return null;
            return new VisibleSign(id, marks, danger, friend, designated, title, clue, badge);
        }

        private string lastHud, lastHudRole;
        private long lastHudLife;
        private string[] lastCues = Array.Empty<string>();
        private WorkshopHints workshop;
        private int[] images = Array.Empty<int>();
        private long imageRound;
        private int direction = -1, region, restricted, timerSeconds;
        private bool stopLight;

        private RoleSignals ReadRole(Room room, Registration registration, PlayerControl p,
            E.PlayerState state, OwnPowers powers, Encounter[] nearby, Debate meeting)
        {
            byte id = p.PlayerId;
            var text = Display(id, id);
            if (lastHud != text || lastHudRole != powers.Role || lastHudLife != life)
            {
                if (lastHudRole != powers.Role || lastHudLife != life) workshop = null;
                lastHudLife = life;
                lastHud = text;
                lastHudRole = powers.Role;
                var cues = new HashSet<string>();
                PersonalHints(powers.Role, text, cues);
                if (Array.IndexOf(powers.Modifiers, "Taskcounter") >= 0 &&
                    Host.LastNotifyNames.TryGetValue((id, id), out var progress) && progress is { Length: <= 4096 })
                {
                    // Only the recipient's coloured task counter qualifies. An
                    // obscured counter during comms cannot refresh an old hint.
                    var totals = Regex.Match(progress, @"<#00ffa5>(\d{1,3})</color><#ffffff>/(\d{1,3})</color>",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (totals.Success && int.TryParse(totals.Groups[1].Value, out int n) &&
                        int.TryParse(totals.Groups[2].Value, out int max) && max > 0 && n <= max && 5*n >= 4*max)
                        cues.Add("crew-close");
                }
                if (powers.Role == "Empress")
                {
                    bool support = ReferenceEquals(spellOwner, state.Role) && spellSwitches % 2 == 1;
                    cues.Add(support ? "support-spell" : "frost-spell");
                }
                if (powers.Role == "Chemist" && text.Length != 0 &&
                    Host.LastNotifyNames.TryGetValue((id, id), out string coloured) && coloured != null &&
                    coloured.Length <= 4096)
                    (workshop ??= new WorkshopHints()).Observe(text, coloured, cues);
                foreach (var term in statusWords)
                    if (text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) cues.Add(term);
                foreach (Match pair in Ratios.Matches(text))
                    if (pair.Groups[1].Value == pair.Groups[2].Value && pair.Groups[1].Value != "0") cues.Add("full");
                if (text.Contains('✓')) cues.Add("checkmark");
                if (text.Contains('♥')) cues.Add("partner");
                if (text.Contains('⚠')) cues.Add("alarm");
                if (text.Contains("100%")) cues.Add("full");
                if (text.Contains("0/")) cues.Add("empty");
                if (text.Contains("Allergy Level:")) cues.Add("allergy");
                if (text.Contains("must complete a task or kill")) cues.Add("deadline-now");
                if (text.Contains("▩")) cues.Add("clue");
                lastCues = new List<string>(cues).ToArray();
                direction = -1;
                if (powers.Role != "Chemist" && !Array.Exists(powers.Modifiers, x => x == "Blind"))
                    foreach (int arrow in "→↗↑↖←↙↓↘")
                        if (text.Contains((char)arrow)) { direction = "→↗↑↖←↙↓↘".IndexOf((char)arrow); break; }
                region = restricted = 0;
                bool tomb = Array.IndexOf(powers.Modifiers, "Entombed") >= 0;
                if (tomb || powers.Role is "RoomRusher" or "Rogue" or "Captain" or "Sentry" or "Gatekeeper")
                    for (int i = 1; i <= 14; ++i)
                    {
                        if (tomb)
                        {
                            string forbidden = E.Translator.GetString(((SystemTypes)i).ToString());
                            if (!string.IsNullOrWhiteSpace(forbidden) &&
                                (text.Contains("X " + forbidden) || text.Contains("can't enter " + forbidden)))
                            {
                                restricted = i;
                                continue;
                            }
                        }
                        string roomName = powers.Role == "Rogue"
                            ? E.Translator.GetString(((SystemTypes)i).ToString())
                            : E.Translator.GetString((SystemTypes)i);
                        if (!string.IsNullOrEmpty(roomName) && text.Contains(roomName, StringComparison.OrdinalIgnoreCase))
                            region = i;
                    }
                var clock = Clock.Match(text);
                timerSeconds = clock.Success ? int.Parse(clock.Groups[1].Value) : -1;
            }
            stopLight = !p.Data.IsDead && Array.IndexOf(powers.Modifiers, "Asthmatic") >= 0 &&
                (!Host.LastNotifyNames.TryGetValue((id, id), out string hud) || hud == null || hud.Length > 4096 ||
                 !int.TryParse(Green.Match(hud).Groups[1].Value, out int left) || left <= 2);
            var signs = new List<VisibleSign>();
            if (!p.Data.IsDead)
            {
                if (meeting != null)
                {
                    foreach (var row in meeting.Players)
                        if (!row.Disconnected && row.Id != id && row.Color >= 0 &&
                            Sign((byte)row.Id, p, powers, text, true, row.Dead) is { } sign)
                            signs.Add(sign);
                }
                else foreach (var q in nearby)
                    if (q.Id >= 0 && Sign((byte)q.Id, p, powers, text) is { } sign) signs.Add(sign);
            }
            else if (powers.Ghost == "EvilSpirit" && meeting == null && E.Options.GhostCanSeeOtherRoles.GetBool())
            {
                // Only a summoner title actually printed to this ghost, on a
                // visible player. No death log or spectator roster lookup.
                string title = E.Utils.GetRoleName(E.CustomRoles.Spiritcaller);
                if (!string.IsNullOrWhiteSpace(title))
                    foreach (var q in nearby)
                    {
                        if (q.Id < 0 || !q.Targetable) continue;
                        string shown = Display((byte)q.Id, id);
                        int split = shown.IndexOf('\n');
                        if (split > 0 && shown.Substring(0, split).Trim() == title)
                            signs.Add(new VisibleSign(q.Id, "", false, false, false, "", "", "summoner"));
                    }
            }
            if (room.Round != imageRound)
            {
                imageRound = room.Round;
                images = Array.Empty<int>();
            }
            if (powers.Basis == "SpiritGuide" && p.Data.IsDead && images.Length == 0 &&
                p.Data.Role?.TryCast<SpiritGuideRole>() is { } guide && guide.possibleSprites != null)
            {
                var available = new List<int>();
                for (int i = 0; i < guide.possibleSprites.Count && i < 255; ++i)
                    if (guide.possibleSprites[i]) available.Add(i);
                var choice = new List<int>();
                while (available.Count > 0 && choice.Count < 6)
                {
                    int at = System.Random.Shared.Next(available.Count);
                    choice.Add(available[at]);
                    available.RemoveAt(at);
                }
                images = choice.ToArray();
            }
            int done = 0, total = 0;
            if (p.Data.Tasks != null)
                foreach (var task in p.Data.Tasks)
                    if (task != null) { ++total; if (task.Complete) ++done; }
            bool blocked = Access.Blocked(p);
            var panel = ObserveInstrument(room, registration, p, powers, nearby, blocked, done);
            bool petButton = Access.PetSkill(state.MainRole) ||
                powers.Pet && field?.Mode == "Snowdown" && powers.Role == "SnowdownPlayer" ||
                powers.Pet && field?.Mode == "BedWars" && powers.Role == "BedWarsPlayer" ||
                powers.Pet && powers.Role is "Wizard" or "Empress" or "Chemist" && (OwnHooks(state) & 2) != 0;
            return new RoleSignals(OwnHooks(state), Access.PetAttack(p), petButton,
                Access.VoteSelector(state.MainRole), blocked, text.Contains('♤'), done, total, lastCues,
                signs.ToArray(), panel, images, JudgeRole.MINIMUM_OVERRULE_NONCE, direction, region, restricted,
                timerSeconds, stopLight, powers.Basis == "Judge" && !p.Data.IsDead && meeting != null &&
                total > 0 && done >= Math.Ceiling(total * Math.Clamp(powers.Options.JudgeThreshold > 1 ?
                    powers.Options.JudgeThreshold / 100f : powers.Options.JudgeThreshold, 0f, 1f)));
        }

        private int lastSerial, tracked = -1, taskCharge, battery;
        private long instrumentRound, finishAt, nextAt, visibleAt, refreshAt;
        private Guid user;
        private string instrumentRole;
        private int bearing;
        private uint trackedControl;
        private InstrumentDisplay ObserveInstrument(Room room, Registration req, PlayerControl p,
            OwnPowers own, Encounter[] nearby, bool blocked, int done)
        {
            if (instrumentRound != room.Round || user != req.Actor.Owner || own.Role != instrumentRole)
            {
                instrumentRound = room.Round;
                instrumentRole = own.Role;
                user = req.Actor.Owner;
                lastSerial = taskCharge = 0;
                tracked = -1;
                finishAt = nextAt = visibleAt = 0;
                battery = (int)(own.Options.VitalBattery * 1000);
            }
            long now = room.Tick;
            bool tablet = own.Basis == "Scientist";
            bool tracker = own.Basis == "Tracker";
            if (!(tablet || tracker) ||
                p.Data.IsDead || room.Phase != RoomPhase.Playing || blocked || p.inVent ||
                E.Utils.IsActive(SystemTypes.Comms))
            {
                finishAt = 0;
                return null;
            }
            if (tablet && taskCharge < done) { taskCharge = done; battery = (int)(own.Options.VitalBattery * 1000); }
            if (req.Serial > lastSerial && req.Instrument > 0 && now >= nextAt && now > finishAt)
            {
                lastSerial = req.Serial;
                if (tablet && req.Instrument == 1 && battery >= 600)
                {
                    int ms = Math.Min(battery, 1300);
                    visibleAt = now;
                    finishAt = now + ms;
                    battery -= ms;
                    nextAt = finishAt + (long)(own.Options.VitalDelay * 1000);
                }
                if (tracker && req.Instrument >= 2 && own.Options.TrackDuration > 0)
                {
                    var q = Array.Find(nearby, x => x.Id == req.Instrument - 2 && x.Targetable && x.Distance <= 1.5f);
                    if (q != null)
                    {
                        tracked = q.Id;
                        trackedControl = q.Control;
                        bearing = -1;
                        visibleAt = refreshAt = now + (long)(own.Options.TrackDelay * 1000);
                        finishAt = visibleAt + (long)(own.Options.TrackDuration * 1000);
                        nextAt = finishAt + (long)(own.Options.TrackCooldown * 1000);
                    }
                }
            }
            if (now < visibleAt || now >= finishAt || req.Serial != lastSerial || req.Instrument == 0) return null;
            if (tablet)
            {
                var down = new List<int>();
                foreach (var info in GameData.Instance.AllPlayers)
                    if (info && !info.Disconnected && info.IsDead) down.Add(RenderedBodyColor(info));
                down.Sort(); // The UI shows suits, never a private player ordering.
                return new InstrumentDisplay(lastSerial, "vitals", -1, down.ToArray(), (int)(finishAt - now));
            }
            if (!tracker || tracked < 0) return null;
            var target = GameData.Instance.GetPlayerById((byte)tracked);
            if (!target || !target.Object || target.Disconnected || target.Object.NetId != trackedControl ||
                target.Object.shouldAppearInvisible || Host.Invisible.Contains((byte)tracked)) return null;
            if (now >= refreshAt)
            {
                var d = target.Object.GetTruePosition() - p.GetTruePosition();
                bearing = ((int)Math.Round(Math.Atan2(d.y, d.x) * 4 / Math.PI) + 8) % 8;
                refreshAt = now + Math.Max(1000, (long)(own.Options.TrackDelay * 1000));
            }
            return new InstrumentDisplay(lastSerial, "tracker", bearing, Array.Empty<int>(), (int)(finishAt - now));
        }
    }
}
