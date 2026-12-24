using System;
using System.Runtime.Versioning;
using UnityEngine;
using TMPro;
using Object = UnityEngine.Object;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class ControlDesk
    {
        private Texture2D art;
        private Sprite strip, solid;
        private bool dressed;
        private static readonly string[] ReadyTips = {
            "Choose a guest count, then press Add & run.",
            "Leave a seat open for each friend joining later.",
            "First match? Try three guests and one Impostor.",
            "Use Models & voting to choose the chat voice."
        };
        private static readonly string[] PlayTips = {
            "Pause to change models or remove guests.",
            "A good alibi has a witness. Ask who was there.",
            "Play Again brings the crew back after a match.",
            "Tell your friends which seats are AI guests."
        };

        private string LobbyTip(bool empty)
        {
            var tips = empty ? ReadyTips : PlayTips;
            return "<color=#FFB07A><b>TIP</b></color>    " + tips[(int)(Math.Max(0, now-openedAt)/8500 % tips.Length)];
        }

        private void LoadArt()
        {
            if (strip && solid) return;
            using var file = typeof(PrivateHostPlugin).Assembly.GetManifestResourceStream("Orbit.png");
            using var data = new System.IO.MemoryStream();
            file.CopyTo(data);
            art = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            if (!ImageConversion.LoadImage(art, data.ToArray(), true)) throw new InvalidOperationException("Orbit.png");
            Sprite Region(Texture2D tex, Rect r) => Sprite.Create(tex, r, new(.5f,.5f), r.width, 0, SpriteMeshType.FullRect);
            strip = Region(art,new(0,art.height*.48f,art.width,art.width*.12f));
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
            Image(t,strip,0,1.65f,5.95f,.68f,.12f,Color.white);
            Image(t,solid,1.13f,1.65f,3.36f,.52f,.04f,new(6,14,36,218));
            Print(t,labels[0],"<b>EHR <color=#7CF4D8>AI</color></b>",-2.14f,1.76f,1.55f,2.55f);
            Print(t,labels[0],"<color=#C6D9FF>by TierneyJunior</color>",-2.14f,1.515f,1.75f,1.52f);
            labels[0].transform.localPosition = new(1.13f,1.73f,-.12f);
            labels[0].rectTransform.sizeDelta = new(3.25f,.36f);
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
            "000010000000100000001000000010000000111111110010000001001000001000100001000010000"
        };
        private Sprite Key(int w, int glyph)
        {
            if (keys.TryGetValue((w,glyph), out var found)) return found;
            const int height = 64;
            var pixels = new Color32[w*height];
            for (int y=0; y<height; y++)
            for (int x=0; x<w; x++)
            {
                int right = w-1-x, top = height-1-y;
                int edge = Math.Min(Math.Min(x,right),Math.Min(y,top));
                edge = Math.Min(edge, Math.Min(x+top-13,right+y-13)*7/10);
                if (edge < 0) continue;
                int shade = edge < 2 ? 19 : y < 8 ? 54 : edge < 4 ? 189 :
                    top < 6 ? 235 : y < 11 ? 35 : 64+y/2;
                if (top >= 2 && top <= 5 && x > 19 && x < Math.Min(74,w/2)) shade=255;
                if (glyph != 0)
                {
                    int u = (x-18)/3, v = (top-16)/3;
                    if (x>=18 && top>=16 && u<9 && v<9 && Marks[glyph][v*9+u]=='1') shade=255;
                    if (x==60 && y>18 && top>15) shade=161;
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
            Color32 ink = !row.Enabled ? new(116,127,141,255) :
                index == 11 || row.Tint.Equals(Danger) ? new(255,106,84,255) :
                row.Tint.Equals(On) ? new(26,245,190,255) :
                row.Tint.Equals(Accent) ? new(82,193,255,255) : new(143,173,206,255);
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
                lamps[i] = Image(t,solid,-.34f+i*.21f,1.51f,.17f,.055f,-.02f,Color.white);
            counter = Image(t,Key(185,0),-1.48f,.98f,1.28f,.42f,.04f,new(65,135,153,255));
            for (int i=0; i<rows.Count; i++)
            {
                var row=rows[i];
                var b=row.Widget;
                var scale=b.transform.localScale;
                int icon = i switch { 3=>1, 7=>2, 8=>3, 9=>4, 10=>5, 11=>6, 12 or 31 or 42=>7, _=>0 };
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

        private void Gauges(bool visible)
        {
            if (counter.enabled != visible) counter.enabled=visible;
            for (int i=0; i<lamps.Length; i++)
            {
                var light=lamps[i];
                bool lit = visible && i < capacity;
                if (light.enabled != lit) light.enabled = lit;
                if (!lit) continue;
                Color32 tint = i>=occupied ? new Color32(59,77,99,255) :
                        i<occupied-active ? new Color32(255,174,91,255) : new Color32(66,242,219,255);
                if (!((Color32)light.color).Equals(tint)) light.color=tint;
            }
        }

        private void ReleaseArt()
        {
            foreach (var sprite in keys.Values)
            {
                Object.Destroy(sprite.texture);
                Object.Destroy(sprite);
            }
            keys.Clear();
            if (strip) Object.Destroy(strip);
            if (solid) Object.Destroy(solid);
            if (art) Object.Destroy(art);
        }
    }
}
