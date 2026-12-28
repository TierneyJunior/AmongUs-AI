using System.Text.RegularExpressions;

namespace EHR.LightweightPeer;

public static partial class PeerCodec
{
    internal sealed partial class PrivateRecipient
    {
        // A cue belongs to the peer which received the directed envelope.
        // Discard free-form text. Never use a diagnostic roster to resolve it.
        private sealed record Hint(long At, uint Hud, string Role, string Kind, string Name);
        private readonly Queue<Hint> clues = new();
        private uint shieldObject;
        private long shieldAt;

        // Solo PVP sends this guest a directed FailedProtected animation
        // for an accepted attack. It does not establish damage or a kill.
        internal bool AttackFeedback(uint target, long sent, long now) =>
            Started && Owned && Meeting == 0 && target != 0 && target != Control &&
            target == shieldObject && sent > 0 && shieldAt > sent && now >= shieldAt &&
            now - sent <= 4300;
        // Bed Wars and King of the Zones refresh this client's own
        // button via a directed self-shield. This grants no target data.
        internal bool OwnCooldownFeedback(long sent, long now) =>
            Started && Owned && Meeting == 0 && Control != 0 && shieldObject == Control &&
            sent > 0 && shieldAt > sent && now >= shieldAt && now - sent <= 1800;
        private sealed record Quiz(long At, uint Hud, string Subject, string[] Choices, bool Names);
        private Quiz? quiz;
        private (long At, uint Hud, int Number)? sum;
        private static readonly string[] palette = {
            "red", "blue", "green", "pink", "orange", "yellow", "black", "white", "purple",
            "brown", "cyan", "lime", "maroon", "rose", "banana", "gray", "tan", "coral"
        };
        private static readonly string[] roomChoices = {
            "", "storage", "cafeteria", "reactor", "upper engine", "navigation", "admin",
            "electrical", "o2", "shields", "medbay", "security", "weapons", "lower engine", "communications"
        };

        // Strictly parse displayed questions. Neither the host's quiz state
        // nor the answer key is part of any peer or helper message.
        private void ReadChallenge(string caption, string text, bool directed, long now)
        {
            if (Meeting == 0) return;
            if (caption.Contains("mathematician"))
            {
                if (text.Contains("has answered correctly!")) sum = null;
                var ask = Regex.Match(text, @"^what is ([0-9]{1,4}) \+ ([0-9]{1,4})\?\s+type /answer ");
                if (ask.Success)
                    sum = (now, Meeting, int.Parse(ask.Groups[1].Value) + int.Parse(ask.Groups[2].Value));
            }
            if (!directed || !caption.Contains("quiz master question")) return;
            if (text.StartsWith("correct! you may live.") || text.StartsWith("incorrect! you died."))
            {
                quiz = null;
                if (notices.Count >= 12) notices.Dequeue();
                notices.Enqueue((now, text.StartsWith("correct!") ? "quiz-correct" : "quiz-wrong"));
                return;
            }
            if (!caption.Contains("questioned you") || !text.Contains("to answer, type /qa ")) return;
            var lines = text.Replace("\r", "").Replace("\\n", "\n").Trim().Split('\n');
            if (lines.Length < 4) return;
            var options = new List<string>();
            for (int i = 1; i < lines.Length && i <= 8; i++)
            {
                if (!lines[i].StartsWith($"{(char)('a'+i-1)}: ")) break;
                string answer = lines[i].Substring(3).Trim();
                if (answer.Length is 0 or > 48) return;
                options.Add(answer);
            }
            if (options.Count < 2) return;
            string topic = lines[0].Trim() switch
            {
                "what was the color of the body that was last reported?" => "body",
                "who was the last person that pressed the button?" => "button",
                "what was the last sabotage that was called?" => "alarm",
                "who reported the body in the last meeting?" => "reporter",
                "how many meetings did we have so far?" => "meetings",
                "whose body was reported first in the game?" => "first-body",
                string x when x.StartsWith("how many people pressed the emergency button") => "emergency",
                "how many players died in this round?" => "fallen",
                "how many players died in the first round?" => "first",
                "how many sabotages were called so far?" => "alarms",
                "which among us mod has the most amount of roles?" => "mod",
                "who is the main developer of ehr?" => "developer",
                _ => "unknown"
            };
            var team = Regex.Match(lines[0], @"^what alignment/team is ([a-z '’-]{2,36}) in\?$");
            if (team.Success) topic = "team-" + Regex.Replace(team.Groups[1].Value, "[^a-z]", "");
            quiz = new(now, Meeting, topic, options.ToArray(), topic is "button" or "reporter" or "first-body");
        }

        internal bool CanAnswer(uint hud, int number, bool math, long now) =>
            hud != 0 && hud == Meeting && number >= 0 && (math ?
                sum is { } ask && ask.Hud == hud && now - ask.At is >= 0 and <= 4900 && number == ask.Number :
                quiz is { } q && q.Hud == hud && now - q.At is >= 0 and <= 15000 && number < q.Choices.Length);

