using System;
using System.Runtime.Versioning;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class ControlDesk
    {
        private const string ProjectUrl = "https://github.com/TierneyJunior/AmongUs-AI";
        private MainMenuManager title;
        private GameObject window, cover, instructions;
        private TextMeshPro topCredit, guideCaption, creditSample, adjoiningLabel;
        private bool smallCredit;
        private Transform badge;
        private GameObject question;
        private bool ventHover, atRest, lastHover;
        private long duckStart;
        private int viewWidth, viewHeight;
        private long titleCheck, linkAfter;
        private bool guideOpen, titleFailed, creditFailed;
        private long menuSeen;
        private string titleReport;
        private static readonly Color32 marker = new(27,21,34,255);

        // This screen never starts a crew or contacts a service. The only
        // external action is a host click on our own fixed project link.
        private void VisitProject()
        {
            if (now < linkAfter || !window || !window.activeInHierarchy || !TitleVisible()) return;
            linkAfter = now + 2000;
            events?.LogInfo("EHR AI project link clicked");
            global::Constants.OpenURL(ProjectUrl);
        }

        private bool RailReady()
        {
            if (!title || !title.isActiveAndEnabled || !title.playButton ||
                !title.playButton.isActiveAndEnabled || !title.mainMenuUI ||
                !title.mainMenuUI.activeInHierarchy || title.animating ||
                (title.announcementPopUp && title.announcementPopUp.isActiveAndEnabled) ||
                (title.creditsScreen && title.creditsScreen.activeInHierarchy)) return false;
            var manager = ControllerManager.Instance;
            if (manager && manager.CurrentUiState != null && !manager.CurrentUiState.IsScene) return false;
            return true;
        }

        private bool TitleVisible() => travel.CanRead && RailReady() && !PanelInWay();

        private void DisableTitle(Exception error)
        {
            titleFailed=true;
            if (window) window.SetActive(false);
            events?.LogWarning("Title artwork unavailable: " + error);
            ClearRail();
        }

        private void UpdateTitle(Room room, long tick)
        {
            // A local Leave can destroy the room without OnDisconnected.
            // A stale last sample must not suppress later title scenes.
            if (titleFailed || room.Valid(tick, Environment.ProcessId))
            {
                if (window && window.activeSelf) StowPaper();
                return;
            }
            try
            {
                if (tick >= titleCheck)
                {
                    titleCheck = tick + 600;
                    if (!creditFailed && (!topCredit || title))
                    {
                        try
                        {
                            if (!topCredit) Credit();
                            if (topCredit && creditSample) FitCredit();
                        }
                        catch (Exception error)
                        {
                            creditFailed = true;
                            events?.LogWarning("Title credit unavailable: " + error);
                        }
                    }
                    // A new MainUI owns a new manager, sprites and input list.
                    // Don't depend on the lifetime of EHR's cached quit button.
                    if (!title && GameObject.Find("MainUI"))
                    {
                        title = Object.FindObjectOfType<MainMenuManager>();
                        if (title)
                        {
                            menuSeen = tick;
                            ClearRail();
                            var panel = GameObject.Find("RightPanel");
                            movingPanel = panel ? panel.GetComponent<SpriteRenderer>() : null;
                            events?.LogInfo("Title scene ready");
                        }
                    }
                    if (title && title.mainMenuUI && title.mainMenuUI.activeInHierarchy && !window &&
                        title.playButton && title.playButton.buttonText && title.playButton.buttonText.font &&
                        (topCredit || tick-menuSeen >= 3500) && RailReady())
                        Poster();
                }
                if (!window || !title) return;
                CheckRail();
                if (viewWidth != Screen.width || viewHeight != Screen.height) FitPoster();
                if (travel.Opening && (!RailReady() || PanelInWay())) StowPaper();
            }
            catch (Exception error) { DisableTitle(error); }
        }

        private void Credit()
        {
            // Work in the existing version label's local units. Never replace
            // EHR's byline, copy the player's name or reuse a friend-code field.
            var rail = GameObject.Find("EHR Version Shower");
            if (!rail) return;
            var sample = rail.GetComponent<TextMeshPro>();
            if (!sample || !sample.isActiveAndEnabled || !sample.font) return;
            var rect = sample.textBounds;
            float w = rect.size.x;
            if (w < .01f || rect.size.y < .001f) return;
            var label = Print(rail.transform, sample,
                "<b><color=#84F9DB>AI</color> by <color=#84F9DB>TierneyJunior</color></b>",
                rect.min.x - w*.62f, rect.center.y - rect.size.y*.13f, w*.545f, sample.fontSize, rect.size.y*1.32f);
            label.alignment = TextAlignmentOptions.MidlineRight;
            label.enableAutoSizing = true;
            label.fontSizeMin = sample.fontSize*.52f;
            label.fontSizeMax = sample.fontSize;
            topCredit = label;
            smallCredit = false;
            creditSample = sample;
            var adjacent = rail.transform.parent.Find("FriendCode");
            adjoiningLabel = adjacent ? adjacent.GetComponent<TextMeshPro>() : null;
            events?.LogInfo($"Title credit attached {w:F2} x {rect.size.y:F2}");
        }

        // Only look at occupied geometry. In a populated account bar, move
        // our credit between the two blocks on EHR's version line. Never
        // read, change or log the contents of the adjoining account field.
        private void FitCredit()
        {
            var rect = creditSample.textBounds;
            float w=rect.size.x;
            if (w < .01f) return;
            bool tight=false;
            if (adjoiningLabel && adjoiningLabel.isActiveAndEnabled)
            {
                var ink = adjoiningLabel.textBounds;
                var edge = creditSample.transform.InverseTransformPoint(
                    adjoiningLabel.transform.TransformPoint(ink.max));
                tight = ink.size.x > .001f && edge.x > rect.min.x-w*.64f;
            }
            if (tight == smallCredit) return;
            smallCredit = tight;
            var t = topCredit.rectTransform;
            float width = w*(tight ? .249f : .545f);
            float x = rect.min.x + w*(tight ? .446f : -.62f);
            t.sizeDelta = new(width,rect.size.y*1.32f);
            t.localPosition = new(x+width*.5f,rect.center.y-rect.size.y*(tight ? .06f : .13f),-.14f);
            topCredit.alignment = tight ? TextAlignmentOptions.Midline : TextAlignmentOptions.MidlineRight;
            topCredit.fontSizeMin = creditSample.fontSize*(tight ? .39f : .52f);
            topCredit.text = tight ? "<b><color=#84F9DB>AI  TierneyJunior</color></b>" :
                "<b><color=#84F9DB>AI</color> by <color=#84F9DB>TierneyJunior</color></b>";
        }

        private void FitPoster()
        {
            viewWidth = Screen.width;
            viewHeight = Screen.height;
            // The menu shows six world units vertically. Leave the native menu
            // column, account bar, version number and seasonal message clear.
            float edge = Mathf.Clamp(3f*viewWidth/Math.Max(viewHeight, 1), 3.35f, 5.33f);
            var pos = stub.transform.position;
            float left = Mathf.Max(-1.54f,pos.x+1.33f);
            float right = edge - .31f;
            noticeScale = Mathf.Clamp((right-left)/5.52f,.48f,1f);
            float z=title.playButton.transform.position.z+.32f;
            noticeHome = new((left+right)*.5f,.13f,z);
            pocket = new(pos.x+.8f,pos.y,z);
            PosePaper();
            var state = $"Title paper {viewWidth} x {viewHeight} at {noticeHome} scale={noticeScale:F2}";
            if (titleReport != state) events?.LogInfo(state);
            titleReport = state;
        }

        // One hand-inked notice, measured in a 1200 by 800 drawing.
        // The same conversion positions the pen strokes, type and hit boxes.
        private const float Unit = 5.52f/1200f;
        private static float Across(float x) => (x - 600f)*Unit;
        private static float Down(float y) => (400f - y)*Unit;

        private SpriteRenderer Sketch(Transform parent, Sprite sprite, float x, float y, float w, float h, float z)
            => Image(parent,sprite,Across(x),Down(y),w*Unit,h*Unit,z,Color.white);

        private TextMeshPro Note(Transform parent, string line, float x, float y, float w, float size,
                                 float h=72, bool large=false, bool center=false)
        {
            TMP_Text sample = !large && topCredit ? topCredit : title.playButton.buttonText;
            var text = Print(parent,sample,line,Across(x),Down(y),w*Unit,size,h*Unit);
            text.color = marker;
            text.enableAutoSizing = true;
            text.fontSizeMin = size*.58f;
            text.fontSizeMax = size;
            if (center) text.alignment = TextAlignmentOptions.Midline;
            return text;
        }

        private void ClickArea(GameObject key, float w, float h, Action click, Action over, Action away, bool rail=false)
        {
            key.AddComponent<BoxCollider2D>().size = new(w*Unit,h*Unit);
            var hit = key.AddComponent<PassiveButton>();
            hit.OnClick = new();
            hit.OnMouseOver = new();
            hit.OnMouseOut = new();
            hit.OnUp = true;
            hit.OnDown = false;
            hit.OnClick.AddListener((Action)(() =>
            {
                if (!key || !key.activeInHierarchy || !(rail ? RailReady() : TitleVisible())) return;
                away();
                click();
            }));
            hit.OnMouseOver.AddListener(over);
            hit.OnMouseOut.AddListener(away);
            if (!rail) paperKeys.Add(hit);
            if (title.ControllerSelectable != null) title.ControllerSelectable.Add(hit);
        }

        private TextMeshPro TearOff(Transform parent, string label, Sprite sprite, float x, float y,
                                     float width, float height, Action click, bool stub=false)
        {
            var key = Part(parent,"Ticket",Across(x),Down(y),-.27f);
            var ink = Part(key.transform,"TicketInk",0,0,0).transform;
            Image(ink,sprite,0,0,width*Unit,height*Unit,.04f,Color.white);
            float gutter = stub ? width*.165f : 0f;
            var text = Note(ink,label,600-width*.5f+gutter,stub ? 392 : 400,width-gutter-4,
                            stub ? 4.68f : 3.42f,height*.73f,true,true);
            // Lift the ink, not the hit area. A brush along an edge cannot
            // retrigger hover or make the button flicker.
            ClickArea(key,width*.94f,height*.87f,click,
                () => { ink.localPosition = new(0,.035f,0); ink.localScale = new(1.025f,1.025f,1); },
                () => { ink.localPosition = Vector3.zero; ink.localScale = Vector3.one; });
            return text;
        }

        private void ShowSide()
        {
            cover.SetActive(!guideOpen);
            instructions.SetActive(guideOpen);
            guideCaption.text = guideOpen ? "Back" : "How to play";
            ventHover = false;
            duckStart = 0;
            atRest = false;
        }

        // Tap the helmet and it ducks into the drawing. No timer, controller
        // request, saved preference or network action survives a page change.
        private void Peek(long tick)
        {
            if (atRest && lastHover == ventHover && duckStart == 0) return;
            lastHover = ventHover;
            float elapsed = duckStart == 0 ? 5f : (tick-duckStart)/1000f;
            atRest = elapsed >= 1.73f;
            if (atRest) duckStart = 0;
            float amount = elapsed < .20f ? elapsed/.20f :
                           elapsed < 1.18f ? 1f : 1f-Mathf.Clamp01((elapsed-1.18f)/.24f);
            float hop = elapsed is >= 1.42f and < 1.73f
                ? 17f*(float)Math.Sin((elapsed-1.42f)*10.13f) : 0f;
            float rise = ventHover ? 10f : 0f;
            float size = Math.Max(.008f,1f-amount*amount);
            float top = 293f + 175f*amount - (hop + rise)*size;
            badge.localPosition = new(Across(870),Down(top),-.03f);
            badge.localScale = new(size,size,1);
            badge.localRotation = Quaternion.Euler(0,0,amount*17f + (ventHover ? -5f : 0f));
            bool puzzled = amount > .86f;
            if (question.activeSelf != puzzled) question.SetActive(puzzled);
            if (puzzled) question.transform.localRotation = Quaternion.Euler(0,0,6f*(float)Math.Sin(elapsed*13f));
        }

        private void Poster()
        {
            LoadArt();
            window = Part(title.mainMenuUI.transform,"CrewNotice",0,0,0);
            window.layer = title.playButton.gameObject.layer;
            // TMP needs an awake renderer before set_font on IL2CPP.
            var t = window.transform;
            Sketch(t,Piece(0,0,1200,800),600,400,1200,800,.15f);

            cover = Part(t,"Ink",0,0,0);
            var front = cover.transform;
            Sketch(front,Piece(0,800,700,400),406,306,665,380,.06f);
            Note(front,"EHR AI",522,177,133,4.65f,68,true,true)
                .transform.localRotation = Quaternion.Euler(0,0,8f);
            Note(front,"<b>Up to 14 AI guests</b>",151,468,558,3.04f);
            Note(front,"Play > Local > Classic on The Skeld",151,529,561,2.03f);
            Sketch(front,Piece(700,800,500,400),900,346,453,362,.03f);
            badge = Part(front,"Helmet",Across(870),Down(293),-.03f).transform;
            AddOrbital(badge,0,0,1.47f);
            Sketch(front,Piece(0,1510,400,90),870,469,340,76,-.24f);
            question = Sketch(front,Piece(1120,1200,80,150),872,303,99,184,-.13f).gameObject;
            question.SetActive(false);
            var vent = Part(front,"Rattle",Across(897),Down(333),-.26f);
            ClickArea(vent,382,343,() =>
            {
                if (duckStart != 0 && now-duckStart < 1750) return;
                duckStart = now;
                events?.LogInfo("Crew notice vent tapped");
            }, () => ventHover = true, () => ventHover = false);

            instructions = Part(t,"FirstGame",0,0,0);
            var pass = instructions.transform;
            Note(pass,"Your first crew",151,177,568,5.85f,100,true);
            Sketch(pass,Piece(800,1510,224,90),321,232,354,44,-.02f);
            Note(pass,"EHR AI   /   1.0",685,180,309,2.12f,68,false,true);
            void Step(int n, string line)
            {
                float y = 278+83*(n-1);
                Note(pass,"<b><color=#A12623>" + n + ".</color></b>",145,y,64,3.14f);
                Note(pass,line,210,y,869,2.65f);
            }
            Step(1, "Play > Local > Classic on The Skeld");
            Step(2, "Edit > red helmet > Start built-in AI");
            Step(3, "Pick 3, then Add & run. Wait for guests.");
            Note(pass,"<color=#933226><b>Tell everyone before adding AI players.</b></color>",
                 149,524,914,2.35f);

            guideCaption = TearOff(t,"How to play",Piece(0,1200,500,150),343,655,464,139,
                                   () => { guideOpen = !guideOpen; ShowSide(); },true);
            TearOff(t,"GitHub",Piece(500,1200,500,150),819,650,454,136,VisitProject,true);
            TearOff(t,"",Piece(1000,1200,120,120),1072,146,95,95,StowPaper);
            AddRail();
            FitPoster();
            ShowSide();
            PaperInput(false);
            window.SetActive(false);
            events?.LogInfo("Crew Wanted ready on left ticket, paper closed");
        }

        private void ReleaseTitle()
        {
            ClearRail();
            if (topCredit) Object.Destroy(topCredit.gameObject);
            if (window) Object.Destroy(window);
        }
    }
}
