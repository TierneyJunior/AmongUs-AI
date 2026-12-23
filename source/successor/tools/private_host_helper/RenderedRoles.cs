using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using E = global::EHR;
using Host = global::EHR.Main;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        private static string NameTone(byte target, byte audience, string expected) =>
            Host.LastNotifyNames.TryGetValue((target, audience), out var raw)
                ? RenderedName.Tone(raw, expected) : "";

        private static string Badge(OwnPowers own, string tone, bool meeting, bool fallen)
        {
            if (tone.Length != 6) return "";
            bool Is(E.CustomRoles role) => string.Equals(
                E.Utils.GetRoleColorCode(role).TrimStart('#'), tone, StringComparison.OrdinalIgnoreCase);
            bool red = tone is "ff0000" or "ff1919" ||
                string.Equals(Host.ImpostorColor.TrimStart('#'), tone, StringComparison.OrdinalIgnoreCase);
            string role = own.Role;
            bool Has(string name) => Array.IndexOf(own.Modifiers, name) >= 0;
            // These are hints rendered to this recipient, not a membership query.
            // After conversion the role's old team colour can mean something else.
            if (tone != "ffffff")
            {
                if (Has("Charmed") && (Is(E.CustomRoles.Charmed) || Is(E.CustomRoles.Cultist)) ||
                    Has("Contagious") && (Is(E.CustomRoles.Contagious) || Is(E.CustomRoles.Virus)) ||
                    Has("Entranced") && (Is(E.CustomRoles.Entranced) || Is(E.CustomRoles.Siren)) ||
                    Has("Undead") && (Is(E.CustomRoles.Undead) || Is(E.CustomRoles.Necromancer) ||
                        Is(E.CustomRoles.Deathknight)) ||
                    Has("Madmate") && red) return "cohort";
                if (role is "Jackal" or "Sidekick" && (Is(E.CustomRoles.Jackal) || Is(E.CustomRoles.Sidekick)) ||
                    own.Faction == "Coven" && Is(E.CustomRoles.Entranced) ||
                    (own.Faction == "Impostor" || role is "Renegade" or "Hypocrite" or "Crewpostor" or
                        "Parasite" or "Convict") && red) return "friendly";
                if (role == "Traitor" && red) return "rival";
                if (role == "Visionary" && tone is "7b3fbb" or "ffab1b") return "rival";
                if (role == "Visionary" && tone == "8cffff") return "revealed-crew";
            }
            if (tone == "000000")
            {
                if (role is "Executioner" or "HeadHunter" or "BountyHunter" or "Hitman" or "QuizMaster" or
                    "Augmenter") return "designated";
                if (role == "Lawyer") return "partner";
                if (role == "Socialite") return "invited";
                if (role is "Silencer" or "PlagueBearer" or "Tyrant" or "Slenderman" or "Beehive" or "Dad" or
                    "Wasp" or "Poache" or "Reaper" or "Dreamweaver" or "Banshee" or "Illusionist" or
                    "Retributionist" or "Seamstress" or "Spirit" or "Starspawn" or "Wyrd" or "Investor" or
                    "Stealth") return "marked";
            }
            if (role == "Psychic" && meeting && red) return "shortlist";
            if (role == "Spy" && tone == "ba4a00") return "suspect";
            if (role == "Pyromaniac" && tone == "ba4a00") return "doused";
            if (role == "Snitch" && Array.IndexOf(own.Modifiers, "Madmate") < 0 &&
                red) return "suspect";
            if (role == "Mastermind" && (tone == "00ffa5" || Is(E.CustomRoles.Arsonist))) return "marked";
            if (role == "Kamikaze" && Is(E.CustomRoles.Electric)) return "marked";
            if (role == "Monarch" && Is(E.CustomRoles.Knighted)) return "marked";
            if (role == "Postman" && Is(E.CustomRoles.Postman) ||
                role == "SoulHunter" && Is(E.CustomRoles.SoulHunter) ||
                role is "Deathknight" or "Necromancer" && Is(E.CustomRoles.Deathknight))
                return "designated";
            if (role is "Crewpostor" or "Hypocrite" or "Renegade" && red ||
                role == "Gangster" && Is(E.CustomRoles.Madmate) ||
                role == "Cultist" && Is(E.CustomRoles.Charmed) ||
                role == "Siren" && Is(E.CustomRoles.Entranced) ||
                role is "Necromancer" or "Deathknight" && Is(E.CustomRoles.Undead) ||
                role == "Virus" && Is(E.CustomRoles.Contagious) ||
                role == "Spiritcaller" && Is(E.CustomRoles.EvilSpirit)) return "friendly";
            if (role is "Aid" or "Socialite" or "Mycologist" or "Hookshot" or "Glitch" &&
                Enum.TryParse<E.CustomRoles>(role, out var main) && Is(main)) return "marked";
            // A player can notice a highlighted name without knowing why it
            // changed. Only use this recipient's rendered, exact name match.
            // Existing role-specific signs and fallen-player rules take priority.
            return meeting && !fallen && red ? "red-name" : "";
        }

        private static readonly Regex Count = new(@"(?<symbol>[❖Θ♳⁂☀○])\s*(?<n>-?\d{1,3})",
            RegexOptions.CultureInvariant);
        private static readonly string[] Recipes = { "Gun", "Shield", "Prediction", "Portal", "Lantern",
                                                     "Wrench", "Proxy", "RNG" };
        private static void CraftInfo(string text, ISet<string> cues)
        {
            // First row contains inventory, second contains the selected costs.
            // Entering the crafting menu is not a successful craft.
            var stock = new Dictionary<char, int>();
            foreach (var line in text.Split('\n'))
            {
                bool selected = false;
                foreach (var recipe in Recipes)
                {
                    var name = Tags.Replace(E.Translator.GetString("AdventurerGun." + recipe), "");
                    if (name.Length == 0 || !line.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (line.Contains("Crafted Weapon", StringComparison.OrdinalIgnoreCase))
                        cues.Add("crafted-" + recipe.ToLowerInvariant());
                    if (!line.Contains(name + ":", StringComparison.OrdinalIgnoreCase)) continue;
                    selected = true;
                    cues.Add("craft-menu");
                    cues.Add("recipe-" + recipe.ToLowerInvariant());
                }
                var entries = Count.Matches(line);
                if (entries.Count == 0 || !selected && entries.Count != 6) continue;
                var ready = true;
                foreach (Match m in entries)
                {
                    char symbol = m.Groups["symbol"].Value[0];
                    if (!int.TryParse(m.Groups["n"].Value, out int number)) { ready = false; continue; }
                    if (!selected) stock[symbol] = number;
                    else if (!stock.TryGetValue(symbol, out int available) || available < number) ready = false;
                }
                if (ready && selected) cues.Add("affordable");
            }
            // EHR 8.0.3 sorts affordable recipes first. Only open the menu
            // when the displayed stock can buy at least one real item. The
            // selected price still has to pass, since recipes can be disabled.
            if (stock.Count != 6) return;
            int tasks = stock['❖'];
            if (tasks >= 3 || stock['Θ'] >= 2 ||
                tasks >= 1 && (stock['♳'] >= 1 || stock['☀'] >= 1 || stock['○'] >= 2))
                cues.Add("materials");
        }

        private static void PersonalEconomy(string role, string text, ISet<string> cues)
        {
            // The shop is named in this player's own suffix. Resolve the printed
            // name against public map objects, never a role instance or seed list.
            if (role == "Dad")
            {
                var store = Regex.Match(text, @"The shop is at the\s+([^\r\n]+)", RegexOptions.IgnoreCase);
                if (store.Success && ShipStatus.Instance)
                {
                    string shown = store.Groups[1].Value.Trim();
                    int found = -1;
                    foreach (var v in ShipStatus.Instance.AllVents)
                    {
                        if (!v || v.Id is < 0 or > 254 || !string.Equals(shown, v.name, StringComparison.Ordinal)) continue;
                        if (found >= 0) { found = -1; break; }
                        found = v.Id;
                    }
                    if (found >= 0) cues.Add("dad-vent-" + found);
                }
                if (text.Contains("Alcohol level:", StringComparison.OrdinalIgnoreCase)) cues.Add("dad-low");
                if (text.Contains("Selected ability: Going For Milk", StringComparison.OrdinalIgnoreCase))
                    cues.Add("dad-milk");
                if (text.Contains("Selected ability: Super Vision", StringComparison.OrdinalIgnoreCase))
                    cues.Add("dad-vision");
                if (text.Contains("Vent to buy", StringComparison.OrdinalIgnoreCase))
                {
                    cues.Add("dad-here");
                    if (Regex.IsMatch(text, @"Vent to buy\s+[1-9]\d*(?:[.,]\d+)?\s+alcohol", RegexOptions.IgnoreCase))
                        cues.Add("dad-buy");
                }
            }
            if (role == "Bargainer")
            {
                var menu = Regex.Match(text, @"\[Shop\]\s*Selected:\s*(No Item|Energy Drink|Lens Of Truth|Band Aid)\s*\((\d{1,3})\)",
                                       RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (menu.Success)
                {
                    string item = menu.Groups[1].Value.ToLowerInvariant().Replace(' ', '-');
                    cues.Add("in-shop");
                    cues.Add("offer-" + item);
                    cues.Add("price-" + menu.Groups[2].Value);
                }
                if (text.Contains('♨')) cues.Add("owned-energy-drink");
                if (text.Contains('☀')) cues.Add("owned-lens-of-truth");
                if (text.Contains('♥')) cues.Add("owned-band-aid");
            }
            if (role == "Farmer")
            {
                var seed = Regex.Match(text, @"\bto plant (wheat|apple|blueberry|carrot|potato|tomato) seed\b",
                                       RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (seed.Success) cues.Add("seed-" + seed.Groups[1].Value.ToLowerInvariant());
                var count = Regex.Match(text, @"(\d{1,2}) more seeds in store");
                if (count.Success) cues.Add("seeds-" + count.Groups[1].Value);
            }
        }

        private static void PatrolHints(string text, ISet<string> cues)
        {
            string[] boosts = { "Cooldown", "Range", "Sabotage", "Speed", "Vent", "Vision" };
            var lines = text.Split('\n');
            for (int id = 1; id <= 14; ++id)
            {
                string room = E.Translator.GetString(((SystemTypes)id).ToString());
                if (string.IsNullOrWhiteSpace(room) || !text.Contains(room)) continue;
                foreach (var boost in boosts)
                {
                    string phrase = Tags.Replace(E.Translator.GetString("PatrollerBoost." + boost), "");
                    if (string.IsNullOrWhiteSpace(phrase)) continue;
                    if (Array.Exists(lines, line => line.Trim() == room + " ⇨ " + phrase) ||
                        text.Contains("You are now in " + room + "\nIn this room, " + phrase))
                        cues.Add("patrol-" + boost.ToLowerInvariant() + "-" + id);
                }
            }
        }

        private static void PersonalHints(string role, string text, ISet<string> cues)
        {
            bool Has(string phrase) => text.Contains(phrase, StringComparison.OrdinalIgnoreCase);
            // Private name notices can also address a non-Simon. They are
            // requirements on this recipient, never evidence of who sent them.
            if (Has("Simon says: You must NOT complete a task until the next meeting")) cues.Add("order-no-task");
            if (Has("Simon says: You must NOT use your kill button until the next meeting")) cues.Add("order-no-hit");
            if (Has("Simon says: You must complete a task before the next meeting")) cues.Add("order-task");
            if (Has("Simon says: You must use your kill button before the next meeting")) cues.Add("order-hit");
            if (role == "Simon")
            {
                if (Has("Mode: Do instruction")) cues.Add("simon-do");
                if (Has("Mode: Do NOT do instruction")) cues.Add("simon-dont");
            }
            if (role == "Mycologist" && Has("Spores spread successfully")) cues.Add("spores");
            if (role == "Adventurer") CraftInfo(text, cues);
            if (role == "Patroller") PatrolHints(text, cues);
            if (role == "Generator")
            {
                var cost = Regex.Match(text, @"don't have enough charges \((\d{1,3})\)");
                if (cost.Success) cues.Add("price-" + cost.Groups[1].Value);
            }
            if (role == "Chronomancer" && Regex.IsMatch(text, @"Charge:\s*(?:[5-9]\d|100)%"))
                cues.Add("chronometer");
            if (role is "Dad" or "Bargainer" or "Farmer") PersonalEconomy(role, text, cues);
            if (role == "Tunneler" && text.Contains('●')) cues.Add("tunnel-mark");
            if (role == "Wizard")
            {
                var selected = Regex.Match(text, @"Selected Buff:\s*(Speed|Vision|KillCooldown)\s*([0-9,.]+)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (selected.Success)
                {
                    var stat = "buff-" + selected.Groups[1].Value.ToLowerInvariant();
                    cues.Add(stat);
                    cues.Add(stat + "-" + selected.Groups[2].Value);
                }
            }
            if (role is "Altruist" or "Occultist")
            {
                if (Has("Mode: Revive")) cues.Add("revive-mode");
                if (Has("Mode: Report")) cues.Add("report-mode");
                if (Has("revived in") || Has("reviving ")) cues.Add("reviving");
            }
            if (role == "Leery" && Has("nearest player is not a crewmate")) cues.Add("noncrew");
            if (role == "Sentry")
            {
                if (Has("Monitoring:")) cues.Add("monitoring");
                if (Has("Info about") && Has("Dead players:")) cues.Add("room-read");
            }
            if (role == "Lookout" && Regex.IsMatch(text, @"\d{1,2}; [\p{L}\p{N}]"))
                cues.Add("identities");
            if (role == "Vengeance")
            {
                if (Has("kill your killer") && Clock.IsMatch(text)) cues.Add("revenge-window");
                if (Has("Revenge successful")) cues.Add("revenge-done");
            }
            if (role == "Arsonist" && (Has("vent to ignite") || Has("pet to ignite")))
            {
                cues.Add("ignite-ready");
                if (Has("vent to ignite")) cues.Add("vent-win");
            }
            if (role == "Revolutionist" && Has("enter vent within")) cues.Add("vent-win");
            if (role == "Sniper" && text.Contains('◎')) cues.Add("sight-aligned");
            if (role == "Warlock")
            {
                if (Has("Curse Cooldown:")) cues.Add("curse-wait");
                if (Has("Kill Cooldown:")) cues.Add("strike-wait");
                if (Has("Target died") || Has("Manipulation failed")) cues.Add("curse-resolved");
            }
            if (role == "Fireworker")
            {
                var count = Regex.Match(text, @"\b(\d{1,2}) Fireworks Left\b", RegexOptions.IgnoreCase);
                if (count.Success) cues.Add("fireworks-" + count.Groups[1].Value);
                if (Has("Wait for it...")) cues.Add("fireworks-wait");
                if (Has("Fire!")) cues.Add("fireworks-ready");
            }
            if (role == "Rogue")
            {
                if (Has("Reward: Ability to turn into")) cues.Add("rogue-offer");
                if (Has("Objective Completed")) cues.Add("rogue-complete");
                if (Has("Cooldown:") && Clock.IsMatch(text)) cues.Add("morph-cooldown");
                if (Has("Objective: Fix a sabotage")) cues.Add("rogue-repair");
                if (Has("Objective: Call an emergency")) cues.Add("rogue-button");
                if (Has("Objective: Don't stop walking")) cues.Add("rogue-run");
                if (Has("Objective: Kill someone in")) cues.Add("rogue-room");
                if (Has("Objective: Vent ")) cues.Add("rogue-vent");
                if (Has("Objective: Kill ") && !Has("Kill someone in") && !Has(" times"))
                    cues.Add("rogue-person");
            }
            if (role == "Farmer" && Has("to plant ")) cues.Add("seed");
            if (role == "Chameleon" && Has("invisible")) cues.Add("hidden");
            if (role == "Leery" && Has("Investigating")) cues.Add("investigating");
            if (role == "TaskManager")
            {
                var progress = Regex.Match(text, @"[-–]\s*(\d{1,3})\s*/\s*(\d{1,3})\b");
                if (progress.Success && int.TryParse(progress.Groups[1].Value, out int count) &&
                    int.TryParse(progress.Groups[2].Value, out int total) && total > 0 && count <= total)
                    cues.Add(count * 5 >= total * 4 ? "crew-close" : "crew-working");
            }
            if (role == "Shiftguard" && (Has("Someone just shapeshifted") || Has("Someone just unshifted")))
                cues.Add("shape-alert");
            if (role == "Coroner")
            {
                if (Has("Track recorded")) cues.Add("trail-start");
                if (Has("Nothing to track")) cues.Add("trail-empty");
            }
        }
    }
}
