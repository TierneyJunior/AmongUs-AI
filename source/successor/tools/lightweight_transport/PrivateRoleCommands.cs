using System.Runtime.Versioning;
using EHR.PrivateHost;

namespace EHR.LightweightTransport;

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    private static bool CanDouble(OwnPowers p, RoleSignals s) =>
        Array.IndexOf(p.Modifiers, "Bloodlust") >= 0 ||
        p.Role is "Blackmailer" or "Capitalist" or "Consigliere" or "Consort" or "EvilEraser" or
            "Exclusionary" or "Framer" or "Kamikaze" or "Mastermind" or "Nullifier" or "Puppeteer" or
            "Silencer" or "Tyrant" or "Vampire" or "Warlock" or "Witch" or "HexMaster" or "Poisoner" or
            "Ritualist" or "Bandit" or "Beehive" or "Chemist" or "Curser" or "Glitch" or "Hookshot" or
            "Pyromaniac" or "QuizMaster" or "Simon" or "MoonDancer" ||
        s.Necronomicon && p.Role is "Empress" or "Enchanter" or "Shadow";

    private sealed record Pair(Input Request, uint Subject, long Earliest, long Deadline);
    private Pair? second;
    private uint selected, commandsIn;
    private int instructions;
    private int voiceTarget = -1;
    private bool judged;

    private void SecondClick(MatchView v, long now, ref Send? send)
    {
        if (second is not { } pair || now < pair.Earliest) return;
        var cmd = pair.Request;
        var g = cmd.Grant;
        if (g.Run != run || g.Epoch != pauseEpoch || g.Actor != v.Actor || g.Life != v.Life ||
            v.Ship != g.Ship || v.Round != g.Round || now > pair.Deadline || v.Dead || v.InVent ||
            v.Meeting != null || v.Powers is not { Kill: true } own ||
            v.Uses?.Signals is not { Blocked: false } signals || !CanDouble(own, signals))
        {
            second = null;
            return;
        }
        if (now - v.Tick > 160 || v.Uses.ArmedTarget != cmd.Target || map.ReadMatch(slot)?.Revision != v.Revision)
            return;
        second = null;
        var q = Resolve(cmd, v);
        if (q == null || q.Ally || HoldAttack(v, q.Id) || q.Control != pair.Subject || q.Distance > own.Range || own.Immobile ||
            own.Modifiers.Contains("Dizzy") && v.Nearby.Count(x => x.Distance <= own.Range) != 1) return;
        send = new(peer.CheckTarget(q.Control, false));
        nextInput = now + 220;
        attackAt = now + 1250;
        ResultFor(cmd.Id, "double", "sent", "second-click");
    }

    private static bool ValidWord(string text) => text.Length is > 1 and <= 32 && text.All(char.IsAsciiLetter);

    // The controller only supplies words. The game action, prefix and
    // recipient are selected and revalidated locally, never parsed from chat.
    internal static bool RoleWords(string text) => text.Length is >= 2 and <= 70 &&
        char.IsAsciiLetter(text[0]) && text.All(c => char.IsAsciiLetterOrDigit(c) || " .?'-".Contains(c));

    partial void RoleMeeting(Input cmd, MatchView v, long now, ref byte[]? message)
    {
        var m = v.Meeting!;
        var p = v.Powers!;
        var s = v.Uses!.Signals;
        if (m.Number != peer.Meeting || s == null || s.Blocked || codes.Contains("daybreak") || m.Phase is not (1 or 2 or 3) ||
            m.SecondsLeft <= 1 || now < abilityAt || !v.Dead && m.OwnVote) return;
        if (commandsIn != m.Number)
        {
            selected = 0;
            commandsIn = m.Number;
            instructions = 0;
            voiceTarget = -1;
        }
        bool Alive(int id, bool dead = false) =>
            m.Players.Any(x => x.Id == id && !x.Disconnected && x.Dead == dead) &&
            cmd.Grant.Snapshot.Meeting!.Players.Any(x => x.Id == id && !x.Disconnected && x.Dead == dead);
        int id = cmd.Target, n = cmd.Number;
        bool other = id != identity.Player && Alive(id), corpse = id != identity.Player && Alive(id, true);
        string role = p.Role;
        bool Has(string mod) => p.Modifiers.Contains(mod);
        if (cmd.Kind == "ability_vote")
        {
            if (!v.Dead && m.CanVote && p.AbilityReady && (other || role == "Empress" && id == identity.Player) && selected != m.Number &&
                ballot != m.Number && s.VoteSelect && !v.Uses.Judge && !v.Uses.SelectMeeting &&
                (s.Hooks & (1 << 8)) != 0 && p.Charges is < 0 or >= 1)
            {
                message = peer.Vote(id);
                selected = m.Number;
                abilityAt = now + 3100;
            }
            return;
        }
        if (m.BallotPhase == 2 || chatAt > now || instructions >= 3 || !v.Dead && !m.OpenChat ||
            Has("Talkative")) return;
        string? instruction;
        if (v.Dead)
        {
            // These are the only dead-player host commands. No free-form speech.
            instruction = cmd.Kind switch
            {
                "revenge" when role == "Nemesis" && other => "/rv " + id,
                "messenger" when Has("Messenger") => "/cmd hm 3",
                "medium_answer" when codes.Contains("medium") && n is 0 or 1 => n == 0 ? "/ms no" : "/ms yes",
                _ => null
            };
        }
        else
        {
            // Answering a question is a meeting interaction. An unrelated
            // role cooldown never authorizes or denies a personal answer.
            if (!p.AbilityReady && cmd.Kind is not ("role_quiz" or "role_sum")) return;
            instruction = cmd.Kind switch
            {
                "role_quiz" when peer.CanAnswer(m.Number, n, false, now) => "/cmd qa " + (char)('A' + n),
                "role_sum" when role != "Mathematician" && peer.CanAnswer(m.Number, n, true, now) => "/cmd answer " + n,
                "role_guess" when ValidWord(cmd.Text) && (role == "NecroGuesser" && corpse ||
                    other && (Has("Guesser") || role is "Doomsayer" or "NiceGuesser" or "EvilGuesser" or "Augur"))
                    => $"/cmd bt {id} {cmd.Text}",
                "role_check" when other && role == "Inquirer" && p.Charges >= 1 && ValidWord(cmd.Text) => $"/cmd check {id} {cmd.Text}",
                "role_compare" when role == "Inspector" && other && n != id && n != identity.Player && Alive(n)
                    => $"/cmd cmp {id} {n}",
                "role_trial" when role is "Prosecutor" or "Councillor" && other => "/cmd tl " + id,
                "role_mark" when role == "Markseeker" && other => "/cmd mark " + id,
                "role_imitate" when role == "Imitator" && corpse => "/cmd imitate " + id,
                "role_math" when role == "Mathematician" && n is >= 1 and <= 9 => $"/cmd ask {n} 3",
                "role_note" when role == "Journalist" && other && RoleWords(cmd.Text) => "/cmd note add " + cmd.Text,
                "role_swap" when role == "Swapper" && other => "/cmd sw " + id,
                "role_decree" when role == "President" && n is 1 or 3 or 4 or 5 => "/cmd decree " + n,
                "role_retribute" when role == "Retributionist" && other => "/cmd retribute " + id,
                "role_jail" when role == "Jailor" && other && RoleWords(cmd.Text) => "/cmd jailtalk " + cmd.Text,
                "role_penalty" when codes.Contains("negotiat") => "/cmd neg 2",
                "role_assume" when role == "Assumer" && other && n >= 0 && n <= m.Players.Length => $"/cmd assume {id} {n}",
                "role_day" when role == "Starspawn" => "/cmd daybreak",
                "role_silence" when role == "Exorcist" => "/cmd exo",
                "role_fabricate" when role == "Fabricator" => "/cmd fabricate Suicide",
                "role_forge" when role == "Forger" && other => $"/cmd forge {id} Sheriff",
                "role_target" when role == "Ventriloquist" && other && p.Charges >= 1 => "/cmd target " + id,
                "role_phrase" when role == "Ventriloquist" && other && voiceTarget == id &&
                    p.Charges >= 1 && RoleWords(cmd.Text) => "/cmd chat " + cmd.Text,
                "role_partner" when role == "Loner" && other => $"/cmd select {id} Impostor",
                "role_choose" when role is "Pawn" or "Changeling" && ValidWord(cmd.Text) => "/cmd choose " + cmd.Text,
                "role_summon" when role == "Summoner" && corpse => "/cmd summon " + id,
                "role_alias" when role == "NoteKiller" && ValidWord(cmd.Text) && other => "/cmd dn " + cmd.Text,
                "role_reroll" when Has("Reroll") => "/cmd reroll",
                _ => null
            };
        }
        if (instruction == null) return;
        ++instructions;
        message = peer.RoleInstruction(instruction);
        if (cmd.Kind == "role_target") voiceTarget = id;
        if (cmd.Kind == "role_phrase") voiceTarget = -1;
        chatAt = now + 3400;
        abilityAt = now + 2300;
    }
}