        private void Interpret(string caption, string text, long now)
        {
            if (Meeting == 0 || caption.Length > 512 || text.Length > 2300) return;
            void Own(string role, string kind, string name = "")
            {
                if (clues.Count >= 16) clues.Dequeue();
                clues.Enqueue(new(now, Meeting, role, kind, name.Trim()));
            }
            void Category(string role, string prefix, string raw)
            {
                var name = Regex.Match(raw, @"^[a-z][a-z '’-]{1,30}$", RegexOptions.CultureInvariant);
                if (name.Success) Own(role, prefix + Regex.Replace(name.Value, "[^a-z]", ""));
            }
            if (caption.Contains("corpse examination"))
            {
                var last = Regex.Match(text, @"came into contact with during their lifetime was ([^\r\n]{1,32})\.\s*$");
                if (last.Success) Own("Mortician", "last-contact", last.Groups[1].Value);
                else if (text.Contains("did not seem to have contact")) Own("Mortician", "no-contact");
            }
            else if (caption.Contains("enigma") && caption.Contains("clue"))
            {
                if (text.Contains("has a dark color")) Own("Enigma", "enigma-dark");
                if (text.Contains("has a light color")) Own("Enigma", "enigma-light");
                if (text.Contains("killer is an impostor") || text.Contains("killer is a coven member"))
                    Own("Enigma", "enigma-hostile");
                if (text.Contains("killer is a crewmate")) Own("Enigma", "enigma-crew");
                int color = Array.FindIndex(palette, c => text.Contains("killer's color is " + c + "!"));
                if (color >= 0) Own("Enigma", "enigma-color-" + color);
                if (text.Contains("killer is dead")) Own("Enigma", "killer-dead");
            }
            else if (caption.Contains("forensic"))
            {
                if (text.Contains("killer has a darker color")) Own("Forensic", "forensic-dark");
                if (text.Contains("killer has a lighter color")) Own("Forensic", "forensic-light");
                if (text.Contains("most likely suicide")) Own("Forensic", "likely-suicide");
                var age = Regex.Match(text, @"victim died (\d{1,4}) seconds ago");
                if (age.Success && int.TryParse(age.Groups[1].Value, out int seconds))
                    Own("Forensic", seconds > 12 ? "old-remains" : "fresh-remains");
            }
            else if (caption.Contains("meeting management"))
            {
                if (text.Contains("decided to swap")) Own("MeetingManager", "vote-swap");
                if (text.Contains("misguessed")) Own("MeetingManager", "bad-guess");
                if (text.Contains("compared")) Own("MeetingManager", "inspection");
            }
            else if (caption.Contains("inquirer") || text.Contains("role you entered"))
            {
                if (text.Contains("player does not have the role you entered")) Own("Inquirer", "role-mismatch");
                else if (text.Contains("player has the role you entered")) Own("Inquirer", "role-match");
            }
            else if (caption.Contains("captain"))
            {
                var itinerary = Regex.Match(text, @"([^\r\n]{1,32}) entered the following rooms this round, in this order:\s*([^\r\n]{1,512})");
                if (!itinerary.Success) return;
                string last = itinerary.Groups[2].Value.Split('➡')[^1].Trim();
                int room = Array.IndexOf(roomChoices, last);
                if (room > 0) Own("Captain", "itinerary-" + room, itinerary.Groups[1].Value);
            }
            else if (caption.Contains("crystal ball"))
            {
                var shown = Regex.Match(text, @"role -\[([^\]\r\n]{1,32})\]");
                if (shown.Success) Category("FortuneTeller", "divination-", shown.Groups[1].Value);
            }
            else if (caption.Contains("knows the role of:"))
                Own("Inquisitor", caption.Contains("no one, other than themselves") ? "none-known" : "knows-others");
            else if (caption.Contains("someone in the game is "))
                Category("Insight", "in-play-", caption.Split("someone in the game is ")[^1].Trim());
            else if (caption.Contains("clerk") && text.Contains("did their taxes"))
                Own("Clerk", "work-recorded");
            else if (caption.Contains("underworld") && text.Contains("affirming"))
                Own("Medium", "affirmed");
        }

        internal string[] PersonalNotices(long now, string currentRole, uint hud,
            Func<string, int> resolveVisible, Func<uint, int> resolveNearby)
        {
            var clean = new HashSet<string>();
            if (hud == 0 && Meeting == 0 && alertEnded > 0 && now - alertEnded is >= 0 and <= 1200)
                clean.Add("personal-flash");
            if (hud != 0 && hud == Meeting)
            {
                clean.UnionWith(Notices(now));
                if (sum is { } ask && CanAnswer(hud, ask.Number, true, now)) clean.Add("sum-" + ask.Number);
                if (quiz is { } q && CanAnswer(hud, 0, false, now))
                {
                    clean.Add("quiz-topic-" + q.Subject);
                    for (int i = 0; i < q.Choices.Length; ++i)
                    {
                        string raw = q.Choices[i];
                        // Resolve names only against one visible row. Unknown and
                        // free-form custom options get no text or actor identity.
                        string option = q.Names ? "id" + resolveVisible(raw) : q.Subject == "unknown" ? "?" :
                            Regex.Replace(raw, "[^a-z0-9]", "");
                        clean.Add($"choice-{i}-{option}");
                    }
                }
                while (clues.Count > 0 && now - clues.Peek().At > 8000) clues.Dequeue();
                foreach (var clue in clues)
                {
                    if (clue.Hud != hud || clue.Role != currentRole || now < clue.At) continue;
                    if (clue.Name.Length == 0) clean.Add(clue.Kind);
                    else if (resolveVisible(clue.Name) is int id and >= 0 and < 15)
                        clean.Add(clue.Kind + "-" + id);
                }
            }
            else if (hud == 0 && Meeting == 0 && currentRole == "Observer" &&
                     shieldAt > 0 && now - shieldAt is >= 0 and < 650)
            {
                int id = resolveNearby(shieldObject);
                if (id is >= 0 and < 15) clean.Add("observed-shield-" + id);
            }
            return clean.ToArray();
        }
    }
}
