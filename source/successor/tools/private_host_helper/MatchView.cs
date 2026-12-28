#nullable enable
using System;
using System.Text.Json;
using System.Threading;

namespace EHR.PrivateHost;

// Private, read-only views for the PC 7489 match profile. References needed to address
// ordinary actions remain inside the managed runtime. No chat, account or debug state.
internal sealed record Encounter(int Id, uint Control, int Color, float X, float Y,
    float Distance, bool Ally, bool Targetable, bool Visible, int Place = -1);
internal sealed record BodyMarker(int Id, int Color, float X, float Y, bool Reachable, int Place = -1);
internal sealed record Voter(int Id, int Color, bool Dead, bool Disconnected, bool Reporter, bool Ally,
    uint Binding = 0, string NameKey = "");
// 0 = unchanged game, 1 = conversation, 2 = ballots without chat.
// The ballot has a separate, one-shot deadline. No settings object or
// option packet ever contains the sum of the two clocks.
internal sealed class BallotClock
{
    internal const int Duration = 75;
    private long until;
    private uint meeting;
    internal bool Started => until != 0;
    internal static bool Supported(int talk, int vote) =>
        talk is >= 0 and <= 300 && vote > 0 && vote <= 300 - talk;

    internal void Reset(uint number = 0)
    {
        meeting = number;
        until = 0;
    }

    internal int Phase(uint number, int stage) =>
        number == 0 || number != meeting || stage is < 1 or > 3 ? 0 :
        !Started ? 1 : stage == 1 ? 0 : 2;

    internal static bool Due(int talk, int vote, float elapsed, float step) =>
        Supported(talk, vote) && elapsed >= talk && float.IsFinite(elapsed) &&
        float.IsFinite(step) && step >= 0 && elapsed + Math.Min(.5f, step) >= talk + vote - .001f;

    internal bool Begin(uint number, int stage, long now, bool pending)
    {
        if (Started || !pending || stage is not (2 or 3) || Phase(number, stage) != 1 || now <= 0) return false;
        until = now + 1000L * Duration;
        return true;
    }

    internal float Remaining(long now) => !Started ? 0 : Math.Clamp((until - now) / 1000f, 0, Duration);

    // Keep the current voting HUD and its votes. For a shorter ordinary
    // timer, the second clock owns the countdown until the last native
    // interval. Expiry always returns control to normal end-of-vote logic.
    internal float VotingElapsed(int talk, int vote, long now) =>
        talk + Math.Max(.001f, vote - Remaining(now));

    // Bind a countdown to the exact set of locally registered seats. A
    // spare human joining or replacing a guest cannot inherit this mode.
    internal static bool LocalSeats(Room room, ReadOnlySpan<Registration> registrations)
    {
        if (room.Phase != RoomPhase.Countdown || room.Occupied is < 2 or > 15 ||
            room.Members.Count != room.Occupied) return false;
        Span<int> ids = stackalloc int[15];
        ids[0] = room.Host;
        int count = 1;
        foreach (var r in registrations)
        {
            if (!r.Valid(room, room.Tick)) continue;
            if (r.Match != 1 || count >= room.Occupied) return false;
            ids[count++] = r.Actor.Client;
        }
        return count == room.Occupied && RoomMembers.From(ids[..count]) == room.Members;
    }
}
internal sealed record Debate(uint Number, int Phase, float SecondsLeft, bool CanSpeak, bool CanVote,
    bool CanSkip, bool OwnVote, bool Emergency, Voter[] Players, int MessageLimit = 0, int BallotPhase = 0)
{
    internal bool OpenChat => CanSpeak && BallotPhase != 2;
    internal bool OpenBallot => CanVote && !OwnVote && BallotPhase != 1;

    internal static float Remaining(int talk, int vote, float elapsed, int displayed, long votingMs)
    {
        if (vote == 0) return 300;
        float left = Math.Max(0, talk + vote - elapsed);
        // EHR caches UpdateTimerText for both phases. At the transition the
        // last 1s of discussion may still be shown on a fresh voting HUD.
        // Use the configured deadline until this HUD has had time to update.
        return votingMs >= 500 && displayed > 0 ? Math.Min(left, displayed) : left;
    }
}
internal sealed record ConsoleLanding(float X, float Y)
{
    // The stock wire carries 65536 positions over a span of 100 units.
    // Test exactly the first encodable point inside the usable arc, rather
    // than a floating-point estimate deeper into a wall.
    internal static ConsoleLanding? LowerEdge(float x, float y, float reach)
    {
        if (!(x is > -49 and < 49 && y is > -49 and < 49 && reach is >= .1f and <= 5f)) return null;
        const double scale = ushort.MaxValue / 100d;
        float px = (float)(Math.Round((x + 50d) * scale) / scale - 50d);
        float py = (float)(Math.Ceiling((y - (double)reach + .00025 + 50d) * scale) / scale - 50d);
        return py > -50 && py < y && (px - x) * (px - x) + (py - y) * (py - y) < reach * reach
            ? new(px, py) : null;
    }
}
internal sealed record Station(int Id, int Room, float X, float Y, float Range, bool FromBelow, bool Reachable,
    int FromStep = 0, int ToStep = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ConsoleLanding? Landing = null,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ConsoleLanding? Lip = null);
// A panel is not a set of targetable encounters. Never include a player
// number, position, name, faction, role, movement vector or target handle.
internal sealed record CameraImage(string Corridor, int[] Suits, int[] Bodies);
internal sealed record CameraConsole(Station? Desk, bool Watching, byte Release, CameraImage[]? Images);
internal readonly record struct Lens(float X, float Y, float HalfHeight, float Aspect)
{
    // Require the middle of the visible suit to be comfortably within the
    // actual feed. Discard all partially clipped and indeterminate shapes.
    internal bool Contains(float x, float y) =>
        X is > -24 and < 20 && Y is > -20 and < 8 && HalfHeight is >= .6f and <= 7 &&
        Aspect is >= .45f and <= 3 && Math.Abs(x - X) < HalfHeight * Math.Min(Aspect, 1.6f) - .32f &&
        Math.Abs(y - Y) < HalfHeight - .4f;
}
internal sealed record Duty(int Id, int Index, int Type, int Steps, int StartRoom, bool Done, Station[] Stops,
    int[] Sequence, int Use = 0, int Map = -1, bool Submerged = false);
