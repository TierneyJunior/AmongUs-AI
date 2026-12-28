using System;
using System.Runtime.Versioning;
using UnityEngine;
using TMPro;
using Object = UnityEngine.Object;

namespace EHR.PrivateHost;

// Host occupancy can advance one admission before the controller publishes
// its pending guest. Bound the previous human count by both observations.
// This is a display only. Room admission always uses current host capacity.
internal struct SeatDisplay
{
    internal int Humans, Joining, Open;
    internal void Read(int capacity, int occupied, int active, int pending, int batch, int target)
    {
        int maximum = Math.Max(1, occupied - active);
        int minimum = Math.Max(1, maximum - pending - (batch > 0 ? 1 : 0));
        Humans = Math.Clamp(Humans, minimum, maximum);
        int left = Math.Max(0, capacity - Humans - active);
        Joining = Math.Min(left, Math.Max(pending, batch > 0 ? target - active : 0));
        Open = left - Joining;
    }

    // Status and tips share a single clock so one cannot interrupt the
    // other mid-sentence. A negative index means show the room status.
    internal static long TipIndex(long elapsed)
    {
        long slot = Math.Max(0, elapsed) / 6500;
        return slot % 3 == 1 ? -1 : slot - (slot + 1) / 3;
    }

    internal static string VoteTip(int active, int occupied, bool withModel, bool quiet, long step)
    {
        if (active <= 0 || step < 0 || step % 3 != 0) return "";
        bool solo = occupied == active + 1;
        if (quiet && solo) return "Quiet vote can add up to 75s without chat.";
        if (!withModel || active < 7) return "";
        return solo ? "More voting time? Pause, then Models & voting."
                    : "Allow more time to talk in a big lobby.";
    }
}

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class ControlDesk
    {
        private readonly int[] crewStyles = { 0,1,2,3,4,5,0,1,2,3,4,5,0,1 };
        private readonly string[] landingText = new string[14];
        private int profileIndex;
        private bool keepHistory, keepReplay;
        private static readonly string[] Personalities = { "Scout", "Analyst", "Diplomat", "Maverick", "Skeptic", "Wildcard" };
        private static readonly string[] Traits = {
            "Curious, bold and quick to investigate.",
            "Checks timelines and looks for contradictions.",
            "Builds alliances and asks follow-up questions.",
            "Challenges the group with dry humor.",
            "Blunt about stories that sound too easy.",
            "Playful, unpredictable and willing to bluff."
        };

        private void ResetProfiles()
        {
            for (int i = 0; i < crewStyles.Length; i++) crewStyles[i] = i % 6;
            profileIndex = 0;
            keepHistory = keepReplay = false;
        }

        private void Landing(Action<int, string, bool, Color32> show, Action<int, string> set)
        {
            int state = System.Threading.Volatile.Read(ref launch);
            bool available = MapClients.Blocker.Length == 0;
            bool choice = phase == RoomPhase.Lobby && state is Idle or Finished or Attention;
            bool profiles = choice && page == Page.Profiles;
            bool guide = choice && page == Page.Guide;
            bool recap = (page is Page.Debrief or Page.Choices) && lobby && Live;
            bool front = choice && !profiles && !guide;
            for (int i = 0; i < rows.Count; i++)
            {
                bool visible = i switch {
                    12 => !(profiles || guide || recap),
                    42 => profiles || guide || recap,
                    44 or 45 or 46 or 47 or 57 => front,
                    >= 48 and <= 53 => profiles,
                    58 => guide,
                    59 => recap,
                    _ => false
                };
                var obj = rows[i].Button.gameObject;
                if (obj.activeSelf != visible) obj.SetActive(visible);
            }
            // Only update changed TMP strings. Don't regenerate the text mesh
            // for every label on every frame while waiting for the worker.
            var text = landingText;
            Array.Clear(text, 0, text.Length);
            text[0] = "LOCAL CREW";
            show(12, "Back", true, Accent);
            show(42, "Done", true, Accent);
            if (recap)
            {
                static string Unit(int count, string noun) => count == 1 ? noun : noun + "s";
                text[0] = "ROUND   /   " + debrief[0];
                if (page == Page.Choices)
                {
                    text[7] = "<color=#7CF4D8><b>What did the model choose?</b></color>";
                    text[3] = debrief[4] == 0 ? "No votes this round" :
                        debrief[7] + " of " + debrief[4] + " confirmed " + Unit(debrief[4], "vote");
                    text[11] = debrief[8] == 0 ? "No destinations reached" :
                        debrief[9] + " of " + debrief[8] + " " + Unit(debrief[8], "destination") + " reached";
                    text[9] = "<color=#B7D6F1>Local rules cover urgent or late decisions.</color>";
                    text[2] = "The mod steers each step.";
                    show(59, "Round totals", true, On);
                }
                else
                {
                    text[7] = "<color=#7CF4D8><b>" + debrief[1] + "</b></color> AI " + Unit(debrief[1], "guest") + " finished";
                    text[3] = debrief[2] + Unit(debrief[2], " task action") + "     /     " + debrief[5] + Unit(debrief[5], " report");
                    text[11] = debrief[3] + Unit(debrief[3], " meeting message") + "     /     " + debrief[4] + Unit(debrief[4], " vote");
                    text[9] = "<color=#B7D6F1>" + debrief[6] + " of " + debrief[1] + " AI " +
                              Unit(debrief[1], "guest") + " spoke in meetings.</color>";
                    text[2] = "Confirmed guest actions only.";
                    show(59, "Model choices", true, On);
                }
                show(42, "Back to crew", true, Accent);
            }
            else if (profiles)
            {
                int style = crewStyles[profileIndex];
                text[0] = "CREW PROFILES";
                show(48, "<", true, Accent);
                show(49, ">", true, Accent);
                text[3] = Traits[style];
                show(51, "Memory   " + (keepHistory ? "On" : "Off"), true, keepHistory ? On : Off);
                show(52, "Save replay   " + (keepReplay ? "On" : "Off"), true, keepReplay ? On : Off);
                show(53, "Reset choices", true, Off);
                text[9] = "Memory keeps counts and a favorite room across games.";
                text[10] = "Saved replays include guest roles, paths and chat on disk.";
                text[9] = "<color=#B7D6F1>" + text[9] + "</color>";
                text[10] = "<color=#FFBC92>" + text[10] + "</color>";
                show(50, "Guest " + (profileIndex+1).ToString("00") + "    /    " + Personalities[style] + "   >", true, On);
            }
            else if (guide)
            {
                text[0] = "FIRST GAME";
                text[7] = "<color=#7CF4D8>1</color>   Start built-in AI. Stay in the Local lobby.";
                text[3] = "2   Pick a number, then press Add & run.";
                text[11] = "3   Wait for guests to join before pressing Start.";
                text[9] = "<color=#B7D6F1>Silent bots play without chat or a language model.</color>";
                text[10] = "<color=#B7D6F1>My Ollama uses models you already have.</color>";
                show(58, "Start built-in AI", available, On);
                show(42, "Back", true, Accent);
            }
            else if (front)
            {
                text[0] = state == Attention ? "TRY AGAIN" : "LOCAL CREW";
                text[7] = state == Idle ? "<color=#7CF4D8><b>Play with AI guests</b></color>" :
                    state == Finished && returnSeconds == -3 ? "Low memory or disk space" :
                    state == Finished && returnSeconds == -4 ? "Session time reached" :
                    state == Finished && returnSeconds == -2 ? "Play Again timed out" : localStep;
                text[8] = state == Idle ? ModeNotice(displayedMap, displayedMode) is { Length: > 0 } note
                    ? note : $"{MapLabel(displayedMap)}   /   {ModeLabel(displayedMode)}   /   Local" : localHint;
                if (!available)
                {
                    text[7] = "Map check";
                    text[8] = MapClients.Blocker;
                }
                show(44, "Start built-in AI", available, On);
                show(45, "Silent bots", available, Accent);
                show(46, "My Ollama", available, Off);
                show(47, "Crew profiles", true, Accent);
                show(57, "How to play", true, Off);
                text[2] = state == Attention ? "Choose a crew to try again." : "Tell everyone before adding AI guests.";
            }
            else
            {
                bool waiting = state is Starting or Connected;
                text[7] = state == Uncertain ? "Session interrupted" :
                    !waiting ? "Start a crew from your Local lobby" :
                    stage == 4 || ended ? "Guests leaving..." :
                    latest > 0 ? "Checking your lobby" : localStep;
                text[3] = !waiting && state != Uncertain ? "Open Edit after the game." :
                    waiting && latest > 0 ? "The controls will return when the lobby is ready." : localHint;
                if (waiting && latest == 0)
                {
                    long elapsed = Math.Max(0, (now-startedAt)/1000);
                    text[9] = $"<color=#7CF4D8>{elapsed/60:00}:{elapsed%60:00}</color>   elapsed";
                }
                text[2] = waiting ? "It is safe to close this menu." :
                    "Use Play, then Local, then Classic.";
            }
            for (int i=0; i<text.Length; i++) set(i, text[i] ?? "");
        }

        private Texture2D art;
        private Sprite strip, solid, visor;
        private readonly System.Collections.Generic.Dictionary<(int,int,int,int),Sprite> pieces = new();

        // The path source and Unity use different origins. All controls
        // refer to pixel rectangles measured from the top left of the sheet.
        private Sprite Piece(int x, int y, int width, int height)
        {
            var id = (x,y,width,height);
            if (pieces.TryGetValue(id, out var sprite) && sprite && sprite.texture) return sprite;
            return pieces[id] = Sprite.Create(art, new(x, art.height-y-height, width,height),
                new(.5f,.5f), width, 0, SpriteMeshType.FullRect);
        }
        private bool dressed;
        private static readonly string[] ReadyTips = {
            "Choose a guest count, then press Add & run.",
            "Leave a seat open for each friend joining later.",
            "First match? Try three guests and one Impostor.",
            "Blue is human, mint is AI, amber is joining."
        };
        private static readonly string[] PlayTips = {
            "Pause to change models or remove guests.",
            "Last round shows reports, tasks and votes.",
            "Play Again brings the crew back after a match.",
            "Tell your friends which seats are AI guests."
        };

        private static readonly string[] ChatTips = {
            "A good alibi has a witness. Ask who was there.",
            "Ask a witness which way someone went.",
            "Each guest remembers its own view this round.",
            "Even a crewmate can bluff. Compare stories.",
            "Ask who was nearby when the lights went out."
        };

        private string LobbyTip(bool empty, long step)
        {
            const string tip = "<color=#FFB07A><b>TIP</b></color>    ";
            if (ModeNotice(displayedMap, displayedMode) is { Length: > 0 } note) return note;
            if (!RegularVote)
            {
                if (!empty && free == 0 && step % 5 == 1) return "Room full. Remove a guest to make space.";
                if (step % 3 == 0 && ModeTip(displayedMode) is { Length: > 0 } hint) return tip + hint;
                if (step % 3 == 1) return MapLabel(displayedMap) + "   /   " + ModeLabel(displayedMode);
                return tip + (empty ? ReadyTips[0] : PlayTips[2]);
            }
            // The extra ballot needs a solo host. Surface it when a busy
            // room benefits most and leave the choice with the host.
            string votes = SeatDisplay.VoteTip(active, occupied, model != 0,
                            quietSession > 0 && quietSession == seenSession, step);
            if (votes.Length > 0) return tip + votes;
            if (!empty && free == 0 && step % 5 == 1) return "Room full. Remove a guest to make space.";
            if (!empty && model != 0 && step % 3 == 2)
                return tip + ChatTips[(int)(step / 3 % ChatTips.Length)];
            var tips = empty ? ReadyTips : PlayTips;
            return tip + tips[(int)(step % tips.Length)];
        }

        private void LoadArt()
        {
            if (strip && solid && visor && art) return;
            using var file = typeof(PrivateHostPlugin).Assembly.GetManifestResourceStream("CrewNotice.png");
            using var data = new System.IO.MemoryStream();
            file.CopyTo(data);
            art = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            if (!ImageConversion.LoadImage(art, data.ToArray(), true)) throw new InvalidOperationException("CrewNotice.png");
            Sprite Region(Texture2D tex, Rect r) => Sprite.Create(tex, r, new(.5f,.5f), r.width, 0, SpriteMeshType.FullRect);
            if (art.width != 1200 || art.height != 2524) throw new InvalidOperationException("Notice size");
            pieces.Clear();
            strip = Piece(0,1350,1200,160);
            visor = Piece(1024,1510,85,90);
            solid = Region(Texture2D.whiteTexture,new(0,0,Texture2D.whiteTexture.width,Texture2D.whiteTexture.height));
        }

        private static GameObject Part(Transform parent, string name, float x, float y, float z)
        {
            var obj = new GameObject("EHRAI_" + name);
            obj.layer = parent.gameObject.layer;
            obj.transform.SetParent(parent,false);
            obj.transform.localPosition = new(x,y,z);
            return obj;
        }

        private static SpriteRenderer Image(Transform parent, Sprite sprite, float x, float y, float width, float height,
                                  float z, Color32 color)
        {
            var obj = Part(parent,"Backdrop",x,y,z);
            obj.transform.localScale = new(width, height*sprite.rect.width/sprite.rect.height, 1);
            var render = obj.AddComponent<SpriteRenderer>();
            render.sprite = sprite;
            render.color = color;
            return render;
        }

        private static TextMeshPro Print(Transform parent, TMP_Text sample, string text, float x, float y,
                                         float width, float size, float height = .38f)
        {
            var obj = Part(parent,"Lettering",x+width/2,y,-.14f);
            var label = obj.AddComponent<TextMeshPro>();
            label.font = sample.font;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.rectTransform.sizeDelta = new(width,height);
            label.richText = true;
            label.enableWordWrapping = false;
            label.fontSize = size;
            label.text = text;
            return label;
        }

        private void DressSheet()
        {
            dressed = false;
            openedAt = now;
            LoadArt();
            var t = sheet.transform;
            sheet.layer = labels[0].gameObject.layer;
            // Use the same vent metal and yellow note as the title notice.
            // Stay inside the existing EHR content well in Edit and General.
            Image(t,solid,0,-.35f,5.95f,3.32f,.21f,new(22,27,38,235));
            Image(t,strip,0,1.645f,5.95f,.79f,.12f,Color.white);
            var name = Print(t,labels[0],"<b>EHR AI</b>",-2.15f,1.76f,1.26f,2.43f);
            name.color = marker;
            var by = Print(t,labels[0],"by TierneyJunior",-2.15f,1.515f,1.28f,1.48f);
            by.enableAutoSizing = true;
            by.fontSizeMin = 1.15f;
            by.fontSizeMax = 1.48f;
            by.color = marker;
            labels[0].transform.localPosition = new(1.04f,1.72f,-.12f);
            labels[0].rectTransform.sizeDelta = new(3.20f,.35f);
            labels[0].fontSizeMax = 2.0f;
            labels[0].richText = labels[2].richText = true;
            labels[2].color = new Color32(193,222,247,255);
            labels[1].color = new Color32(124,244,216,255);
            FitControls(t);
            dressed = true;
        }

        private long openedAt;
        private readonly System.Collections.Generic.Dictionary<(int,int), Sprite> keys = new();
        private readonly SpriteRenderer[] lamps = new SpriteRenderer[15];
        private SpriteRenderer counter;

        // Nine-pixel stencils, top row first. Draw into the key once at creation.
        private static readonly string[] Marks = {
            "",
            "100000000110000000111100000111111000111111110111111000111100000110000000100000000",
            "001111100010000010100010001100010001100011101100000001100000001010000010001111100",
            "001100000111111111001100000000000110111111111000000110011000000111111111011000000",
            "000000110000001111011001111111100110111100000011000110000000110011000000011000000",
            "011111110100000001101010101100000001100000001011101110000110000000100000000000000",
            "000010000010010010100010001100010001100000001100000001100000001010000010001111100",
            "000010000000100000001000000010000000111111110010000001001000001000100001000010000",
            "011111110000000110000001010000010010000100010001000010010000010100000000000000000"
        };
        private Sprite Key(int w, int glyph)
        {
            // Unity can release unreferenced UI sprites on a scene change.
            if (keys.TryGetValue((w,glyph), out var found))
            {
                if (found && found.texture) return found;
                keys.Remove((w,glyph));
            }
            const int height = 64;
            var pixels = new Color32[w*height];
            for (int y=0; y<height; y++)
            for (int x=0; x<w; x++)
            {
                int right = w-1-x, top = height-1-y;
                // Round, inked push buttons with two flat shades. Keep the
                // label clear of the bevel even at the minimum menu scale.
                int uEdge = Math.Min(x,right), vEdge = Math.Min(y,top);
                int dx = Math.Max(0,14-uEdge), dy = Math.Max(0,14-vEdge);
                int edge = dx == 0 || dy == 0 ? Math.Min(uEdge,vEdge) : 14-(int)Math.Sqrt(dx*dx+dy*dy);
                if (edge < 0) continue;
                int shade = edge < 4 ? 12 : y < 12 ? 143 : top < 9 ? 255 : 232;
                if (top >= 9 && top <= 11 && x > 18 && x < Math.Min(65,w/2)) shade=255;
                if (glyph != 0)
                {
                    int u = (x-18)/3, v = (top-16)/3;
                    if (x>=18 && top>=16 && u<9 && v<9 && Marks[glyph][v*9+u]=='1') shade=30;
                    if (x==60 && y>18 && top>15) shade=130;
                }
                var c = (byte)shade;
                pixels[y*w+x] = new Color32(c,c,c,255);
            }
            var tex = new Texture2D(w,height,TextureFormat.RGBA32,false);
            tex.SetPixels32(pixels);
            tex.Apply(false,true);
            var sprite = Sprite.Create(tex,new(0,0,w,height),new(.5f,.5f),w,0,SpriteMeshType.FullRect);
            keys.Add((w,glyph),sprite);
            return sprite;
        }

        private static void Paint(Row row, int index)
        {
            Color32 ink = !row.Enabled ? new(80,89,103,255) :
                index is 11 or 54 || row.Tint.Equals(Danger) ? new(255,132,115,255) :
                row.Tint.Equals(On) ? new(117,255,159,255) :
                row.Tint.Equals(Accent) ? new(130,219,255,255) : new(211,220,226,255);
            row.Widget.Text.color = row.Enabled ? marker : new Color32(195,205,218,255);
            row.Face.color = ink;
            var hover = row.Widget.Rollover;
            if (hover)
            {
                hover.Target = row.Face;
                hover.OverColor = Color.Lerp(ink,Color.white,.68f);
                hover.ChangeOutColor(ink);
            }
        }

        private void FitControls(Transform t)
        {
            for (int i=0; i<lamps.Length; i++)
                lamps[i] = Image(t,visor,-.42f+i*.21f,1.505f,.198f,.175f,-.02f,Color.white);
            counter = Image(t,Key(185,0),-1.48f,.98f,1.28f,.42f,.04f,new(40,49,66,255));
            for (int i=0; i<rows.Count; i++)
            {
                var row=rows[i];
                var b=row.Widget;
                var scale=b.transform.localScale;
                int icon = i switch { 3 or 44 or 58=>1, 7 or 55 or 59=>2, 8 or 46 or 47=>3, 9 or 45=>4, 10 or 57=>5, 11 or 54=>6, 12 or 31 or 42 or 56=>7, _=>0 };
                var sprite=Key((int)(row.Width*150),icon);
                // A cloned toggle also has a rounded selection outline. It can
                // be reactivated by the game's navigation handler on hover.
                var oldFaces = b.GetComponentsInChildren<SpriteRenderer>(true);
                row.Face=Image(b.transform,sprite,0,0,row.Width/scale.x,.425f/scale.y,.025f,Color.white);
                foreach (var original in oldFaces) original.sprite = null;
                b.Text.fontSizeMax=row.Width < .7f ? 2.7f : 2.05f;
                if (icon != 0)
                {
                    b.Text.transform.localPosition += new Vector3(.20f/scale.x,0,0);
                    b.Text.rectTransform.sizeDelta=new(row.Width-.48f,.36f);
                }
            }
        }

        private SeatDisplay display;
        private int Joining => display.Joining;
        private int OpenSeats => display.Open;

        private void Gauges(bool visible)
        {
            if (counter.enabled != visible) counter.enabled=visible;
            int humans = display.Humans, reserved = Joining;
            for (int i=0; i<lamps.Length; i++)
            {
                var light=lamps[i];
                bool lit = visible && i < capacity;
                if (light.enabled != lit) light.enabled = lit;
                if (!lit) continue;
                Color32 tint = i < humans ? new Color32(155,193,255,255) :
                    i < humans + active ? new Color32(66,242,219,255) :
                    i < humans + active + reserved ? new Color32(255,174,91,255) :
                    new Color32(59,77,99,255);
                if (!((Color32)light.color).Equals(tint)) light.color=tint;
            }
        }

        private void ReleaseArt()
        {
            foreach (var sprite in keys.Values)
            {
                if (!sprite) continue;
                Object.Destroy(sprite.texture);
                Object.Destroy(sprite);
            }
            keys.Clear();
            foreach (var item in pieces.Values) if (item) Object.Destroy(item);
            pieces.Clear();
            if (solid) Object.Destroy(solid);
            if (art) Object.Destroy(art);
        }
    }
}
