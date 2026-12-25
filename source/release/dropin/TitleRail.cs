using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace EHR.PrivateHost;

// The pointer can change direction at any point. A VM pause must not turn
// a whole transition into a single frame, even if timeScale is zero.
internal struct PaperTravel
{
    internal float Position;
    internal bool Opening;
    internal bool AtRest => Opening ? Position >= 1 : Position <= 0;
    internal bool CanRead => Opening && AtRest;
    internal float Ease => Position * Position * (3f - 2f * Position);
    internal void Advance(float seconds)
    {
        float dt = Math.Clamp(seconds,0,.045f);
        Position = Math.Clamp(Position + dt * (Opening ? 1f/.36f : -1f/.31f),0,1);
    }
}

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class ControlDesk
    {
        private readonly List<(SpriteRenderer stock, SpriteRenderer skin)> skins = new();
        private readonly List<(Transform button, float y, float shift)> offsets = new();
        private readonly List<AspectPosition> anchors = new();
        private readonly List<PassiveButton> nativeKeys = new();
        private readonly List<PassiveButton> paperKeys = new();
        private UnityAction dismiss;
        private GameObject stub;
        private SpriteRenderer stubInk;
        private Sprite rest, lit;
        private bool pointed, waiting;
        private float noticeScale;
        private Vector3 noticeHome, pocket;
        private PaperTravel travel;
        private int frames;
        private long started, waitUntil;
        private SpriteRenderer movingPanel;

        private bool PanelInWay() => movingPanel && movingPanel.gameObject.activeInHierarchy &&
            movingPanel.bounds.min.x < noticeHome.x + 2.76f*noticeScale;

        // Use the native face only to measure the artwork. All hit areas,
        // text, translations, icons, badges and click handlers stay native.
        private static bool Measure(PassiveButton b, out Bounds rect)
        {
            rect = default;
            if (!b || !b.inactiveSprites || !b.activeSprites) return false;
            var bg = b.inactiveSprites.activeInHierarchy ? b.inactiveSprites : b.activeSprites;
            var back = bg.GetComponent<SpriteRenderer>();
            if (!back || !back.sprite || !back.gameObject.activeInHierarchy) return false;
            rect = back.bounds;
            return rect.size.x is > .35f and < 3f && rect.size.y is > .10f and < .75f;
        }

        private Sprite Stamp(int row, bool hover) => Piece(hover ? 600 : 0,1600+row*132,600,132);

        private void Dress(PassiveButton key, int index, Bounds rect)
        {
            void Replace(GameObject face, bool hover)
            {
                var old = face.GetComponent<SpriteRenderer>();
                if (!old || !old.sprite || !old.enabled) return;
                var t = old.transform;
                var s = t.lossyScale;
                if (s.x <= .001f || s.y <= .001f) return;
                var middle = t.InverseTransformPoint(rect.center);
                var paint = Image(t,Stamp(index,hover),middle.x,middle.y,
                    rect.size.x*1.023f/s.x,rect.size.y*1.055f/s.y,0,Color.white);
                paint.sortingLayerID = old.sortingLayerID;
                paint.sortingOrder = old.sortingOrder;
                paint.maskInteraction = old.maskInteraction;
                skins.Add((old,paint));
                old.enabled = false;
            }
            Replace(key.inactiveSprites,false);
            Replace(key.activeSprites,true);
        }

        private void TicketLight()
        {
            if (stubInk) stubInk.sprite = pointed || waiting || travel.Opening ? lit : rest;
        }

        private void AddRail()
        {
            var play = title.playButton;
            var inventory = title.inventoryButton;
            if (!Measure(play,out var first)) throw new InvalidOperationException("Play button size");
            var buttons = new[] {play,inventory,title.shopButton,title.newsButton,title.myAccountButton,
                title.settingsButton,title.creditsButton,title.quitButton};
            var boxes = new Bounds[buttons.Length];
            bool regular = true;
            for (int i=0; i<buttons.Length; i++)
            {
                if (!Measure(buttons[i],out boxes[i])) regular = false;
                else if (i > 0 && i < 7 && boxes[i-1].center.y <= boxes[i].center.y) regular = false;
            }

            float gap = first.center.y-boxes[1].center.y;
            // Retain a margin above EHR's three bottom links. Borrow up to
            // one menu step and center our smaller stub in the space freed.
            float down = Math.Min(gap,Math.Min(boxes[6].min.y,boxes[7].min.y)+2.525f);
            float slack = gap+down-(first.size.y+boxes[1].size.y)*.5f;
            bool insert = regular && gap is > .32f and < .6f &&
                Math.Abs(first.center.x-boxes[1].center.x) < .11f &&
                down > .32f && slack > .32f;
            // Reserve the row just below Play. Move each whole button once,
            // including colliders. Never move EHR's links or any account UI.
            float row = insert ? (first.min.y+boxes[1].max.y-down)*.5f : -2.35f;
            float w = first.size.x;
            float h = Math.Min(first.size.y, insert ? slack-.018f : .355f);
            stub = Part(play.transform.parent,"AIticket",0,0,0);
            var anchor = stub.transform;
            stub.layer = play.gameObject.layer;
            var scale = anchor.parent.lossyScale;
            anchor.localScale = new(1/scale.x,1/scale.y,1/scale.z);
            anchor.position = new(first.center.x,row,play.transform.position.z);
            rest = Stamp(1,false);
            lit = Stamp(1,true);
            stubInk = Image(anchor,rest,0,0,w*1.023f,h*1.055f,.015f,Color.white);
            float icon = Math.Min(h*1.05f,w*.239f);
            AddOrbital(anchor,-w*.347f,h*.025f,icon);
            var caption = Print(anchor,play.buttonText,"EHR AI",w*.092f,h*.023f,w*.342f,3.6f,h*.82f);
            caption.color = marker;
            caption.alignment = TextAlignmentOptions.MidlineRight;
            caption.enableAutoSizing = true;
            caption.fontSizeMin = 1.8f;
            caption.fontSizeMax = 3.55f;
            ClickArea(stub,w/Unit,h/Unit,TogglePaper,
                () => { pointed=true; TicketLight(); },
                () => { pointed=false; TicketLight(); },true);

            dismiss = (Action)StowPaper;
            int[] rows = {0,2,3,4,4,4,5,6};
            for (int i=0; i<buttons.Length; i++)
            {
                var key=buttons[i];
                if (!key) continue;
                if (boxes[i].size.x > .35f) Dress(key,rows[i],boxes[i]);
                if (i > 0 && insert)
                {
                    var button = key.transform;
                    // Credits and Quit have their own screen-edge anchors.
                    // An active anchor resets the new y after the layout pass.
                    // Suspend only that positioning component while this layout
                    // owns the button and return it with the original row.
                    var edge = key.GetComponent<AspectPosition>();
                    if (edge && edge.enabled) { anchors.Add(edge); edge.enabled=false; }
                    var pos = button.localPosition;
                    float shift = down/button.parent.lossyScale.y;
                    offsets.Add((button,pos.y,shift));
                    button.localPosition = new(pos.x,pos.y-shift,pos.z);
                }
                if (key.OnClick != null)
                {
                    nativeKeys.Add(key);
                    key.OnClick.AddListener(dismiss);
                }
            }
            events?.LogInfo($"Title tickets faces={skins.Count} anchors={anchors.Count} insert={insert} play={first.center} size={first.size} gap={gap:F3} shift={down:F3} end={boxes[7].min.y:F2}");
        }

        private void RestoreRows()
        {
            foreach (var (button,y,shift) in offsets)
            {
                if (!button) continue;
                var pos=button.localPosition;
                if (Math.Abs(pos.y - (y-shift)) < .005f) button.localPosition=new(pos.x,y,pos.z);
            }
            offsets.Clear();
            foreach (var edge in anchors) if (edge) edge.enabled=true;
            anchors.Clear();
        }

        private void CheckRail()
        {
            // Another mod or a changed screen layout can reclaim a row.
            // In that case give *all* rows back and use the free bottom slot.
            // Never write a transform every frame to fight another layout.
            if (offsets.Count == 0 || !stub || !stub.activeInHierarchy || title.animating) return;
            bool changed=false;
            foreach (var (button,y,shift) in offsets)
                if (!button || Math.Abs(button.localPosition.y-(y-shift)) >= .005f)
                { changed=true; break; }
            if (!changed) return;
            RestoreRows();
            var p=stub.transform.position;
            stub.transform.position=new(p.x,-2.35f,p.z);
            FitPoster();
            events?.LogInfo("Title native row restored, guide on bottom ticket");
        }

        private void ClearRail()
        {
            foreach (var key in nativeKeys)
                if (key && key.OnClick != null && dismiss != null) key.OnClick.RemoveListener(dismiss);
            nativeKeys.Clear();
            dismiss = null;
            RestoreRows();
            foreach (var (stock,skin) in skins)
            {
                if (skin) Object.Destroy(skin.gameObject);
                if (stock) stock.enabled=true;
            }
            skins.Clear();
            if (stub) { stub.SetActive(false); Object.Destroy(stub); }
            paperKeys.Clear();
            travel = default;
            pointed = waiting = guideOpen = false;
            duckStart = 0;
        }

        private void PaperInput(bool on)
        {
            foreach (var key in paperKeys)
            {
                if (!key) continue;
                key.enabled=on;
                var area = key.GetComponent<BoxCollider2D>();
                if (area) area.enabled=on;
            }
        }

        private void TogglePaper()
        {
            if (travel.Opening || waiting) { StowPaper(); return; }
            if (!window || !RailReady()) return;
            if (PanelInWay())
            {
                // Same operation as the original panel's handle. EHR owns the
                // animation, panel location, artwork and any account state.
                global::EHR.MainMenuManagerPatch.HideRightPanel();
                waiting = true;
                waitUntil = Environment.TickCount64 + 1850;
                TicketLight();
                return;
            }
            OpenPaper();
        }

        private void OpenPaper()
        {
            if (travel.Position <= 0)
            {
                guideOpen = false;
                ShowSide();
                FitPoster();
            }
            waiting=false;
            started=Environment.TickCount64;
            frames=0;
            travel.Opening=true;
            window.SetActive(true);
            TicketLight();
        }

        private void StowPaper()
        {
            if (!travel.Opening && !waiting) return;
            waiting=false;
            travel.Opening=false;
            PaperInput(false);
            started=Environment.TickCount64;
            frames=0;
            if (travel.AtRest && window) window.SetActive(false);
            TicketLight();
        }

        private void PosePaper()
        {
            float u=travel.Ease;
            float arch=u*(1f-u)*4f;
            float s=noticeScale*(.012f+.988f*u);
            var t=window.transform;
            var p=t.parent.lossyScale;
            t.localScale=new(s/p.x,s/p.y,1/p.z);
            t.position=Vector3.Lerp(pocket,noticeHome,u)+new Vector3(0,.18f*arch,0);
            t.localRotation=Quaternion.Euler(0,0,-9f*(1-u)+2f*arch);
        }

        // Called by the existing Unity Update, independently of the 75 ms
        // room/menu polling interval. No game lookup or file IO at rest.
        private void AnimatePaper(long tick)
        {
            if (titleFailed || (!waiting && !travel.Opening && travel.AtRest)) return;
            try
            {
                if (!window || !title) { waiting=false; travel=default; return; }
                if (waiting)
                {
                    if (tick > waitUntil || !RailReady()) { StowPaper(); return; }
                    if (PanelInWay()) return;
                    OpenPaper();
                }
                if (!travel.AtRest)
                {
                    travel.Advance(Time.unscaledDeltaTime);
                    frames++;
                    PosePaper();
                    if (travel.AtRest)
                    {
                        if (!travel.Opening) window.SetActive(false);
                        else PaperInput(true);
                        events?.LogInfo($"Title paper {(travel.Opening ? "open" : "closed")} in {frames} frames, {tick-started}ms");
                    }
                }
                if (travel.CanRead && !guideOpen) Peek(tick);
            }
            catch (Exception error) { DisableTitle(error); }
        }
    }
}