internal sealed record Crisis(int System, Station[] Stops, int State, float Remaining,
    bool Keypad = false, int SolvedHere = -1, int OwnPanel = -1, int Display = -1)
{
    // Submerged's Upper Central system drives both decks. These describe
    // only the personal mask indicator and the normal client expiry event.
    internal const int Oxygen = 130, NeedsMask = 0, WearingMask = 1, MissedMask = 2;
    internal bool ValidMask(Playfield? map) => map is { Map: 6, Provider: "Submerged" } &&
        !Keypad && SolvedHere == -1 && OwnPanel == -1 && Display == -1 && Stops != null &&
        (State == MissedMask ? Remaining == 0 && Stops.Length == 0 :
         State is NeedsMask or WearingMask && Remaining is > 0 and < 10000 &&
         (State == NeedsMask ? Stops.Length <= 8 : Stops.Length == 0));
}
internal sealed record Passage(int Id, float X, float Y, float Range, bool Reachable, bool Allowed, int[] Links);
internal sealed record RoomLimit(float Left, float Right, float Bottom, float Top)
{
    internal bool Within(float x, float y) => x >= Left && x <= Right && y >= Bottom && y <= Top;
}
internal sealed record SpawnMenu(long Token, int Options, int Sequence, int Buffer);
internal sealed record DoorPanel(int System, int Command, float X, float Y, bool Horizontal,
    float Half, float PanelX, float PanelY, bool Ready, bool Cycling)
{
    // A short airlock can put both exterior controls in range. The
    // far one must not hold the player still while the near leaf is open.
    internal static bool FacesEntry(float outside, float wall, float chamber)
    {
        float normal = chamber - wall;
        return Math.Abs(normal) < .05f || MathF.CopySign(1, normal) * (outside - wall) <= .03f;
    }

    // Do not chase the last part of a visible opening. Use time since
    // the last observed closed frame (a conservative upper bound) and
    // the public door duration. No hidden timer gets into a guest view.
    internal static bool Late(float gap, float speed, float openSeconds, long elapsedMs, bool inMotion)
    {
        if (gap < (inMotion ? .46f : .20f) || gap > 1.8f) return false;
        if (elapsedMs < 0 || !(speed > 0) || !(openSeconds > 0)) return true;
        float travel = (gap + .43f) / Math.Min(speed, 3.5f);
        return elapsedMs * .001f + travel + (inMotion ? .16f : .29f) >= openSeconds;
    }

    // Reduce only the clearance toward the closing leaf. Existing casts,
    // contact separation and smaller safety limits always take precedence.
    internal static void Limit(int axis, float gap, ref int axes, ref int lengths, ref int separating,
        ref int approach, ref float free)
    {
        float remain = Math.Max(0, gap - .52f);
        free = Math.Min(free, remain);
        int shift = 4 * axis, bit = 1 << axis;
        int permitted = Math.Min((lengths >> shift) & 15, (int)(10 * remain));
        lengths = (lengths & ~(15 << shift)) | permitted << shift;
        if (permitted < 3) axes &= ~bit;
        if (permitted == 0) separating &= ~bit;
        approach &= ~(15 << shift);
    }

    // A chamber is a single interaction even if the prompts alternate.
    // Independent card doors use a common channel and distinct commands.
    internal (int System, int Door) Passage => (System, System == 16 ? Command : 0);
    internal bool Valid => (System == 16 ? Command is >= 64 and < 128 :
        System is 18 or 26 or 47 && Command is >= 1 and <= 4) &&
        Half is > .15f and <= 4 && DeckGrid.InWorld(X, Y) && DeckGrid.InWorld(PanelX, PanelY) &&
        (PanelX - X) * (PanelX - X) + (PanelY - Y) * (PanelY - Y) <= 16.01f && !(Ready && Cycling);
}
// The walking planner receives only public endpoints and the guest's
// own interaction state. Transport IDs are never exposed to the model.
internal enum TransferKind { Ladder = 1, Zipline, Lift }
internal sealed record TransferStop(TransferKind Kind, int Id, float X, float Y, float ToX, float ToY,
    float Reach, bool Ready, int Serial = 0, bool Call = false, bool Moving = false)
{
    internal bool Valid => DeckGrid.InWorld(X, Y) && DeckGrid.InWorld(ToX, ToY) &&
        (X - ToX) * (X - ToX) + (Y - ToY) * (Y - ToY) > 1 &&
        Reach is >= .15f and <= 3 && (Kind switch
        {
            TransferKind.Ladder => Id is >= 0 and <= 255 && Serial is >= 0 and <= 255 && !Moving && !Call,
            TransferKind.Zipline => Id is 0 or 1 && Serial == 0 && !Moving && !Call,
            TransferKind.Lift => Id is >= 136 and <= 140 && Serial == 0 && !(Moving && Ready) &&
                (Y > -6.19f) != (ToY > -6.19f) && Math.Abs(Y - ToY) is > 43 and < 53,
            _ => false
        });
}
// Only measured public geometry, in cells of this survey. No movement
// authority and no per-player state. A rise spans a quarter of a unit.
// A missed threshold or level pinch has a constant offset in 1/32 units.
internal sealed record SlopedAisle(int First, int Last, int Step, int Sign, int Offset = 0)
{
    internal bool Valid(DeckGrid grid) => grid.Valid && grid.Unit == .25f &&
        (Step == 1 || Step == grid.Width) &&
        First >= Step && First < grid.Cells && Last >= First && Last < grid.Cells - Step &&
        (First == Last ? Sign == 0 && Offset is >= -4 and <= 4 :
            (Sign is -1 or 1 && Offset == 0 || Sign == 0 && Offset is >= -4 and <= 4 and not 0) &&
            Last - First >= 2 * Step &&
            Last - First <= 6 * Step && (Last - First) % Step == 0) &&
        (Step != 1 || (First - 1) / grid.Width == (Last + 1) / grid.Width);

    internal static float Rise(float fraction, int sign) =>
        (Math.Clamp(fraction, 0f, 1f) - .5f) * .25f * sign;

    internal bool Covers(int cell, int incoming, int outgoing) =>
        cell >= First - Step && cell <= Last + Step && (cell - First) % Step == 0 &&
        (Math.Abs(incoming) == Step || Math.Abs(outgoing) == Step);

    internal float Shift(int cell) => Sign == 0 ? Offset / 32f :
        Rise((float)(cell - First) / (Last - First), Sign);
}
internal sealed record WalkSurface(float X, float Y, int Sequence, int Axes, float Speed,
    int Stable, int Queue, int DurationMs, string Floor = "", float FixedSeconds = .02f,
    int Lengths = 0, int Separating = 0, RoomLimit? Restricted = null, int Approach = 0,
    bool Parked = false, DeckGrid? Grid = null, DoorPanel[]? Doors = null,
    TransferStop[]? Transfers = null, SlopedAisle[]? Slopes = null)
{
    internal const int MaxTenths = 12;
    internal int FinalHundredths(int bit)
    {
        int shift = bit switch { 1 => 0, 2 => 4, 4 => 8, 8 => 12, _ => -1 };
        if (shift < 0 || Restricted != null || Approach is <= 0 or > 65535 ||
            ((Axes | Separating) & bit) != 0 || ((Lengths >> shift) & 15) != 0) return 0;
        int n = (Approach >> shift) & 15;
        return n is >= 2 and <= 9 ? n : 0;
    }
    // Axes remains the permission for three tenths. The four low nibbles
    // in Lengths specify independent clearances for left, right, down, up.
    internal int Clear(int bit)
    {
        int shift = bit switch { 1 => 0, 2 => 4, 4 => 8, 8 => 12, _ => -1 };
        if (shift < 0) return 0;
        if (Lengths == 0) return (Axes & bit) == bit ? 3 : 0;
        int n = (Lengths >> shift) & 15;
        return n <= MaxTenths && (n >= 3) == ((Axes & bit) != 0) ? n : 0;
    }
}
// A route selects a public location ID. Neither the chat model nor the operator
// can supply coordinates. Keys only mean something in the current ship/round.
internal sealed record Landmark(int Id, int Room, string Name, float X, float Y, float Radius)
{
    // Only vocabulary we supply may appear as a name in a model prompt.
    // Never include the raw map string, formatting tags or free-form suffixes.
    private static readonly string[] Signs = (
        "Admin|Airlock|Airship|Aquarium|Archive|Archives|Armory|Armoury|Atrium|Auditorium|" +
        "Balcony|Ballast|Barracks|Bathroom|Bay|Beacon|Beach|Boiler Room|Bridge|Brig|Bunker|" +
        "Cabin|Cafe|Cafeteria|Cargo|Cargo Bay|Cave|Chapel|Chemical Lab|Cinema|Classroom|" +
        "Clinic|Cockpit|Comms|Communications|Conference Room|Control|Control Room|Core|" +
        "Corridor|Courtyard|Deck|Decontamination|Dining Hall|Dining Room|Dock|Docks|Dorm|" +
        "Electrical|Elevator|Engine|Engine Room|Entrance|Exit|Factory|Farm|Filtration|" +
        "Forge|Fuel|Gallery|Garage|Garden|Generator|Greenhouse|Gym|Hall|Hallway|Hangar|" +
        "Helipad|Hospital|Hotel|Hub|Infirmary|Jungle|Kitchen|Lab|Laboratory|Landing Pad|" +
        "Launchpad|Library|Lobby|Locker Room|Lounge|Main Hall|Maintenance|Medical|MedBay|" +
        "Meeting Room|Meridian|Mine|Mining Pit|Museum|Navigation|Nursery|O2|Observatory|" +
        "Office|Operations|Oxygen|Park|Pier|Platform|Plaza|Pool|Power|Pump Room|Reactor|" +
        "Rec Room|Reception|Records|Relay|Research|Security|Server Room|Shields|Shop|" +
        "Showers|Shuttle|Spaceport|Specimen Room|Stairs|Station|Storage|Supply|Terminal|" +
        "Theater|Tower|Transport|Tunnel|Vault|Vestibule|Viewing Deck|Warehouse|Weapons|" +
        "Workshop|Yard").Split('|');
    private static readonly string[] Directions =
        { "", "Upper ", "Lower ", "North ", "South ", "East ", "West ", "Central " };

    internal static string? PublicSign(string? text)
    {
        if (text == null || text.Length is < 2 or > 32) return null;
        foreach (var prefix in Directions)
        {
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var part = text.AsSpan(prefix.Length);
            foreach (var sign in Signs)
                if (part.Equals(sign.AsSpan(), StringComparison.OrdinalIgnoreCase))
                    return (prefix + (sign == "Comms" ? "Communications" : sign)).Replace(' ', '_');
        }
        return null;
    }

    // A map editor can assign arbitrary vanilla IDs to its rooms. Use a
    // stable bearing from the public floor plan instead of inventing the
    // vanilla room or passing untrusted room names into a guest's prompt.
    internal static void LabelRooms(System.Collections.Generic.List<Landmark> places, int count,
                                     string?[]? signs = null)
    {
        if (count <= 0 || count > 40 || count > places.Count) return;
        float left = places[0].X, right = left, top = places[0].Y, bottom = top;
        for (int i = 1; i < count; i++)
        {
            left = Math.Min(left, places[i].X);
            right = Math.Max(right, places[i].X);
            top = Math.Max(top, places[i].Y);
            bottom = Math.Min(bottom, places[i].Y);
        }
        var names = new string[count];
        var repeat = new int[count];
        for (int i = 0; i < count; i++)
        {
            var room = places[i];
            float dx = room.X - (left + right) * .5f, dy = room.Y - (top + bottom) * .5f;
            float marginX = Math.Max(1.5f, (right - left) / 6);
            float marginY = Math.Max(1.5f, (top - bottom) / 6);
            string ns = dy > marginY ? "North" : dy < -marginY ? "South" : "";
            string ew = dx > marginX ? "East" : dx < -marginX ? "West" : "";
            names[i] = (ns.Length + ew.Length == 0 ? "Center" :
                ns + (ns.Length == 0 ? ew : ew.ToLowerInvariant())) + "Room";
            for (int j = 0; j < i; j++)
                if (names[j] == names[i])
                {
                    if (repeat[j] == 0) repeat[j] = 1;
                    repeat[i]++;
                }
            if (repeat[i] > 0) repeat[i]++;
        }
        for (int i = 0; i < count; i++)
        {
            var fallback = repeat[i] == 0 ? names[i] : names[i] + repeat[i];
            string? sign = signs?.Length == count ? signs[i] : null;
            if (sign != null && Array.IndexOf(signs!, sign) != Array.LastIndexOf(signs!, sign))
                sign = null;
            places[i] = places[i] with { Name = sign ?? fallback };
        }
    }

