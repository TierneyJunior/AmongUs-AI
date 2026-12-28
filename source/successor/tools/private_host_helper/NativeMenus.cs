using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;
using E = global::EHR;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class ControlDesk
    {
        // No canvas or persistent player HUD. All our objects live under
        // the game's existing editors and are retired with their parents.
        private GameSettingMenu editor;
        private PassiveButton editorTab;
        private OptionsMenuBehaviour menu;
        private SpriteRenderer options;
        private PassiveButton menuEntry;
        private Transform ehrEntry;
        private Vector3 ehrHome;
        private bool movedEntry;
        private readonly List<GameObject> hiddenOptions = new();
        private long refreshAt, attemptAfter;
        private RoomPhase phase;

        private static readonly Color32 Accent = new(0, 165, 255, 255);
        private static readonly Color32 On = new(14, 153, 95, 255);
        private static readonly Color32 Off = new(77, 77, 77, 255);
        private static readonly Color32 Danger = new(182, 48, 54, 255);
        private static readonly Color32 Hover = new(22, 207, 255, 255);

        private static bool HudCovered()
        {
            var hud = HudManager.Instance;
            return hud && (hud.Chat && hud.Chat.IsOpenOrOpening ||
                           hud.Dialogue && hud.Dialogue.isActiveAndEnabled);
        }

        public void UpdateMenus(Room room, long tick)
        {
            now = tick;
#if EHR_DROPIN
            AnimatePaper(tick);
#endif
            if (tick < refreshAt || tick < attemptAfter) return;
            refreshAt = tick + 75;
#if EHR_DROPIN
            UpdateTitle(room, tick);
#endif
            if (room.Version == 0 || room.Pid != Environment.ProcessId || !room.Valid(now, room.Pid) ||
                room.Phase is not (RoomPhase.Lobby or RoomPhase.Playing))
            {
                if (showing != Surface.None) CloseSheet();
                if (editorTab && editorTab.gameObject.activeSelf) editorTab.gameObject.SetActive(false);
                PositionEntries(false);
                return;
            }
            Read(room);
            phase = room.Phase;
            // An EHR prompt can open behind Edit after it has already hidden
            // its native tab. Keep the sheet alive until Edit itself closes
            // or its selected tab changes. RefreshSheet blocks the controls.
            var edit = phase == RoomPhase.Lobby ? GameSettingMenu.Instance : null;
            bool inEditor = edit && edit.isActiveAndEnabled;
            var bg = E.ClientOptionItem.CustomBackground;
            // Pending EHR messages sit behind General just as they do behind
            // Edit. Keep the Local lobby entry visible and explain on the sheet.
            bool inSettings = (phase == RoomPhase.Lobby || !HudCovered()) && bg &&
                bg.transform.parent && bg.transform.parent.gameObject.activeInHierarchy;
            bool inOptions = inSettings && bg.gameObject.activeInHierarchy;
            if (showing == Surface.Editor && (!inEditor || editor != edit || AnotherTab()) ||
                showing == Surface.Settings && (!inOptions || options != bg)) CloseSheet();
            if (inEditor)
            {
                if (editor != edit || !editorTab)
                {
                    attemptAfter = now + 2000;
                    AttachEditor(edit);
                    attemptAfter = now;
                }
                if (editorTab && !editorTab.gameObject.activeSelf) editorTab.gameObject.SetActive(true);
            }
            if (inSettings)
            {
                if (options != bg || !menuEntry)
                {
                    attemptAfter = now + 2000;
                    AttachOptions(bg);
                    attemptAfter = now;
                }
                PositionEntries(true);
            }
            if (showing != Surface.None) RefreshSheet();
        }

        private void AttachEditor(GameSettingMenu settings)
        {
            var source = settings.GameSettingsButton;
            if (!source || !settings.GameSettingsTab || settings.ControllerSelectable == null) return;
            if (editorTab) Object.Destroy(editorTab.gameObject);
            editor = settings;
            // EHR 8.1.2 leaves a space to the right of the Game Settings heading.
            var tab = Object.Instantiate(source, source.transform.parent);
            tab.name = "EHRAI_LobbyTab";
            tab.OnClick = new();
            tab.OnClick.AddListener((Action)OpenEditor);
            tab.transform.localPosition = new Vector3(-2.07f, 1.54f, -2.1f);
            var scale = source.transform.localScale;
            tab.transform.localScale = new(scale.x * .22f, scale.y, scale.z);
            foreach (var original in tab.GetComponentsInChildren<TextMeshPro>(true))
                original.gameObject.SetActive(false);
            events?.LogInfo("Local game version " + global::Constants.GetBroadcastVersion());
            tab.inactiveTextColor = tab.activeTextColor = tab.selectedTextColor = Color.white;
            tab.inactiveSprites.GetComponent<SpriteRenderer>().color = Accent;
            tab.activeSprites.GetComponent<SpriteRenderer>().color = Hover;
            tab.selectedSprites.GetComponent<SpriteRenderer>().color = On;
            tab.SelectButton(false);
            tab.gameObject.SetActive(true);
            // The stock button has an off-center face. Its own origin and
            // the heading's text anchor are both wrong for an icon.
            var face = tab.inactiveSprites.GetComponent<SpriteRenderer>();
            if (!face.gameObject.activeInHierarchy) face = tab.activeSprites.GetComponent<SpriteRenderer>();
            var pivot = tab.transform.InverseTransformPoint(face.bounds.center);
            if (face.bounds.size.x <= 0f || Math.Abs(pivot.x) > 1.5f || Math.Abs(pivot.y) > .5f)
                pivot = new(-.44f, -.065f, 0f);
            var ratio = tab.transform.lossyScale.x / tab.transform.lossyScale.y;
            // Account for the lower shadow included in the sprite's bounds.
            AddOrbital(tab.transform, pivot.x, pivot.y + .033f, .54f, ratio, order: 5);
            events?.LogInfo($"Helmet centered on tab at {pivot.x:F3}, {pivot.y:F3}");
            editorTab = tab;
            settings.ControllerSelectable.Add(tab);
            events?.LogInfo("EHR-AI tab attached to Edit. Local tab " + source.transform.localPosition +
                ", content " + settings.GameSettingsTab.transform.localPosition + ", scale " + source.transform.localScale);
        }

        private void AttachOptions(SpriteRenderer bg)
        {
            PositionEntries(false);
            if (menuEntry) Object.Destroy(menuEntry.gameObject);
            menu = bg.transform.parent.GetComponent<OptionsMenuBehaviour>();
            movedEntry = false;
            if (!menu || !menu.DisableMouseMovement) return;
            var general = menu.DisableMouseMovement.transform.parent.parent.parent;
            ehrEntry = general.Find("EHROptions");
            if (!ehrEntry) return;
            var original = ehrEntry.GetComponent<ToggleButtonBehaviour>();
            if (!original) return;
            ehrHome = ehrEntry.localPosition;
            var entry = Object.Instantiate(original, general);
            entry.name = "EHRAI_Options";
            entry.transform.localPosition = new(1.35f, ehrHome.y, ehrHome.z);
            entry.Text.text = "EHR-AI";
            AddOrbital(entry.transform, -.86f, 0f, .34f);
            entry.Background.color = Accent;
            entry.Rollover?.ChangeOutColor(Accent);
            menuEntry = entry.GetComponent<PassiveButton>();
            menuEntry.OnClick = new();
            menuEntry.OnClick.AddListener((Action)OpenSettings);
            options = bg;
            if (menu.ControllerSelectable != null) menu.ControllerSelectable.Add(menuEntry);
            events?.LogInfo("EHR-AI attached beside EHR Options in General");
        }

        private void PositionEntries(bool visible)
        {
            if (menuEntry && menuEntry.gameObject.activeSelf != visible) menuEntry.gameObject.SetActive(visible);
            if (!ehrEntry || movedEntry == visible || visible && !menuEntry) return;
            ehrEntry.localPosition = visible ? new(-1.35f, ehrHome.y, ehrHome.z) : ehrHome;
            movedEntry = visible;
        }

        private bool AnotherTab()
        {
            if (!editor || editor.GameSettingsTab.gameObject.activeSelf || editor.RoleSettingsTab.gameObject.activeSelf ||
                editor.PresetsTab.gameObject.activeSelf) return true;
            foreach (var tab in editor.GameSettingsTab.transform.parent.GetComponentsInChildren<GameOptionsMenu>(false))
                if (tab && tab.gameObject.activeInHierarchy) return true;
            return false;
        }

        private bool Current()
        {
            now = Environment.TickCount64;
            var room = lastLocal;
            if (!room.Valid(now, Environment.ProcessId) ||
                room.Phase is not (RoomPhase.Lobby or RoomPhase.Playing)) return false;
            Read(room);
            phase = room.Phase;
            return true;
        }

        private void OpenEditor()
        {
            if (!editor || !editor.isActiveAndEnabled || !Current() || phase != RoomPhase.Lobby) return;
            try
            {
                CloseSheet();
                editor.ChangeTab(1, false);
                editor.GameSettingsTab.gameObject.SetActive(false);
                editor.GameSettingsButton.SelectButton(false);
                editor.ToggleLeftSideDarkener(false);
                editor.ToggleRightSideDarkener(false);
                editorTab.SelectButton(true);
                OpenSheet(Surface.Editor, editor.GameSettingsButton.transform.parent, new(1.58f, -.14f, -7f));
            }
            catch (Exception ex)
            {
                events?.LogWarning("Could not open EHR-AI in Edit: " + ex);
                CloseSheet();
                if (editor) editor.ChangeTab(1, false);
            }
        }

        private void OpenSettings()
        {
            if (!menuEntry || !menuEntry.isActiveAndEnabled || !options || options.gameObject.activeSelf ||
                !options.transform.parent.gameObject.activeInHierarchy || !Current()) return;
            try
            {
                CloseSheet();
                showing = Surface.Settings;
                // Keep the original EHR Options background, including its
                // modal hit area. Only its own rows are temporarily hidden.
                var host = options.transform;
                options.gameObject.SetActive(true);
                for (int i = 0; i < host.childCount; ++i)
                {
                    var child = host.GetChild(i).gameObject;
                    if (!child.activeSelf || !child.GetComponent<PassiveButton>()) continue;
                    hiddenOptions.Add(child);
                    child.SetActive(false);
                }
                OpenSheet(Surface.Settings, host, new(0f, .02f, -7f));
            }
            catch (Exception ex)
            {
                events?.LogWarning("Could not open EHR-AI in Settings: " + ex);
                CloseSheet();
            }
        }

        private void CloseSheet()
        {
            messageUntil = 0;
            oldBatch = 0;
            if (showing == Surface.Editor && editorTab) editorTab.SelectButton(false);
            if (showing == Surface.Settings && options) options.gameObject.SetActive(false);
            foreach (var child in hiddenOptions)
                if (child) child.SetActive(true);
            hiddenOptions.Clear();
            if (sheet)
            {
                sheet.SetActive(false);
                Object.Destroy(sheet);
            }
            sheet = null;
            rows.Clear();
            labels.Clear();
            showing = Surface.None;
        }

        private void Back()
        {
            var from = showing;
            CloseSheet();
            if (from == Surface.Editor && editor && editor.isActiveAndEnabled) editor.ChangeTab(1, false);
        }

        private void ReleaseMenus()
        {
#if EHR_DROPIN
            ReleaseTitle();
            ReleaseArt();
#endif
            ReleaseOrbital();
            CloseSheet();
            PositionEntries(false);
            if (editorTab) Object.Destroy(editorTab.gameObject);
            if (menuEntry) Object.Destroy(menuEntry.gameObject);
        }
    }
}