    internal static (Landmark Blue, Landmark Yellow)? Bases(System.Collections.Generic.List<Landmark> origins)
    {
        if (origins.Count is < 2 or > 256) return null;
        float longest = 0;
        (Landmark Blue, Landmark Yellow)? bases = null;
        foreach (var yellow in origins)
        foreach (var blue in origins)
        {
            if (yellow.Room == blue.Room || !DeckGrid.InWorld(yellow.X, yellow.Y) ||
                !DeckGrid.InWorld(blue.X, blue.Y)) continue;
            float x = blue.X - yellow.X, y = blue.Y - yellow.Y;
            float d = x*x + y*y;
            if (d <= longest) continue;
            longest = d;
            bases = (blue with { Id = 120, Name = "BlueBase" }, yellow with { Id = 121, Name = "YellowBase" });
        }
        return bases;
    }
}
internal sealed record ModeGoal(int Place, int Need = 0, int Count = -1, string Answer = "");
// Only this player's displayed counters, shop price and own Snowdown launches.
// Never read EHR's private player dictionary or infer hits from other players.
internal sealed record SnowHand(int Balls, int Coins, int Points, int Shop = 0, int Cost = 0,
    int Capacity = 0, int Interval = 0, int Thrown = 0)
{
    private const string Ammo = "⓿❶❷❸❹❺❻❼❽❾❿";
    private const string Money = "⓪①②③④⑤⑥⑦⑧⑨⑩⑪⑫⑬⑭⑮⑯⑰⑱⑲⑳";
    private const string Score = "⑴⑵⑶⑷⑸⑹⑺⑻⑼⑽⑾⑿⒀⒁⒂⒃⒄⒅⒆⒇";

    internal static SnowHand? Read(string shown, string[] choices)
    {
        if (shown.Length > 4096 || choices.Length != 3) return null;
        SnowHand? hand = null;
        int shop = 0, cost = 0;
        foreach (string line in shown.Split('\n'))
        {
            string row = line.Trim();
            if (row.Length < 3) continue;
            int ammo = Ammo.IndexOf(row[0]);
            if (ammo >= 0)
            {
                int money = Money.IndexOf(row[2]);
                if (hand != null || row[1] != ' ' || money < 0 || row.Length is not (3 or 5)) return null;
                int points = row.Length == 3 ? 0 : Score.IndexOf(row[4]) + 1;
                if (row.Length == 5 && (row[3] != ' ' || points == 0)) return null;
                hand = new(ammo, money, points);
            }
            else if (hand != null && row[^2] == ' ' && Money.IndexOf(row[^1]) >= 0)
            {
                if (shop != 0) return null;
                shop = Array.IndexOf(choices, row[..^2]) + 1;
                cost = Money.IndexOf(row[^1]);
                if (shop < 1 || cost < 1) return null;
            }
        }
        return hand is null ? null : hand with { Shop = shop, Cost = cost };
    }

    internal bool Ready(string action, SnowHand issued, int target) =>
        issued.Shop == Shop && issued.Cost == Cost && action switch
        {
            "sabotage" => true,
            "vanish" => Shop == 0 ? target >= 0 && Balls > 0 && issued.Balls > 0 : target == -1,
            "pet" => target == -1 && (Shop == 0 ? Coins == 20 && issued.Coins == 20 :
                Shop is 2 or 3 && Cost > 0 && Coins >= Cost && issued.Coins >= Cost),
            _ => false
        };

    internal string? Receipt(string action, SnowHand? next)
    {
        if (next is null) return null;
        return action switch
        {
            "sabotage" when (Shop == 0) != (next.Shop == 0) => next.Shop > 0 ? "shop-open" : "shop-closed",
            "vanish" when Shop > 0 && next.Shop == Shop % 3 + 1 => "shop-choice",
            "vanish" when Shop == 0 && next.Shop == 0 && Balls > 0 &&
                (next.Thrown == Thrown + 1 || next.Thrown == Thrown && next.Balls == Balls - 1)
                => "snowball-thrown",
            "pet" when Shop == 0 && next.Shop == 0 && next.Points == Points + 1 &&
                Coins == 20 && next.Coins == 0 => "point-scored",
            "pet" when Shop is 2 or 3 && next.Shop == Shop && Cost > 0 && Coins - next.Coins == Cost =>
                Shop == 2 ? "capacity-up" : "pickup-faster",
            _ => null
        };
    }
}
// The Mind Game only. Report the local control and visible figures, never
// other participants' choices, chat, inventories or the hidden holder.
internal sealed record MindTurn(string Kind, int Budget = -1, int Lot = 0)
{
    // EHR keeps eliminated players in its score dictionary. An old
    // minimum cannot remove anyone if all remaining players score more.
    internal static int EliminationScore(System.Collections.Generic.Dictionary<byte, int> scores,
        byte[] survivors, int finalists)
    {
        int minimum = int.MaxValue, active = int.MaxValue, seen = 0;
        foreach (int points in scores.Values) minimum = Math.Min(minimum, points);
        if (finalists is < 1 or > 15 || survivors.Length <= finalists ||
            survivors.Length > scores.Count || scores.Count > 15) return minimum;
        foreach (byte id in survivors)
        {
            if (id >= 15 || (seen & (1 << id)) != 0 || !scores.TryGetValue(id, out int points))
                return minimum;
            active = Math.Min(active, points);
            seen |= 1 << id;
        }
        return active;
    }

    // Match translated text around the number. A prefix-only substring
    // would confuse the other numbers on the same screen with a bid.
    internal static int Read(string[] lines, string template)
    {
        int field = template.IndexOf("{0}", StringComparison.Ordinal);
        if (field < 0 || template.Length > 256) return -1;
        string left = template[..field], right = template[(field + 3)..];
        int next = right.IndexOf("{1}", StringComparison.Ordinal);
        if (next >= 0) right = right[..next];
        if (left.Length == 0 && right.Length == 0) return -1;
        int found = -1;
        foreach (string text in lines)
        {
            string row = text.Trim();
            if (!row.StartsWith(left, StringComparison.Ordinal)) continue;
            int end = left.Length;
            while (end < row.Length && row[end] is >= '0' and <= '9') end++;
            if (end <= left.Length || end - left.Length > 3 || !row.AsSpan(end).StartsWith(right, StringComparison.Ordinal)
                || (next < 0 && row.Length != end + right.Length)) continue;
            if (found >= 0) return -1;
            found = int.Parse(row.AsSpan(left.Length, end - left.Length));
        }
        return found;
    }

    internal static bool Changed(ModeCue? old, ModeCue? fresh)
    {
        if (old?.Mind is not { Kind: "pick" or "bid" } table || fresh?.Mind != table ||
            old.Selection < 0 || fresh!.Selection < 0 || fresh.Selection == old.Selection) return false;
        // Each press advances one value or wraps. For round three the
        // guest has no need to inspect the host's complete roster.
        return fresh.Selection == old.Selection + 1 ||
            (table.Kind == "pick" ? fresh.Selection == 1 : fresh.Selection == 0 && old.Selection == table.Budget);
    }
}
internal sealed record ModeCue(ModeGoal[] Goals, int StopAxes = 0, bool Carrier = false,
    int Target = -1, string Question = "", int Selection = -1,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] MindTurn? Mind = null,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Escape = null,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int[]? Shortcut = null,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] SnowHand? Snow = null)
{
    internal static int BedAt(Playfield? field, float x, float y)
    {
        if (field is not { Mode: "BedWars", Cue: { Selection: 0 or >= 2 and <= 5 } board }) return -1;
        foreach (var site in field.Places)
        {
            if (site.Id < 116 || site.Id > 119 || site.Radius is < .25f or > .6f ||
                !Array.Exists(board.Goals, g => g.Place == site.Id)) continue;
            float dx = site.X - x, dy = site.Y - y;
            if (dx * dx + dy * dy <= site.Radius * site.Radius) return site.Id;
        }
        return -1;
    }

    // A player sees either an arena instruction with a room hint and a
    // countdown, or a spectator notice. Never read the answer key or the
    // participants list. The room list may be empty when everyone is in transit.
    internal static string? QuizArena(string shown, string format)
    {
        if (string.IsNullOrEmpty(shown) || shown.Length > 2300 ||
            string.IsNullOrEmpty(format) || format.Length > 1024) return null;
        int rooms = format.IndexOf("{0}", StringComparison.Ordinal);
        int time = format.IndexOf("{1}", StringComparison.Ordinal);
        if (rooms < 3 || time <= rooms + 3) return null;
        string between = format[(rooms + 3)..time], end = format[(time + 3)..];
        if (!shown.StartsWith(format[..rooms], StringComparison.Ordinal) ||
            !shown.EndsWith(end, StringComparison.Ordinal)) return null;
        int stop = shown.LastIndexOf(between, StringComparison.Ordinal);
        int start = stop + between.Length, finish = shown.Length - end.Length;
        if (stop < rooms || finish <= start || finish - start > 3) return null;
        var clock = shown.AsSpan(start, finish - start);
        if (!int.TryParse(clock, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int seconds) || seconds < 1) return null;
        return shown[rooms..stop];
    }

    // The tutorial prints the entire course with the same separator as
    // an active race. Only the live HUD ends the two-place preview in four
    // dots. A localized item or vent hint can follow on the next line.
    internal static string RaceGate(string shown)
    {
        if (string.IsNullOrEmpty(shown) || shown.Length > 4096) return "";
        var parts = shown.Split('»');
        if (parts.Length != 4 || parts[2].Trim().Length == 0 ||
            parts[3].Split('\n')[0].Trim() != "....") return "";
        return parts[1].Trim();
    }

    internal static bool RaceMarker(string shown, string pattern)
    {
        int field = pattern.IndexOf("{0}", StringComparison.Ordinal);
        if (field < 0 || pattern.Length is <= 3 or > 256 || shown.Length > 4096) return false;
        string before = pattern[..field], after = pattern[(field + 3)..];
        foreach (string row in shown.Split('\n'))
        {
            var line = row.Trim();
            if (!line.StartsWith(before, StringComparison.Ordinal) || !line.EndsWith(after, StringComparison.Ordinal))
                continue;
            int length = line.Length - before.Length - after.Length;
            if (length is < 1 or > 7) continue;
            var number = line.AsSpan(before.Length, length);
            // Localized decimal separator. No wildcards or additional text.
            if (float.TryParse(number.ToString().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out float metres) && metres is >= 0 and <= 150)
                return true;
        }
        return false;
    }


    // Only the direction away from a warning visible on this screen.
    // 8 means the marker is underfoot, so any direction will do.
    internal static int EscapeSector(float dx, float dy) =>
        dx * dx + dy * dy < .01f ? 8 : ((int)Math.Round(Math.Atan2(dy, dx) * 4 / Math.PI) + 8) % 8;

    // A moving zone has a small countdown after the translated room
    // label. Try the complete name first (a custom room can end in a
    // number), then a numeric timer. Never strip digits from e.g. O2.
    internal static string ZoneLabel(string text, string single, string many)
    {
        string label = text.Trim();
        if (single.Length > 0 && label.StartsWith(single, StringComparison.Ordinal))
            return label[single.Length..].Trim();
        if (many.Length > 0 && label.StartsWith(many, StringComparison.Ordinal))
            return label[many.Length..].Trim();
        return label;
    }

    internal static string WithoutTimer(string label)
    {
        int last = label.LastIndexOf(' ');
        if (last < 1 || label.Length - last > 4) return "";
        var tail = label.AsSpan(last + 1);
        if (!int.TryParse(tail, out int value) || value is < 0 or > 120) return "";
        return label[..last].TrimEnd();
    }

    // 8 is an active potato countdown without a long-range arrow.
    // A missing HUD (-1) cannot prove that the player passed the potato.
    internal static int PotatoDisplay(string shown, string timer, bool carrier)
    {
        if (string.IsNullOrWhiteSpace(timer) || shown.Length > 4096 ||
            !shown.Contains(timer, StringComparison.Ordinal)) return -1;
        if (!carrier) return 8;
        int sector = 8;
        foreach (var row in shown.Split('\n'))
        {
            string line = row.Trim();
            if (line.Length != 1) continue;
            int arrow = "→↗↑↖←↙↓↘".IndexOf(line[0]);
            if (arrow < 0) continue;
            if (sector != 8) return 8;
            sector = arrow;
        }
        return sector;
    }

    // Process only the guest's own objective label. A bearing is one
    // displayed arrow, never a distance, position or off-screen actor ID.
    internal static (string Name, int Sector) TagPrompt(string shown, string label)
    {
        if (string.IsNullOrWhiteSpace(label) || shown.Length > 4096) return ("", -1);
        string name = "", prefix = label + ": ";
        int sector = -1;
        foreach (string line in shown.Split('\n'))
        {
            string row = line.Trim();
            if (!row.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (name.Length != 0) return ("", -1);
            name = row[prefix.Length..];
            if (name.Length >= 3 && name[^2] == ' ')
            {
                const string arrows = "→↗↑↖←↙↓↘・";
                int arrow = arrows.IndexOf(name[^1]);
                if (arrow >= 0)
                {
                    name = name[..^2].TrimEnd();
                    if (arrow < 8) sector = arrow;
                }
            }
            if (name.Length is < 1 or > 32 || name.Contains('<')) return ("", -1);
        }
        return (name, sector);
    }
}
internal sealed record Playfield(int Map, string Mode, bool Skeld, Landmark[] Places,
    long Systems = 0, ModeCue? Cue = null, string Provider = "Stock")
{
    // MapInfo.MapID can refer to a prefetched random level even during a
    // stock game. LevelImposter and EHR both reserve option 7 for actual play.
    internal static string Layout(int id, bool native, bool submarine, bool levelSelected) =>
        id == 6 && submarine ? "Submerged" : id == 7 && levelSelected ? "LevelImposter" :
        native && id is >= 0 and <= 5 ? "Stock" : "Custom";

    // Use exactly the two public, surveyed landmarks the guests aim for.
    // A custom ship borrowing map ID 3 must keep its own rules.
    internal (Landmark Blue, Landmark Yellow)? MirroredFlags()
    {
        if (Map != 3 || Provider != "Stock" || Mode != "CaptureTheFlag") return null;
        var blue = Array.Find(Places, p => p.Id == 120);
        var yellow = Array.Find(Places, p => p.Id == 121);
        return blue is { Name: "BlueBase", Room: 5, X: < 0 } &&
               yellow is { Name: "YellowBase", Room: 3, X: > 0 } &&
               DeckGrid.InWorld(blue.X, blue.Y) && DeckGrid.InWorld(yellow.X, yellow.Y)
            ? (blue, yellow) : null;
    }

    // EHR reads AllRooms in its group games. In the other three modes
    // it uses that list only for slot 7 and indexes the map's own tables
    // elsewhere. Don't place objectives the game itself would ignore.
    internal static bool ReadsRoomList(int mapId, string mode) => mapId is >= 7 and <= 255 &&
        (mode is "RoomRush" or "Mingle" || mapId == 7 &&
            mode is "NaturalDisasters" or "Snowdown" or "KingOfTheZones");

    // A custom map can inherit unused system objects from its base
    // ship. Only offer emergencies with a playable recovery path.
    internal static bool RepairOffered(int system, bool task, int panels, bool pairedComms) =>
        task && (system switch
        {
            3 or 8 or 21 or 58 => panels >= 2,
            14 => panels >= (pairedComms ? 2 : 1),
            7 => panels >= 1,
            57 => true, // Automatic recovery after the mushroom timer.
            _ => false
        });

    // EHR can run out of distinct rooms on a small custom map. Its
    // empty selection falls back to ID 0. Rehome only missing seats, up
    // to the published room limit. Never invent a room on the scoreboard.
    internal static int[] MingleSeats(int[] requests, int total, int limit)
    {
        if (requests.Length is < 1 or > 256 || total is < 1 or > 15 || limit is < 1 or > 15) return [];
        int[] result = (int[])requests.Clone();
        foreach (int count in requests)
        {
            if (count < 0 || count > limit) return [];
            total -= count;
        }
        if (total < 0) return [];
        while (total-- > 0)
        {
            int smallest = 0;
            for (int i = 1; i < result.Length; ++i)
                if (result[i] < result[smallest]) smallest = i;
            if (result[smallest] == limit) break;
            ++result[smallest];
        }
        return result;
    }

    // A slot alone does not grant access to another ship's controls or
    // static destinations. Keep this invariant at both IPC boundaries.
    internal bool ValidLayout => Map is >= 0 and <= 255 &&
        Skeld == (Map == 0 && Provider == "Stock") && Provider switch
        {
            "Stock" => Map <= 5,
            "Submerged" => Map == 6,
            "LevelImposter" => Map == 7,
            "Custom" => true,
            _ => false
        };
}

// Survey a bounded grid per ship. Keep the scene coordinates independent
// of the installed map's network encoding.
internal sealed record DeckGrid(int Width, int Height, float Unit, float Left, float Bottom)
{
    internal static readonly DeckGrid Original = new(168, 104, .25f, -23, -19);
    internal const int MaxCells = 64000;
    internal int Cells => Width * Height;
    internal bool Valid => Width is >= 8 and <= 400 && Height is >= 8 and <= 400 &&
        (Width & 7) == 0 && Cells <= MaxCells && Unit is >= .25f and <= 4f &&
        Left is >= -500 and < 500 && Bottom is >= -500 and < 500 &&
        Left + (Width - 1) * Unit <= 500.001f && Bottom + (Height - 1) * Unit <= 500.001f;
    // Geometry only. The tighter active transport limits are applied to
    // each position separately before a packet can leave the guest.
    internal static bool InWorld(float x, float y) => x is > -500 and < 500 && y is > -500 and < 500;
    // Four-way connectivity matches the walking graph. A small island
    // enclosed by a table is a poor place to aim. Separate large decks
    // (including ones joined by a ladder or lift) are equally useful.
    // For checkpoint routes the room centres may be separated by a
    // conservative safety margin. Never conflate two equal-sized islands.
    internal bool Connected(byte[] bits, int start, int end, int[] queue)
    {
        if (!Valid || queue.Length < Cells || !Open(bits, start) || !Open(bits, end)) return false;
        var todo = (byte[])bits.Clone();
        int count = 0;
        void Visit(int cell)
        {
            if (!Open(todo, cell)) return;
            todo[cell / 8] &= (byte)~(1 << (cell % 8));
            queue[count++] = cell;
        }
        Visit(start);
        for (int i = 0; i < count; ++i)
        {
            int cell = queue[i];
            if (cell == end) return true;
            if (cell % Width > 0) Visit(cell - 1);
            if (cell % Width < Width - 1) Visit(cell + 1);
            Visit(cell - Width);
            Visit(cell + Width);
        }
        return false;
    }

    // Two floor samples can miss the turn on a narrow stair. Examine
    // the square ending at k once, before adding any refined samples.
    // Skip coarser grids where the steps below would be too far apart.
    internal bool DiagonalPair(byte[] bits, int k) =>
        Unit == .25f && k > Width && k < Cells && k % Width != 0 &&
        Open(bits, k) != Open(bits, k - 1) && Open(bits, k) == Open(bits, k - Width - 1) &&
        Open(bits, k - 1) == Open(bits, k - Width);

    internal int StairTurn(byte[] bits, int k, Func<float, float, bool> clear)
    {
        if (!DiagonalPair(bits, k)) return -1;
        int a = k - Width - 1, b = k - Width, c = k - 1, d = k;
        if (!Open(bits, a)) (a, b, c, d) = (b, a, d, c);
        float x = X(a), y = Y(a), dx = (X(d) - x) / 4, dy = Unit / 4;
        // Four cardinal legs, sampled every 1/16 unit. Even midway
        // between samples the .045 survey margin leaves more than .012.
        // Every bend is within .125 of the hinted .14-radius waypoint.
        // This is planning only. A fresh cast still gates each stride.
        bool Clear(bool across, int lead, int tail)
        {
            int u = 0, v = 0;
            for (int i = 0; i < 7; ++i)
            {
                if (i < lead || i >= lead + 4 - tail && i < 8 - tail) ++v;
                else ++u;
                if (!clear(x + (across ? u : v) * dx, y + (across ? v : u) * dy)) return false;
            }
            return true;
        }
        for (int i = 0; i <= 2; ++i)
        {
            int lead = i, tail = i == 1 ? 1 : 0;
            if (Clear(true, lead, tail)) return b;
            if (Clear(false, lead, tail)) return c;
        }
        return -1;
    }

    // A one-cell-wide aisle with two missed thresholds. Require two
    // open cells leading into each end and solid sides for the full
    // length. This finds candidates only. A closed wall must stay shut.
    internal int AisleStart(byte[] bits, int last, int step)
    {
        if (Unit != .25f || step != 1 && step != Width || !Open(bits, last) ||
            !Open(bits, last - step) || Open(bits, last - 2 * step) || !Open(bits, last - 3 * step)) return -1;
        int side = step == 1 ? Width : 1;
        int along = step == 1 ? last % Width : last / Width;
        int across = step == 1 ? last / Width : last % Width;
        if (across == 0 || across + 1 >= (step == 1 ? Height : Width)) return -1;
        for (int n = 2; n <= 8 && n <= along; ++n)
        {
            int cell = last - n * step;
            if (Open(bits, cell - side) || Open(bits, cell + side)) return -1;
            if (n <= 3 || Open(bits, cell)) continue;
            return n + 2 <= along && Open(bits, cell - step) && Open(bits, cell - 2 * step) ? cell : -1;
        }
        return -1;
    }

    // A curved wall can hide a whole section of a straight walkway
    // between rows. Require two cells of one-wide floor on BOTH ends.
    // Only a continuous clearance survey can actually join these ends.
    internal int PinchStart(byte[] bits, int last, int step)
    {
        if (Unit != .25f || step != 1 && step != Width || !Open(bits, last) ||
            !Open(bits, last - step) || Open(bits, last - 2 * step)) return -1;
        int along = step == 1 ? last % Width : last / Width;
        int across = step == 1 ? last / Width : last % Width;
        if (across == 0 || across + 1 >= (step == 1 ? Height : Width)) return -1;
        int side = step == 1 ? Width : 1;
        bool Narrow(int k) => !Open(bits, k - side) && !Open(bits, k + side);
        if (!Narrow(last) || !Narrow(last - step)) return -1;
        for (int n = 2; n <= 9 && n < along; ++n)
        {
            int cell = last - n * step;
            if (!Narrow(cell)) return -1;
            if (Open(bits, cell))
                return n >= 5 && Open(bits, cell - step) && Narrow(cell - step) ? cell + step : -1;
        }
        return -1;
    }

    // Check both entry turns and the entire aisle, including its centre.
    // A ramp can miss opposite sides of the same row at its two ends.
    // Its slope is at most 1:2. With 1/32 steps, a .031 margin leaves
    // more than .012 between samples even on the steepest ramp.
    internal bool ClearAisle(int first, int last, int step, int shift, Func<float, float, bool> clear,
        bool ramp = false)
    {
        if (Unit != .25f || step != 1 && step != Width || first < step || last >= Cells - step ||
            (last - first < 2 * step && (last != first || ramp)) ||
            last - first > 6 * step || (last - first) % step != 0 ||
            step == 1 && (first - 1) / Width != (last + 1) / Width || shift is < -4 or > 4) return false;
        int length = ((last - first) / step + 2) * 8;
        float x = X(first - step), y = Y(first - step);
        if (ramp && Math.Abs(shift) != 4) return false;
        bool Sample(int ahead, float side) => clear(
            x + (step == 1 ? ahead / 32f : side), y + (step == 1 ? side : ahead / 32f));
        for (int i = 0; i < Math.Abs(shift); ++i)
        {
            float side = i * Math.Sign(shift) / 32f;
            if (!Sample(0, ramp ? -side : side) || !Sample(length, side)) return false;
        }
        for (int i = 0; i <= length; ++i)
        {
            float offset = ramp ? SlopedAisle.Rise((i - 8f) / (length - 16), Math.Sign(shift)) : shift / 32f;
            if (!Sample(i, offset)) return false;
        }
        return true;
    }

    internal int[] Regions(byte[] bits, bool labels = false)
    {
        if (!Valid || bits.Length != Cells / 8) return [];
        var sizes = new int[Cells];
        var queue = new int[Cells];
        int end = 0;
        void Visit(int k)
        {
            if (k < 0 || k >= sizes.Length || sizes[k] != 0 || !Open(bits, k)) return;
            sizes[k] = -1;
            queue[end++] = k;
        }
        for (int i = 0; i < Cells; ++i)
        {
            if (sizes[i] != 0 || !Open(bits, i)) continue;
            end = 0;
            Visit(i);
            for (int j = 0; j < end; ++j)
            {
                int cell = queue[j];
                if (cell % Width > 0) Visit(cell - 1);
                if (cell % Width < Width - 1) Visit(cell + 1);
                Visit(cell - Width);
                Visit(cell + Width);
            }
            // Positive component IDs distinguish separate floors of equal size.
            for (int j = 0; j < end; ++j) sizes[queue[j]] = labels ? i + 1 : end;
        }
        return sizes;
    }

    // A short side passage can terminate just behind a cabinet. If the
    // padded grid missed a single threshold, measure the entire crossing
    // at finer resolution. Never join two open decks across a thin wall.
    internal SlopedAisle[] Recesses(byte[] bits, Func<float, float, bool> clear, int capacity)
    {
        if (!Valid || Unit != .25f || bits.Length != Cells / 8 || capacity is < 1 or > 8) return [];
        int[] sizes = Regions(bits);
        var found = new SlopedAisle[capacity];
        int count = 0, tested = 0;
        for (int i = 2 * Width; i < Cells - 2 * Width && count < capacity && tested < 4; ++i)
        {
            if (sizes[i] != 0 || i % Width < 2 || i % Width >= Width - 2) continue;
            int step = sizes[i - 1] != 0 && sizes[i + 1] != 0 ? 1 : Width;
            int side = step == 1 ? Width : 1;
            int a = sizes[i - step], b = sizes[i + step];
            if (Math.Min(a, b) is < 2 or > 8 || Math.Max(a, b) < 9 ||
                sizes[i - side] != 0 || sizes[i + side] != 0 ||
                sizes[i - 2 * step] == 0 || sizes[i + 2 * step] == 0) continue;
            ++tested;
            // Prefer a modest offset. The centre already failed the first
            // survey. Check both turns as well as the long axis of the step.
            foreach (int shift in new[] { 2, -2, 1, -1, 3, -3, 0, 4, -4 })
            {
                if (!ClearAisle(i, i, step, shift, clear)) continue;
                found[count++] = new(i, i, step, 0, shift);
                break;
            }
        }
        Array.Resize(ref found, count);
        return found;
    }

    // An open cell inside a cabinet or beyond the hull is a poor landing.
    // Use only for a ship where each playable deck has a known ladder.
    // A partial survey or a missing landing leaves the original grid alone.
    internal byte[]? LadderDecks(byte[] bits, (float X, float Y, float Reach)[] stops)
    {
        if (!Valid || Unit != .25f || bits.Length != Cells / 8 || stops.Length is < 2 or > 24) return null;
        int[] labels = Regions(bits, labels: true);
        var keep = new bool[Cells + 1];
        int decks = 0, total = 0;
        foreach (var (x, y, reach) in stops)
        {
            if (!InWorld(x, y) || reach is not (>= .14f and <= 2f)) return null;
            int at = Cell(x, y), span = (int)Math.Ceiling(reach / Unit);
            float best = reach * reach;
            int found = 0;
            for (int row = -span; row <= span; ++row)
            for (int col = -span; col <= span; ++col)
            {
                int k = at + row * Width + col;
                if (at % Width + col < 0 || at % Width + col >= Width || !Open(bits, k)) continue;
                float dx = X(k) - x, dy = Y(k) - y, d = dx * dx + dy * dy;
                if (d > best) continue;
                found = labels[k];
                best = d;
            }
            if (found == 0) return null;
            if (!keep[found]) ++decks;
            keep[found] = true;
        }
        var inside = new byte[bits.Length];
        for (int i = 0; i < labels.Length; ++i)
        {
            if (!keep[labels[i]]) continue;
            if (i < Width || i >= Cells - Width || i % Width == 0 || i % Width == Width - 1) return null;
            inside[i / 8] |= (byte)(1 << (i % 8));
            ++total;
        }
        return decks < 2 || total < Math.Min(1500, Cells / 32) ? null : inside;
    }

    // Find a surveyed position with at least one entrance. Prefer a little
    // room to stop below the panel. The final interaction tests live reach.
    internal int PanelCell(byte[] bits, float x, float y, float range, bool below)
    {
        if (!Valid || Unit != .25f || bits.Length != Cells / 8 || !InWorld(x, y) ||
            range is not (>= .1f and <= 5f)) return -1;
        int at = Cell(x, y), found = -1;
        float span = range + .15f, best = span * span;
        int limit = (int)Math.Ceiling(span / Unit);
        for (int row = -limit; row <= limit; ++row)
        for (int col = -limit; col <= limit; ++col)
        {
            int k = at + row * Width + col;
            if (at % Width + col <= 0 || at % Width + col >= Width - 1 || !Open(bits, k) ||
                !(Open(bits, k-1) || Open(bits, k+1) || Open(bits, k-Width) || Open(bits, k+Width))) continue;
            float dx = X(k) - x, dy = Y(k) - y, d = dx * dx + dy * dy;
            if (d >= best || below && dy > -.1f) continue;
            best = d;
            found = k;
        }
        return found;
    }

    // A ship without marked rooms may also have a large, open exterior.
    // Keep the nearest clear point to each tile centre on ONE connected
    // floor. Sample the whole deck evenly instead of filling up in one corner.
    internal int[] Patches(int[] labels, int component, int limit)
    {
        if (!Valid || labels.Length != Cells || component <= 0 || limit is < 1 or > 36) return [];
        int span = (int)Math.Ceiling(3.5f / Unit);
        int columns = (Width + span - 1) / span;
        var best = new int[columns * ((Height + span - 1) / span)];
        Array.Fill(best, -1);
        int Distance(int i)
        {
            int dx = i % Width % span - span / 2, dy = i / Width % span - span / 2;
            return dx * dx + dy * dy;
        }
        for (int i = Width + 1; i < Cells - Width - 1; ++i)
        {
            if (labels[i] != component || i % Width == 0 || i % Width == Width - 1 ||
                !(labels[i - 1] == component && labels[i + 1] == component ||
                  labels[i - Width] == component && labels[i + Width] == component)) continue;
            int tile = (i / Width / span) * columns + i % Width / span;
            if (best[tile] < 0 || Distance(i) < Distance(best[tile])) best[tile] = i;
        }
        int count = 0;
        foreach (int index in best)
            if (index >= 0) best[count++] = index;
        var result = new int[Math.Min(count, limit)];
        for (int i = 0; i < result.Length; ++i)
            result[i] = best[(2 * i + 1) * count / (2 * result.Length)];
        return result;
    }

    // A bearing to a painted target is a public landmark, not a route.
    // Test the square footprint before rounding the angle to an octant.
    private static readonly string[] Bearings = ["→", "↗", "↑", "↖", "←", "↙", "↓", "↘"];
    internal static string PadBearing(float dx, float dy, float half)
    {
        if (!float.IsFinite(dx) || !float.IsFinite(dy) || !(half is > 0 and <= 2)) return "";
        if (MathF.Max(MathF.Abs(dx), MathF.Abs(dy)) <= half) return "•";
        int octant = (int)MathF.Round(MathF.Atan2(dy, dx) * (4 / MathF.PI));
        return Bearings[octant & 7];
    }

    // Roomless LevelImposter floors sometimes have no public landmarks
    // at all. Try a small fan of short walks in each direction from the
    // spawn centre. The host checks path clearance and standing room.
    // Favor opposite sides before adjacent sites, without random choices.
    internal static (float X, float Y, float Half)[] FloorPads(
        float x, float y, int limit, Func<float, float, float, bool> fits)
    {
        if (!InWorld(x, y) || limit is < 1 or > 6) return [];
        var result = new (float X, float Y, float Half)[limit];
        int n = 0;
        foreach (float reach in new[] { 7f, 5f, 3.5f, 2f })
        {
            float half = reach >= 5 ? 1.35f : reach > 2 ? 1f : .7f;
            foreach (int angle in new[] { 0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15 })
            {
                float a = angle * (MathF.PI / 8);
                float px = x + reach * MathF.Cos(a), py = y + reach * MathF.Sin(a);
                if (!InWorld(px - half, py - half) || !InWorld(px + half, py + half)) continue;
                bool clear = true;
                for (int j = 0; j < n; ++j)
                {
                    var pad = result[j];
                    if (Math.Max(Math.Abs(px - pad.X), Math.Abs(py - pad.Y)) < half + pad.Half + .85f)
                    { clear = false; break; }
                }
                if (!clear || !fits(px, py, half)) continue;
                result[n++] = (px, py, half);
                if (n == limit) return result;
            }
        }
        return result[..n];
    }

    // Use distinct parts of the same surveyed floor when the host has
    // more Mind Game groups than the ship has individual rooms.
    internal int[] GroupSites(byte[] bits, float x, float y, int requested)
    {
        if (!Valid || requested is < 1 or > 7 || bits.Length != Cells / 8 || !InWorld(x, y)) return [];
        int entry = Approach(bits, x, y, (_, _) => true);
        if (entry < 0 || Math.Abs(X(entry) - x) > 4 || Math.Abs(Y(entry) - y) > 4) return [];
        var zones = Regions(bits, labels: true);
        // Restrict the candidate set before sampling. Sampling a whole
        // large level first can miss every cell near the group board.
        for (int i = 0; i < zones.Length; ++i)
        {
            float dx = X(i) - x, dy = Y(i) - y;
            if (dx * dx + dy * dy > 100) zones[i] = 0;
        }
        var options = Patches(zones, zones[entry], 36);
        int n = 1;
        int[] chosen = new int[requested];
        chosen[0] = entry;
        while (n < requested)
        {
            float best = 1;
            int next = -1;
            foreach (int cell in options)
            {
                float clearance = float.MaxValue;
                for (int k = 0; k < n; ++k)
                {
                    float sx = X(chosen[k]) - X(cell), sy = Y(chosen[k]) - Y(cell);
                    clearance = Math.Min(clearance, sx * sx + sy * sy);
                }
                if (clearance > best) { best = clearance; next = cell; }
            }
            if (next < 0) break;
            chosen[n++] = next;
        }
        return chosen[..n];
    }

    // The center of a public room can be a table, a wall or even the
    // empty part of a concave collider. Test a bounded sample of nearby
    // floor on each side, in increasing distance order. Only the host
    // can confirm that the guest's feet would still be in this room.
    internal int Approach(byte[] bits, float x, float y, Func<float, float, bool> inside, int[]? sizes = null)
    {
        if (!Valid || !InWorld(x, y) || bits.Length != Cells / 8) return -1;
        int center = Cell(x, y), column = center % Width;
        bool Clear(int c) => c % Width > 0 && c % Width < Width - 1 && Open(bits, c) &&
            (Open(bits, c - 1) && Open(bits, c + 1) || Open(bits, c - Width) && Open(bits, c + Width));
        bool Pocket(int c) => sizes?.Length == Cells && sizes[c] * Unit * Unit < 3;
        if (Clear(center) && !Pocket(center) && inside(X(center), Y(center))) return center;
        Span<float> best = stackalloc float[8];
        Span<int> nearest = stackalloc int[8];
        best.Fill(3.75f * 3.75f);
        nearest.Fill(-1);
        int reach = (int)Math.Ceiling(3.75f / Unit);
        for (int dy = -reach; dy <= reach; ++dy)
            for (int dx = -reach; dx <= reach; ++dx)
            {
                if (column + dx <= 0 || column + dx >= Width - 1 || dx == 0 && dy == 0) continue;
                int j = center + dy * Width + dx;
                if (!Clear(j) || Pocket(j)) continue;
                float a = X(j) - x, b = Y(j) - y;
                int sector = (a < 0 ? 1 : 0) + (b < 0 ? 2 : 0) + (Math.Abs(a) > Math.Abs(b) ? 4 : 0);
                float cost = a*a + b*b;
                if (cost >= best[sector]) continue;
                best[sector] = cost;
                nearest[sector] = j;
            }
        for (int i = 0; i < nearest.Length; i++)
        {
            int k = -1;
            for (int j = 0; j < nearest.Length; ++j)
                if (nearest[j] >= 0 && (k < 0 || best[j] < best[k])) k = j;
            if (k < 0) break;
            int cell = nearest[k];
            if (inside(X(cell), Y(cell))) return cell;
            nearest[k] = -1;
        }
        return sizes == null ? -1 : Approach(bits, x, y, inside);
    }

    internal static void Exclude(byte[] path, byte[] forbidden)
    {
        if (path.Length != forbidden.Length) throw new ArgumentException("Room chart has different dimensions");
        for (int i = 0; i < path.Length; ++i) path[i] &= (byte)~forbidden[i];
    }

    // With few room colliders a switch or a single panel is a poor
    // estimate of the extent of a map. Also use its public spawn anchors.
    // A default zero anchor should not pull a distant ship back to origin.
    internal static DeckGrid Sparse(float left, float bottom, float right, float top,
        float startX, float startY, float meetingX, float meetingY)
    {
        void Include(float x, float y)
        {
            if (!InWorld(x, y) || (x == 0 && y == 0)) return;
            left = Math.Min(left, x);
            bottom = Math.Min(bottom, y);
            right = Math.Max(right, x);
            top = Math.Max(top, y);
        }
        Include(startX, startY);
        Include(meetingX, meetingY);
        if (left > right || bottom > top ||
            (left >= -15 && right <= 15 && bottom >= -15 && top <= 15))
            return Fit(-50, -50, 50, 50);
        // Leave room beyond the outermost station. The survey cost is
        // still bounded for ships with very distant meeting points.
        float dx = Math.Max(10, 37 - (right - left) / 2);
        float dy = Math.Max(10, 37 - (top - bottom) / 2);
        return Fit(left - dx, bottom - dy, right + dx, top + dy);
    }

    internal static DeckGrid Fit(float left, float bottom, float right, float top)
    {
        if (!(left < right && bottom < top && float.IsFinite(left + bottom + right + top)))
            return new(248, 249, .4f, -49.4f, -49.6f);
        // Keep local precision on a small layout far from the origin.
        // A huge level gets a coarser planning grid, never more survey
        // work per tick. The independent live stride sweep remains exact.
        float bound = left < -50 || right > 50 || bottom < -50 || top > 50 ? 500 : 50;
        left = Math.Clamp(MathF.Floor(left - 5), -bound, bound - 5);
        bottom = Math.Clamp(MathF.Floor(bottom - 5), -bound, bound - 5);
        right = Math.Clamp(MathF.Ceiling(right + 5), 5 - bound, bound);
        top = Math.Clamp(MathF.Ceiling(top + 5), 5 - bound, bound);
        foreach (float unit in new[] { .25f, .3125f, .375f, .4f, .5f, .625f, .75f, 1f, 1.5f, 2f, 2.5f, 3f, 4f })
        {
            int width = Math.Min((int)(2 * bound / unit) & ~7,
                Math.Max(8, ((int)Math.Ceiling((right - left) / unit) + 7) & ~7));
            int height = Math.Min((int)(2 * bound / unit), Math.Max(8, (int)Math.Ceiling((top - bottom) / unit)));
            if (width > 400 || height > 400 || width * height > MaxCells) continue;
            float x = Math.Clamp((left + right - (width - 1) * unit) / 2, -bound, bound - (width - 1) * unit);
            float y = Math.Clamp((top + bottom - (height - 1) * unit) / 2, -bound, bound - (height - 1) * unit);
            return new(width, height, unit, x, y);
        }
        throw new InvalidOperationException("Unrepresentable map bounds");
    }
    internal float X(int cell) => Left + cell % Width * Unit;
    internal float Y(int cell) => Bottom + cell / Width * Unit;
    internal int Cell(float x, float y) =>
        Math.Clamp((int)Math.Round((x - Left) / Unit), 0, Width - 1) +
        Width * Math.Clamp((int)Math.Round((y - Bottom) / Unit), 0, Height - 1);
    internal bool Open(byte[] bits, int cell) => cell >= 0 && cell < Cells &&
        bits.Length == Cells / 8 && (bits[cell / 8] & (1 << (cell % 8))) != 0;
}
internal static class FloorGrid
{
    internal static int Cells => DeckGrid.Original.Cells;
    internal static int Cell(float x, float y) => DeckGrid.Original.Cell(x, y);
    // A chart can span the role intro and play only if the actual feet and
    // static collision layers agree. Tolerance is well below one grid cell.
    internal static bool SameFootprint(float x, float y, float padding, int mask,
        float liveX, float liveY, float livePadding, int liveMask) =>
        mask != 0 && mask == liveMask && Math.Abs(x - liveX) <= .02f &&
        Math.Abs(y - liveY) <= .02f && Math.Abs(padding - livePadding) <= .02f;
}
internal sealed record TeamMember(int Id, int Color);
internal sealed record PersonalOptions(float Kill, float Engineer, float VentDuration, float Shift, float ShiftDuration,
    float Phantom, float PhantomDuration, float Protect, bool Pets, bool GhostTasks,
    float VitalDelay, float VitalBattery, float TrackDelay, float TrackDuration, float TrackCooldown,
    float JudgeThreshold, float SpiritCooldown);
internal sealed record VisibleSign(int Player, string Marks, bool Threat, bool Friendly, bool Designated,
    string Title, string Clue, string Badge = "");
internal sealed record InstrumentDisplay(int Serial, string Function, int Bearing, int[] Down, int Remaining);
internal sealed record RoleSignals(int Hooks, bool PetAttack, bool PetSkill, bool VoteSelect, bool Blocked,
    bool Necronomicon, int Done, int Total, string[] Cues, VisibleSign[] Signs,
    InstrumentDisplay Instrument, int[] Images, int JudgeBase, int Direction, int Region, int Restricted,
    int Timer, bool Hold, bool Overrule);
internal sealed record UseState(ushort VentSid, byte ScanRequest, byte ScanRelease, byte ScanCounter,
    bool Pet, float PetX, float PetY, long Speech, long Murder, uint LastTarget, long Sabotages,
    int Visuals, int ReactorHand, bool Judge, bool SelectMeeting, RoleSignals? Signals,
    int ArmedTarget = -1, string SpeechMark = "", int Tags = -1)
{
    // Only used inside the helper and managed client. A counted speech event
    // alone could be a mod notification borrowing the same speaker object.
    internal static string Mark(string text) => string.IsNullOrWhiteSpace(text) || text.Length > 128
        ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(text.Trim())));
}
internal sealed record OwnPowers(string Role, string[] Modifiers, string Faction, string Basis,
    bool Tasks, bool Kill, bool Sabotage, bool Vent, bool Report, bool Pet, bool AbilityReady,
    float Charges, float Cooldown, float Range, bool Shifted, bool Invisible, bool Immobile,
    string Ghost, TeamMember[] Allies, string Notice, PersonalOptions Options);
// Only this guest's stationary playback buffer. This is never a walk
// permit, a task surface, or part of the model's player observation.
internal sealed record WaitingTail(ushort Sequence, short Count, float X, float Y)
{
    // Receiver sometimes keeps copies of the last position after playback stops.
    // A closed loop with one travelling point is NOT a stopped receiver.
    internal static bool AtRest(long heldMs, int count, float speedSquared, float transformGap,
        float maxDistance) =>
        heldMs >= 625 && count is >= 2 and <= MotionSample.RefillWindow &&
        speedSquared is >= 0 and <= .0001f && transformGap is >= 0 and < .01f &&
        maxDistance is >= 0 and <= .004f;
}

internal sealed record MatchView(long Tick, long Round, uint Ship, int Phase, int Host,
    Identity Actor, long Revision, long Life, uint Physics, bool Dead, bool Ready, bool InVent,
    int Inside, string Area, int Color, float X, float Y, WalkSurface? Walk, OwnPowers? Powers,
    Encounter[] Nearby, BodyMarker[] Bodies, Duty[] Tasks, Passage[] Vents, Crisis[] Alarms,
    Station? Button, Debate? Meeting, bool CanSabotage, int Reported, int Errors, UseState? Uses = null,
    CameraConsole? Cameras = null, WaitingTail? Waiting = null, Playfield? Field = null, SpawnMenu? Spawn = null)
{
    internal bool Valid(Room room, Identity id, long now) =>
        Tick > 0 && now >= Tick && now - Tick <= 600 && Actor == id && id.Valid(room.Host) &&
        Host == room.Host && Phase == (int)room.Phase && Ship == room.Ship && Round == room.Round &&
        RoomMatches(room) && Revision > 0 && Life > 0 && Physics > 0 &&
        DeckGrid.InWorld(X, Y) &&
        (Walk?.Grid == null || Walk.Grid.Valid) &&
        (Walk?.Slopes == null || !Dead && !InVent && Walk.Grid is { Valid: true } grid &&
            Phase == (int)RoomPhase.Playing && Walk.Floor is { Length: > 0 } &&
            Walk.Slopes.Length is > 0 and <= 8 && Array.TrueForAll(Walk.Slopes, s => s != null && s.Valid(grid))) &&
        (Walk?.Doors == null || !Dead && !InVent && Walk.Doors.Length <= 8 &&
            Array.TrueForAll(Walk.Doors, d => d is { Valid: true })) &&
        (Walk?.Transfers == null || !Dead && !InVent && Phase == (int)RoomPhase.Playing &&
            Field != null && Field.Map == room.Map && Walk.Transfers.Length <= 32 &&
            Array.TrueForAll(Walk.Transfers, t => t is { Valid: true } &&
                (t.Kind != TransferKind.Lift || Field.Provider == "Submerged" && room.Map == 6))) &&
        (Spawn == null || (Field is { Map: 4, Provider: "Stock" } && !Dead && !InVent &&
            Phase == (int)RoomPhase.Playing && Spawn.Token > 0 && Tick - Spawn.Token is >= 0 and <= 17500 &&
            Spawn.Options is > 0 and < 64 && Spawn.Sequence is >= 0 and <= ushort.MaxValue &&
            Spawn.Buffer is >= 1 and <= 1024)) &&
        (Field == null || Field.ValidLayout && Field.Map == room.Map && Field.Places is { Length: <= 48 } &&
            Field.Mode is { Length: >= 1 and <= 32 }) &&
        Nearby is { Length: <= 14 } && Bodies is { Length: <= 15 } && Tasks is { Length: <= 30 } &&
        ValidSight() &&
        Array.TrueForAll(Tasks, t => t != null && (!t.Submerged ||
            t.Map == 6 && Field is { Map: 6, Provider: "Submerged" } &&
            t.Type is >= 128 and <= 137 or >= 139 and <= 151)) &&
        Vents is { Length: <= 32 } && Alarms is { Length: <= 8 } &&
        Array.TrueForAll(Alarms, a => a != null && (a.System != Crisis.Oxygen ||
            !Dead && Meeting == null && Phase == (int)RoomPhase.Playing && a.ValidMask(Field))) &&
        (Powers == null || Powers.Modifiers is { Length: <= 64 } && Powers.Allies is { Length: <= 14 }) &&
        (Meeting == null || room.Phase == RoomPhase.Meeting && Meeting.Number != 0 &&
            Meeting.BallotPhase is >= 0 and <= 2 && Meeting.Players is { Length: > 0 and <= 15 });

    // Markers can reference an existing room or a corridor, never a
    // temporary objective, task panel or arbitrary mod-provided label.
    private bool SightPlace(int id)
    {
        if (id == 0) return true;
        if (id is < 64 or >= 104 || Field == null) return false;
        foreach (var place in Field.Places)
            if (place?.Id == id) return true;
        return false;
    }

    private bool ValidSight()
    {
        foreach (var person in Nearby)
            if (person == null || person.Place != -1 &&
                (!person.Visible || person.Id < 0 || person.Color < 0 || !SightPlace(person.Place))) return false;
        foreach (var body in Bodies)
            if (body == null || body.Place != -1 && !SightPlace(body.Place)) return false;
        return true;
    }

    private static bool RoomMatches(Room room) =>
        room.Phase is RoomPhase.Playing or RoomPhase.Meeting && room.Ship > 0 && room.Round > 0;
}

// Only the local transport reads this startup page. Do not put map file
// identifiers, module declarations or connection data in a player view.
internal sealed record MapModules(long Session, int Pid, byte[] Client, byte[] Server,
    Guid Level, Guid Lobby, float Left = -50, float Right = 50, float Bottom = -50, float Top = 50,
    bool Submarine = false)
{
    // NetHelpers is shared by every ship, including the waiting room. Map
    // mods can change it on startup even when the selected map is vanilla.
    internal bool ValidAxes => Left is >= -500 and <= -23 && Right is >= 19 and <= 500 &&
        Bottom is >= -500 and <= -19 && Top is >= 7 and <= 500;
    internal bool StockAxes => Left == -50 && Right == 50 && Bottom == -50 && Top == 50;
    internal bool SameInstallation(MapModules other) => other.Left == Left && other.Right == Right &&
        other.Bottom == Bottom && other.Top == Top && Submarine == other.Submarine &&
        other.Client != null && other.Server != null &&
        Client.AsSpan().SequenceEqual(other.Client) && Server.AsSpan().SequenceEqual(other.Server);
}

internal sealed partial class SessionMap
{
    private MapModules? lastModules;
    private int moduleStamp;

    internal int PublishModules(MapModules modules)
    {
        if (!publisher) throw new InvalidOperationException("Publisher only");
        if (modules == lastModules) return moduleStamp;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(modules, Format);
        if (bytes.Length > ExtensionSize - 16) throw new InvalidOperationException("Map module limit");
        int stamp = checked(moduleStamp + 2);
        view.Write(ExtensionPage, stamp - 1);
        Thread.MemoryBarrier();
        view.Write(ExtensionPage + 4, bytes.Length);
        view.WriteArray(ExtensionPage + 16, bytes, 0, bytes.Length);
        Thread.MemoryBarrier();
        view.Write(ExtensionPage, stamp);
        lastModules = modules;
        moduleStamp = stamp;
        return stamp;
    }

    internal MapModules? ReadModules(Room room)
    {
        if (publisher) throw new InvalidOperationException("Reader only");
        int stamp = view.ReadInt32(ExtensionPage);
        if (stamp <= 0 || (stamp & 1) != 0 || stamp != room.Extensions) return null;
        Thread.MemoryBarrier();
        int length = view.ReadInt32(ExtensionPage + 4);
        if (length is <= 0 or > ExtensionSize - 16) return null;
        var bytes = new byte[length];
        if (view.ReadArray(ExtensionPage + 16, bytes, 0, length) != length) return null;
        Thread.MemoryBarrier();
        if (view.ReadInt32(ExtensionPage) != stamp) return null;
        var loaded = JsonSerializer.Deserialize<MapModules>(bytes, Format);
        return loaded?.Session == room.Session && loaded.Pid == room.Pid && loaded.ValidAxes &&
            loaded.Client != null && loaded.Server != null ? loaded : null;
    }

    // One publisher and a bounded per-recipient page. Odd stamps mean a write is in progress.
    // Larger bounded pages hold the live collision grid plus Airship console data.
    private const int PageBytes = 65536;
    private static int Page(int slot) => slot is >= 0 and < Slots
        ? Size * (1 + 2 * Slots) + slot * PageBytes : throw new ArgumentOutOfRangeException(nameof(slot));
    private readonly long[] readVersions = new long[Slots];
    private readonly MatchView?[] readCache = new MatchView?[Slots];
    private static readonly JsonSerializerOptions Format = new() { MaxDepth = 10 };

    internal void PublishMatch(int slot, MatchView? snapshot)
    {
        if (!publisher) throw new InvalidOperationException("Publisher only");
        int offset = Page(slot);
        if (snapshot == null) { view.Write(offset, 0L); return; }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Format);
        if (bytes.Length > PageBytes - 16)
        {
            view.Write(offset, 0L);
            throw new InvalidOperationException("Private view exceeds page");
        }
        // The revision must survive clearing a page, including after a new binding.
        long stamp = checked((view.ReadInt64(offset + 8) & ~1L) + 2);
        view.Write(offset, stamp - 1);
        Thread.MemoryBarrier();
        view.Write(offset + 8, stamp);
        view.WriteArray(offset + 16, bytes, 0, bytes.Length);
        Thread.MemoryBarrier();
        view.Write(offset, (stamp << 17) | (long)(bytes.Length << 1));
    }

    internal MatchView? ReadMatch(int slot)
    {
        int offset = Page(slot);
        for (int attempt = 0; attempt < 3; ++attempt)
        {
            long stamp = view.ReadInt64(offset);
            if (stamp <= 0) return null;
            if ((stamp & 1) != 0) { Thread.SpinWait(32); continue; }
            if (readVersions[slot] == stamp) return readCache[slot];
            int size = (int)((stamp & 131071L) >> 1);
            if (size <= 0 || size > PageBytes - 16) return null;
            Thread.MemoryBarrier();
            var bytes = new byte[size];
            if (view.ReadArray(offset + 16, bytes, 0, size) != size) return null;
            Thread.MemoryBarrier();
            if (view.ReadInt64(offset) != stamp) continue;
            var state = JsonSerializer.Deserialize<MatchView>(bytes, Format);
            readCache[slot] = state;
            readVersions[slot] = stamp;
            return state;
        }
        return null;
    }
}
