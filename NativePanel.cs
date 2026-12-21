using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using MelonLoader;
using Il2CppInterop.Runtime;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace FriendRooms
{
    /// <summary>
    /// Native uGUI FriendRooms UI (replaces the old IMGUI panel):
    ///  - HUD entry button in the top-left room HUD, right of the statistics/chart button (cloned native button + native multi-user icon)
    ///  - "好友房间" window built from native UI parts (ShapeEditorBG panel, T_Button_Primary/Secondary pills, native TMP labels)
    /// </summary>
    internal static class NativePanel
    {
        private const string EntryName = "FR_EntryButton";
        private const string PanelName = "FR_FriendRoomsPanel";
        private const string TplName = "FR_LabelTpl";
        private const float PanelW = 1160f, PanelH = 880f;   // same big two-column window size as the native MultiRoomInfoWindow
        private const int FriendsPerPage = 10;
        private const int IncomingMax = 2, OutgoingMax = 2, BlockedMax = 2, EventsMax = 3;

        private static GameObject _entry;
        private static GameObject _panel;
        private static RectTransform _entryRt;   // HUD entry button rect (its clicks toggle the panel; don't treat as outside-close)
        private static RectTransform _panelRt, _content;
        private static CanvasGroup _hudCg, _panelCg;
        private static Transform _entryStats;
        private static double _entryFixUntil;
        private static double _entryFollowAt;
        private static float _entrySize = 64f;
        private static bool _entryDiagFinal;
        private static int _hudVisLogged = -1;

        private static string TrySceneName(Transform t)
        {
            try { return t != null ? (t.gameObject.scene.name ?? "") : ""; } catch { return ""; }
        }

        /// <summary>d0.7.10: place the entry button right of the stats button by WORLD corners converted to the parent's
        /// local rect (game update changed the top-left HUD layout so stats.anchoredPosition no longer matches the screen
        /// position; old cloned-anchoredPosition math put us ~35px too high and the clone's first Image was the 24px icon
        /// instead of a 64px disc, so the dark background vanished).</summary>
        /// <summary>0.8.3: RectTransform.GetWorldCorners takes Il2CppStructArray&lt;Vector3&gt;; passing a managed
        /// Vector3[] only fills a temporary copy (always read back as 0,0). Use TransformPoint on the rect's local
        /// corners instead (single-point TransformPoint works fine via interop).</summary>
        private static void RectWorldCorners4(RectTransform rt, out Vector3 bl, out Vector3 br, out Vector3 tr, out Vector3 tl)
        {
            Rect r = rt.rect;
            bl = rt.TransformPoint(new Vector3(r.xMin, r.yMin, 0f));
            br = rt.TransformPoint(new Vector3(r.xMax, r.yMin, 0f));
            tr = rt.TransformPoint(new Vector3(r.xMax, r.yMax, 0f));
            tl = rt.TransformPoint(new Vector3(r.xMin, r.yMax, 0f));
        }

        private static void PlaceEntryBeside()
        {
            try
            {
                if (_entry == null || _entryStats == null) return;
                RectTransform srt = _entryStats.GetComponent<RectTransform>();
                RectTransform ert = _entry.GetComponent<RectTransform>();
                if (srt == null || ert == null) return;
                float ew = 64f;
                try { float sw = srt.rect.width; if (sw > 24f && sw < 120f) ew = sw; } catch { }
                _entrySize = ew;
                ert.anchorMin = new Vector2(0.5f, 0.5f);
                ert.anchorMax = new Vector2(0.5f, 0.5f);
                ert.pivot = new Vector2(0.5f, 0.5f);
                ert.sizeDelta = new Vector2(ew, ew);
                bool placed = false;
                try
                {
                    Transform p = _entry.transform.parent;
                    RectTransform prt = p != null ? p.GetComponent<RectTransform>() : null;
                    if (prt != null)
                    {
                        RectWorldCorners4(srt, out Vector3 sbl, out Vector3 sbr, out Vector3 str2, out Vector3 stl);
                        Vector3 wr = (str2 + sbr) * 0.5f;   // stats right edge middle (world)
                        Vector3 wl = (sbl + stl) * 0.5f;
                        Vector3 wt = (stl + str2) * 0.5f;
                        Vector3 wb = (sbl + sbr) * 0.5f;
                        Vector3 wc = (wl + wr) * 0.5f;
                        float ww = (wr - wl).magnitude, wh = (wt - wb).magnitude;
                        if (ww > 4f && wh > 4f)
                        {
                            Vector3 lr = prt.InverseTransformPoint(wr);
                            Vector3 lc = prt.InverseTransformPoint(wc);
                            Vector2 rc = prt.rect.center;
                            Vector2 ap = new Vector2(lr.x + 10f + ew * 0.5f - rc.x, lc.y - rc.y);
                            ert.anchoredPosition = ap;
                            placed = true;
                        }
                    }
                }
                catch { }
                if (!placed)
                {
                    // 0.8.2: in the new multi-room HUD (S_FriendPassMultiRoomScene / S_RoomMultiScene) the old stats
                    // button slot is hidden (inactive, 0x64, anchored at the parent's bottom-left), so the old slot
                    // fallback put the entry next to the left-side To-Do shortcut. Anchor to the room-info plate
                    // (P_MultiRoomFocusPartyInfoUI, fallback MultiRoomInfoUI) -> top bar, right after the room plate.
                    try
                    {
                        Transform par = _entry.transform.parent;
                        RectTransform prt = par != null ? par.GetComponent<RectTransform>() : null;
                        if (prt != null)
                        {
                            Transform plate = FindDeep(par, "P_MultiRoomFocusPartyInfoUI");
                            if (plate == null) plate = FindDeep(par, "MultiRoomInfoUI");
                            RectTransform art = plate != null ? plate.GetComponent<RectTransform>() : null;
                            if (art != null && art.gameObject.activeInHierarchy)
                            {
                                RectWorldCorners4(art, out Vector3 abl, out Vector3 abr, out Vector3 atr, out Vector3 atl);
                                Vector3 al = (abl + atl) * 0.5f;
                                Vector3 ar = (atr + abr) * 0.5f;
                                Vector3 at2 = (atl + atr) * 0.5f;
                                Vector3 ab2 = (abl + abr) * 0.5f;
                                float aw = (ar - al).magnitude, ah = (at2 - ab2).magnitude;
                                if (aw > 20f && ah > 8f)
                                {
                                    Vector3 across = (al + ar + at2 + ab2) * 0.25f;
                                    Vector3 lr = prt.InverseTransformPoint(ar);
                                    Vector3 lc = prt.InverseTransformPoint(across);
                                    Vector2 rc = prt.rect.center;
                                    ert.anchorMin = new Vector2(0.5f, 0.5f);
                                    ert.anchorMax = new Vector2(0.5f, 0.5f);
                                    ert.pivot = new Vector2(0.5f, 0.5f);
                                    ert.sizeDelta = new Vector2(ew, ew);
                                    ert.anchoredPosition = new Vector2(lr.x + 10f + ew * 0.5f - rc.x, lc.y - rc.y);
                                    placed = true;
                                }
                            }
                        }
                    }
                    catch { }
                }
                if (!placed)
                {
                    // d0.7.11: the updated game's P_SwitchStatisticsUIShownButtonObject is 64x0 (sizeDelta/rect height 0,
                    // world corners all zero - the native stats button is collapsed in the new top-left HUD).
                    // Inheriting stats.sizeDelta gave FR_EntryButton a 64x0 rect -> dark disc invisible, 32x32 icon drawn
                    // on the 0-height centre line above the red box. Always keep our own square size (ew x ew).
                    Vector2 ap = srt.anchoredPosition;
                    float sw = srt.sizeDelta.x;
                    ert.anchorMin = srt.anchorMin;
                    ert.anchorMax = srt.anchorMax;
                    ert.pivot = srt.pivot;
                    ert.sizeDelta = new Vector2(ew, ew);
                    ert.anchoredPosition = new Vector2(ap.x + (sw > 24f && sw < 120f ? sw : ew) + 10f, ap.y);
                }
            }
            catch { }
        }

        private static void DiagnoseEntry(FriendRoomsMod m, string phase)
        {
            try
            {
                string scn = "";
                string sp = "-", ep = "-";
                try { if (_entryStats != null) sp = PathOf(_entryStats, out scn); } catch { }
                try { if (_entry != null) ep = PathOf(_entry.transform, out scn); } catch { }
                string ss = "-", es = "-", ps = "-";
                string an = "-";
                try
                {
                    if (_entry != null)
                    {
                        Transform par2 = _entry.transform.parent;
                        Transform plate = FindDeep(par2, "P_MultiRoomFocusPartyInfoUI");
                        if (plate == null) plate = FindDeep(par2, "MultiRoomInfoUI");
                        if (plate != null)
                        {
                            RectTransform art2 = plate.GetComponent<RectTransform>();
                            RectWorldCorners4(art2, out Vector3 qbl, out Vector3 qbr, out Vector3 qtr, out Vector3 qtl);
                            an = plate.name + " rect=" + (art2 != null ? art2.rect.width.ToString("0") + "x" + art2.rect.height.ToString("0.0") : "?") +
                                 " act=" + (plate.gameObject.activeInHierarchy ? 1 : 0) +
                                 " w=" + ((qtr - qtl).magnitude).ToString("0") + " h=" + ((qtl - qbl).magnitude).ToString("0") +
                                 " wBL=" + qbl.x.ToString("0") + "," + qbl.y.ToString("0") + " wTR=" + qtr.x.ToString("0") + "," + qtr.y.ToString("0");
                        }
                    }
                }
                catch { }
                try
                {
                    if (_entryStats != null)
                    {
                        RectTransform srt = _entryStats.GetComponent<RectTransform>();
                        RectWorldCorners4(srt, out Vector3 sbl, out Vector3 sbr, out Vector3 str2, out Vector3 stl);
                        ss = "ap=" + srt.anchoredPosition.x.ToString("0.0", CultureInfo.InvariantCulture) + "," + srt.anchoredPosition.y.ToString("0.0", CultureInfo.InvariantCulture) +
                            " sd=" + srt.sizeDelta.x.ToString("0.0", CultureInfo.InvariantCulture) + "x" + srt.sizeDelta.y.ToString("0.0", CultureInfo.InvariantCulture) +
                            " rect=" + srt.rect.width.ToString("0.0", CultureInfo.InvariantCulture) + "x" + srt.rect.height.ToString("0.0", CultureInfo.InvariantCulture) +
                            " amin=" + srt.anchorMin.x.ToString("0.0", CultureInfo.InvariantCulture) + "," + srt.anchorMin.y.ToString("0.0", CultureInfo.InvariantCulture) +
                            " amax=" + srt.anchorMax.x.ToString("0.0", CultureInfo.InvariantCulture) + "," + srt.anchorMax.y.ToString("0.0", CultureInfo.InvariantCulture) +
                            " piv=" + srt.pivot.x.ToString("0.0", CultureInfo.InvariantCulture) + "," + srt.pivot.y.ToString("0.0", CultureInfo.InvariantCulture) +
                            " wBL=" + sbl.x.ToString("0") + "," + sbl.y.ToString("0") + " wTR=" + str2.x.ToString("0") + "," + str2.y.ToString("0");
                        Transform pp = _entryStats.parent;
                        if (pp != null)
                        {
                            RectTransform prt = pp.GetComponent<RectTransform>();
                            ps = "parent=" + pp.name + " prt=" + (prt != null ? prt.rect.width.ToString("0") + "x" + prt.rect.height.ToString("0") + " piv=" + prt.pivot.x.ToString("0.0") + "," + prt.pivot.y.ToString("0.0") : "-") +
                                 " hlg=" + (pp.GetComponent<HorizontalLayoutGroup>() != null ? 1 : 0) + " vlg=" + (pp.GetComponent<VerticalLayoutGroup>() != null ? 1 : 0);
                        }
                    }
                    if (_entry != null)
                    {
                        RectTransform ert = _entry.GetComponent<RectTransform>();
                        RectWorldCorners4(ert, out Vector3 ebl, out Vector3 ebr, out Vector3 etr, out Vector3 etl);
                        es = "ap=" + ert.anchoredPosition.x.ToString("0.0", CultureInfo.InvariantCulture) + "," + ert.anchoredPosition.y.ToString("0.0", CultureInfo.InvariantCulture) +
                            " sd=" + ert.sizeDelta.x.ToString("0.0", CultureInfo.InvariantCulture) + "x" + ert.sizeDelta.y.ToString("0.0", CultureInfo.InvariantCulture) +
                            " wBL=" + ebl.x.ToString("0") + "," + ebl.y.ToString("0") + " wTR=" + etr.x.ToString("0") + "," + etr.y.ToString("0") +
                            " act=" + (_entry.activeInHierarchy ? 1 : 0) + " parent=" + (_entry.transform.parent != null ? _entry.transform.parent.name : "-");
                    }
                }
                catch { }
                string spr = "circle=" + (UiKit.SpCircle != null ? 1 : 0) + (UiKit.SpCircle != null ? ":" + UiKit.SpCircle.name : "") +
                             " users=" + (UiKit.SpUsers != null ? 1 : 0) + (UiKit.SpUsers != null ? ":" + UiKit.SpUsers.name : "");
                string ic = "";
                try
                {
                    if (_entry != null)
                    {
                        var imgs = _entry.GetComponentsInChildren<Image>(true);
                        for (int i = 0; imgs != null && i < imgs.Length && i < 5; i++)
                        {
                            Image im = imgs[i];
                            if (im == null) continue;
                            ic += " [img" + i + " n=" + im.gameObject.name + " en=" + (im.enabled ? 1 : 0) + " sp=" + (im.sprite != null ? im.sprite.name : "null") +
                                  " r=" + im.rectTransform.rect.width.ToString("0") + "x" + im.rectTransform.rect.height.ToString("0") +
                                  " col=" + im.color.r.ToString("0.00") + "/" + im.color.g.ToString("0.00") + "/" + im.color.b.ToString("0.00") + "/" + im.color.a.ToString("0.00") + "]";
                        }
                    }
                }
                catch { }
            }
            catch { }
        }
        private static GameObject _tplGo;
        private static TMP_FontAsset _tplFont;
        private static bool _open;
        private static GameObject _inputTpl;       // stripped clone of a game-native TMP_InputField (inactive template)
        private static string _inputTplSrc = "-";  // provenance of the template (scene/path/props) for logs
        private static TMP_InputField _nativeField; // current native input field instance (inside _dyn)
        private static bool _nativeFieldForName;
        private static double _focusFieldAt;
        private static int _focusTries;
        private static double _nextTplScan;
        private static string _candSig = "";
        private static int _pendingCancel;          // 1 = name edit canceled by TMP (Esc), 2 = remark edit canceled
        private static RectTransform _addHost;      // static host for the add-friend pairing-code input
        private static GameObject _addFallback;     // placeholder shown until the native field template is ready
        private static TMP_InputField _addField;    // persistent native input for entering a friend's pairing code
        private static double _addFocusAt;
        private static int _addFocusTries;
        private static RectTransform _canvasRt;     // canvas rect the panel lives in (for window-fitted scaling)
        private static float _baseCorr = 1f;        // 1080-reference normalization factor computed in BuildPanel
        private static float _fitScale = -1f;       // last applied localScale
        private static int _fitW, _fitH;            // last Screen size seen by FitPanel
        private static double _nextScan, _nextRefresh, _entryActivateAt;

        internal static bool HasNativeField { get { return _nativeField != null; } }
        internal static bool HasTemplate { get { return _inputTpl != null && UiKit.Alive(_inputTpl); } }

        /// <summary>Rebuild immediately (used when entering/leaving an edit so the native field appears without delay).</summary>
        public static void RefreshNow(FriendRoomsMod m)
        {
            try { if (_open) Refresh(m, true); } catch { }
        }

        /// <summary>
        /// Fit the 1160x880 design to the game window: the whole window is scaled so it takes at most ~70% of the canvas
        /// height and ~64% of the canvas width (so on small / narrow windows it shrinks along with the game and leaves the
        /// HUD visible). Re-evaluated whenever the window size changes.
        /// </summary>
        private static void FitPanel(FriendRoomsMod m, bool force)
        {
            try
            {
                _fitW = Screen.width; _fitH = Screen.height;
                if (_panelRt == null || !UiKit.Alive(_panelRt)) return;
                RectTransform cr = _canvasRt;
                if (cr == null || !UiKit.Alive(cr))
                {
                    try { if (_panelRt.parent != null) cr = UiKit.FindOn<RectTransform>(_panelRt.parent.gameObject); } catch { }
                    if (cr == null || !UiKit.Alive(cr)) return;
                    _canvasRt = cr;
                }
                float cw = 0f, ch = 0f;
                try { cw = cr.rect.width; ch = cr.rect.height; } catch { }
                if (cw < 10f || ch < 10f) return;
                float k = Mathf.Min(0.70f * ch / PanelH, 0.64f * cw / PanelW);
                if (k > 1f) k = 1f;
                if (k < 0.30f) k = 0.30f;
                float s = _baseCorr * k;
                if (!force && _fitScale > 0f && Math.Abs(s - _fitScale) < 0.004f) return;
                _fitScale = s;
                _panelRt.localScale = new Vector3(s, s, 1f);
                try { m.Log("nui fit canvas=" + cw.ToString("0", CultureInfo.InvariantCulture) + "x" + ch.ToString("0", CultureInfo.InvariantCulture) +
                    " screen=" + Screen.width + "x" + Screen.height + " k=" + k.ToString("0.###", CultureInfo.InvariantCulture) +
                    " scale=" + s.ToString("0.###", CultureInfo.InvariantCulture)); } catch { }
            }
            catch { }
        }
        private static string _sig = "";
        private static int _failLogs;
        private static readonly HashSet<string> _logged = new HashSet<string>();
        private static readonly List<GameObject> _dyn = new List<GameObject>();

        internal static bool IsOpen { get { return _open && _panel != null; } }

        public static void LogState(FriendRoomsMod m)
        {
            try
            {
                float raw = -1f, pa = -1f;
                try { if (_hudCg != null) raw = _hudCg.alpha; } catch { }
                try { if (_panelCg != null) pa = _panelCg.alpha; } catch { }
                bool cgAct = false;
                try { cgAct = _hudCg != null && _hudCg.gameObject.activeInHierarchy; } catch { }
                m.Log("nui info open=" + (_open ? 1 : 0) + " entry=" + (_entry != null ? 1 : 0) + " panel=" + (_panel != null ? 1 : 0) +
                    " hudRaw=" + raw.ToString("0.##", CultureInfo.InvariantCulture) + " cgAct=" + (cgAct ? 1 : 0) +
                    " hudA=" + HudAlpha().ToString("0.##", CultureInfo.InvariantCulture) + " panelA=" + pa.ToString("0.##", CultureInfo.InvariantCulture) +
                    " edit=" + (NativeUi.IsSceneLoaded("S_RoomEditScene") ? 1 : 0) +
                    " active=" + (_panel != null && _panel.activeSelf ? 1 : 0) + " parent=" + (_panel != null && _panel.transform.parent != null ? _panel.transform.parent.name : "-") +
                    " tpl=" + (_inputTpl != null ? 1 : 0) + " fld=" + (_nativeField != null ? 1 : 0) +
                    " fldFocus=" + (_nativeField != null && _nativeField.isFocused ? 1 : 0) +
                    " fldText=" + (_nativeField != null ? (_nativeField.text ?? "").Length : -1) +
                    " fldCfg=" + (_nativeField != null ? FieldProps(_nativeField) : "-"));
                // panel geometry for automated UI tests: canvas rect (canvas units), fit scale, derived panel pixel rect (top-left origin, client px)
                try
                {
                    if (_panelRt != null && _canvasRt != null)
                    {
                        float cw = _canvasRt.rect.width, ch = _canvasRt.rect.height;
                        if (cw > 10f && ch > 10f)
                        {
                            float pxw = PanelW * _fitScale * (Screen.width / cw);
                            float pxh = PanelH * _fitScale * (Screen.height / ch);
                            float x0 = (Screen.width - pxw) * 0.5f, y0 = (Screen.height - pxh) * 0.5f;
                            m.Log("nui geo screen=" + Screen.width + "x" + Screen.height + " canvas=" + cw.ToString("0", CultureInfo.InvariantCulture) + "x" + ch.ToString("0", CultureInfo.InvariantCulture) +
                                " fit=" + _fitScale.ToString("0.###", CultureInfo.InvariantCulture) +
                                " px=" + x0.ToString("0") + "," + y0.ToString("0") + "," + (x0 + pxw).ToString("0") + "," + (y0 + pxh).ToString("0"));
                        }
                    }
                }
                catch { }
            }
            catch { }
        }

        /// <summary>True only while the player is standing in their own room (S_RoomScene) with no other full-screen scene over it.</summary>
        private static bool SceneAllowsPanel()
        {
            try
            {
                string act = "";
                try
                {
                    UnityEngine.SceneManagement.Scene sc = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                    act = sc.name ?? "";
                }
                catch { }
                if (!string.IsNullOrEmpty(act) && act != "S_RoomScene" && !NativeUi.IsMultiRoomHudScene(act)) return false;
                if (NativeUi.IsSceneLoaded("S_RoomEditScene") || NativeUi.IsSceneLoaded("S_JoinMultiRoomScene") || NativeUi.IsSceneLoaded("S_CreateMultiRoomScene")
                    || NativeUi.IsSceneLoaded("S_DiaryScene") || NativeUi.IsSceneLoaded("S_SettingsScene") || NativeUi.IsSceneLoaded("S_SelectRoomSlotScene")
                    || NativeUi.IsSceneLoaded("S_AvatarCustomScene") || NativeUi.IsSceneLoaded("S_AvatarTopScene") || NativeUi.IsSceneLoaded("S_MyItemsScene")
                    || NativeUi.IsSceneLoaded("S_BaseCostumeSelectScene") || NativeUi.IsSceneLoaded("S_CustomizedAvatarItemEditScene")
                    || NativeUi.IsSceneLoaded("S_ShareMultiRoomScene") || NativeUi.IsSceneLoaded("S_MultiRoomInfoScene") || NativeUi.IsSceneLoaded("S_ReadLetterScene")
                    || NativeUi.IsSceneLoaded("S_GraffitiModeScene") || NativeUi.IsSceneLoaded("S_ConfirmInvitationToMultiRoomScene"))
                    return false;
                return true;
            }
            catch { return true; }
        }

        /// <summary>How visible the room HUD currently is (0 = hidden by game: idle auto-hide, edit mode, full-screen native windows...).</summary>
        private static float HudAlpha()
        {
            // NOTE: default is 1 (visible) when the HUD CanvasGroup reference is not available yet;
            // only an existing-but-hidden HUD may drive the panel to 0.
            float a = 1f;
            try
            {
                if (_hudCg != null)
                {
                    bool act = _hudCg.gameObject.activeInHierarchy;
                    a = act ? _hudCg.alpha : 0f;
                }
            }
            catch { a = 1f; }
            if (!SceneAllowsPanel()) a = 0f;
            if (a < 0f) a = 0f; else if (a > 1f) a = 1f;
            return a;
        }

        private static void LogOnce(FriendRoomsMod m, string key, string msg)
        {
            try { if (m != null && _logged.Add(key)) m.Log("nui " + msg); } catch { }
        }

        // ============================================================ public control

        public static void Toggle(FriendRoomsMod m, string why)
        {
            if (m == null) return;
            if (IsOpen) Close(m, why); else Open(m, why);
        }

        public static void Open(FriendRoomsMod m, string why)
        {
            if (m == null) return;
            if (_panel == null) { _nextScan = 0; Tick(m); }
            if (_panel == null) { LogOnce(m, "noopen", "open but panel not built yet"); return; }
            _open = true;
            try { _panel.SetActive(true); _panel.transform.SetAsLastSibling(); } catch { }
            _sig = "";
            try { m.Log("nui open why=" + why); } catch { }
            Refresh(m, true);
        }

        public static void Close(FriendRoomsMod m, string why)
        {
            _open = false;
            // leaving the window discards any unfinished edit (native-window behaviour; also keeps the next open clean)
            if (m != null)
            {
                try { if (m.NameEditActive) { m.NameEditActive = false; m.NameText = ""; } } catch { }
                try { if (m.RemarkEditId != 0) { m.RemarkEditId = 0; m.RemarkText = ""; } } catch { }
                try { m.AddFriendText = ""; } catch { }
            }
            ReleaseNativeField();
            _addFocusAt = 0; _addFocusTries = 0;
            try { if (_addField != null) { _addField.SetTextWithoutNotify(""); _addField.DeactivateInputField(); } } catch { }
            if (_panel != null) { try { _panel.SetActive(false); } catch { } }
            try { if (m != null) m.Log("nui close why=" + why); } catch { }
        }

        // ============================================================ native TMP_InputField (game's own input prefab)

        private static string PathOf(Transform t, out string scene)
        {
            scene = "";
            if (t == null) return "-";
            try { var sc = t.gameObject.scene; if (sc.IsValid() && sc.isLoaded) scene = sc.name ?? ""; } catch { }
            string s = t.name ?? "?";
            try
            {
                Transform p = t.parent;
                int depth = 0;
                while (p != null && depth < 4) { s = (p.name ?? "?") + "/" + s; p = p.parent; depth++; }
            }
            catch { }
            return s;
        }

        /// <summary>Diagnostic snapshot of a TMP_InputField (the fields that decide masking / validation / IME behaviour).</summary>
        private static string FieldProps(TMP_InputField f)
        {
            if (f == null) return "null";
            int ct = -1, it = -1, cv = -1, lim = -1, lt = -1, ac = -1, rich = -1, ro = -1, inter = -1, onval = -1, foc = -1, len = -1;
            try { ct = (int)f.contentType; } catch { }
            try { it = (int)f.inputType; } catch { }
            try { cv = (int)f.characterValidation; } catch { }
            try { lim = f.characterLimit; } catch { }
            try { lt = (int)f.lineType; } catch { }
            try { ac = (int)f.asteriskChar; } catch { }
            try { rich = f.richText ? 1 : 0; } catch { }
            try { ro = f.readOnly ? 1 : 0; } catch { }
            try { inter = f.interactable ? 1 : 0; } catch { }
            try { onval = f.onValidateInput != null ? 1 : 0; } catch { }
            try { foc = f.isFocused ? 1 : 0; } catch { }
            try { len = (f.text ?? "").Length; } catch { }
            return "ct=" + ct + " it=" + it + " cv=" + cv + " lim=" + lim + " lt=" + lt + " achar=" + ac
                + " rich=" + rich + " ro=" + ro + " inter=" + inter + " onval=" + onval + " focus=" + foc + " chars=" + len;
        }

        /// <summary>
        /// Pick a native TMP_InputField from the currently loaded scenes as template source. A plain text field
        /// (ContentType.Standard / InputType.Standard / CharacterValidation.None) is strongly preferred; the masked
        /// lobby-id field of the join scene is only a fallback (AddNativeField always re-configures the clone anyway).
        /// </summary>
        private static void ScanInputTemplates(FriendRoomsMod m, bool forceLog)
        {
            try
            {
                if (_panel == null) return;
                var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(TMP_InputField)));
                if (arr == null) return;
                Transform best = null; int bestScore = int.MinValue; string bestInfo = "-";
                StringBuilder sb = null;
                for (int i = 0; i < arr.Length; i++)
                {
                    TMP_InputField f = null;
                    try { var o = arr[i]; if (o != null) f = o.TryCast<TMP_InputField>(); } catch { }
                    if (f == null) continue;
                    Transform t = null; try { t = f.transform; } catch { }
                    if (t == null) continue;
                    string scene; string path = PathOf(t, out scene);
                    if (scene.Length == 0) continue; // prefab asset / not in a loaded scene
                    string selfName = t.name ?? "";
                    if (selfName.StartsWith("FR_", StringComparison.Ordinal)) continue; // our own fields / template clone
                    int ct = -1, it = -1, cv = -1, lt = -1, onval = 0, rich = 0;
                    try { ct = (int)f.contentType; } catch { }
                    try { it = (int)f.inputType; } catch { }
                    try { cv = (int)f.characterValidation; } catch { }
                    try { lt = (int)f.lineType; } catch { }
                    try { onval = f.onValidateInput != null ? 1 : 0; } catch { }
                    try { rich = f.richText ? 1 : 0; } catch { }
                    bool common = false; try { common = t.parent != null && (t.parent.name ?? "") == "CommonInputField"; } catch { }
                    bool activeGo = false; try { activeGo = t.gameObject.activeInHierarchy; } catch { }
                    int score = 0;
                    if (ct == 0 && it == 0 && cv == 0) score += 100;   // plain text field
                    else if (ct == 5 || ct == 9) score += 40;           // Name / Custom
                    if (it == 0) score += 10;
                    if (cv == 0) score += 10;
                    if (onval == 0) score += 10;
                    if (rich == 1) score += 5;
                    if (lt == 0) score += 5;                            // single line
                    if (common) score += 3;
                    if (selfName == "InputField (TMP)") score += 3;
                    if (scene == "S_RoomScene" || NativeUi.IsMultiRoomHudScene(scene)) score += 15;
                    if (activeGo) score += 2;
                    if (ct == 7 || it == 2) score -= 60;                // Password / masked: last resort only
                    string info = scene + " :: " + path + " :: " + FieldProps(f) + " active=" + (activeGo ? 1 : 0) + " score=" + score;
                    if (sb == null) sb = new StringBuilder();
                    if (sb.Length < 1500) sb.Append(" | ").Append(info);
                    if (score > bestScore) { bestScore = score; best = t; bestInfo = info; }
                }
                string cand = sb != null ? sb.ToString() : "";
                if (cand.Length > 0 && (forceLog || cand != _candSig))
                {
                    _candSig = cand;
                    m.Log("nui input_candidates" + cand);
                }
                if (best == null) return;
                GameObject tpl = UiKit.CloneInactive(best, _panel.transform, "FR_InputTpl");
                if (tpl == null) { LogOnce(m, "notpl2", "input template clone failed"); return; }
                UiKit.StripLogic(tpl);
                try { tpl.SetActive(false); } catch { }
                _inputTpl = tpl;
                _inputTplSrc = bestInfo;
                m.Log("nui input_tpl from " + bestInfo);
            }
            catch (Exception e) { LogOnce(m, "tplerr", "input template err " + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>Force the cloned instance to a plain, unmasked, single-line text field that accepts any characters (CJK/IME/emoji).</summary>
        private static string ApplyPlainInputConfig(TMP_InputField f, int limit)
        {
            if (f == null) return "null";
            var err = new StringBuilder();
            // contentType first (TMP's EnforceContentType resets validation/inputType/keyboardType for us), then pin every field explicitly.
            try { f.contentType = TMP_InputField.ContentType.Standard; } catch (Exception e) { err.Append("ct:" + e.GetType().Name + ";"); }
            try { f.inputType = TMP_InputField.InputType.Standard; } catch (Exception e) { err.Append("it:" + e.GetType().Name + ";"); }
            try { f.characterValidation = TMP_InputField.CharacterValidation.None; } catch (Exception e) { err.Append("cv:" + e.GetType().Name + ";"); }
            try { f.onValidateInput = null; } catch (Exception e) { err.Append("ov:" + e.GetType().Name + ";"); }
            try { f.lineType = TMP_InputField.LineType.SingleLine; } catch (Exception e) { err.Append("lt:" + e.GetType().Name + ";"); }
            try { f.readOnly = false; } catch (Exception e) { err.Append("ro:" + e.GetType().Name + ";"); }
            try { f.interactable = true; } catch (Exception e) { err.Append("in:" + e.GetType().Name + ";"); }
            try { f.richText = true; } catch (Exception e) { err.Append("rt:" + e.GetType().Name + ";"); }
            try { f.asteriskChar = '*'; } catch (Exception e) { err.Append("ac:" + e.GetType().Name + ";"); }
            // the HabitTask template has onFocusSelectAll=true (select-all on focus), which made the first typed character replace the existing name
            try { f.onFocusSelectAll = false; } catch (Exception e) { err.Append("fa:" + e.GetType().Name + ";"); }
            try { f.characterLimit = limit; } catch (Exception e) { err.Append("lim:" + e.GetType().Name + ":" + e.Message + ";"); }
            // second pass: characterLimit last (in case an earlier TMP setter re-ran content enforcement)
            try { f.characterLimit = limit; } catch { }
            try { err.Append("req=" + limit + " readback=" + f.characterLimit); } catch { }
            return err.ToString();
        }

        private static void ReleaseNativeField()
        {
            var f = _nativeField;
            _nativeField = null; _focusFieldAt = 0; _focusTries = 0;
            UeRestore();
            if (f == null) return;
            try { f.DeactivateInputField(); } catch { }
            try
            {
                var es = EventSystem.current;
                if (es != null && es.currentSelectedGameObject != null && f.gameObject != null
                    && es.currentSelectedGameObject.Pointer == f.gameObject.Pointer)
                    es.SetSelectedGameObject(null);
            }
            catch { }
        }

        /// <summary>Common visual/interaction setup of a cloned native TMP_InputField (placeholder font, text font, click hit area, pointer-down hook).</summary>
        private static void StyleNativeField(GameObject go, string placeholder, UnityAction onPointerDown)
        {
            if (go == null) return;
            try
            {
                Transform ta = null; try { ta = FindDeep(go.transform, "Text Area"); } catch { }
                Transform pt = ta != null ? ta.Find("Placeholder") : null;
                if (pt == null) { try { pt = FindDeep(go.transform, "Placeholder"); } catch { } }
                if (pt != null)
                {
                    var phT = UiKit.FindOn<TextMeshProUGUI>(pt.gameObject);
                    if (phT != null)
                    {
                        UiKit.EnsureFont(phT);
                        UiKit.StyleTmp(phT, 14f, new Color(0.70f, 0.77f, 0.85f, 0.85f), TextAlignmentOptions.MidlineLeft, false);
                        // extra inner left padding so placeholder/text clearly sits inside the pill (was hugging the left edge)
                        try { phT.margin = new Vector4(10f, 2f, 6f, 2f); } catch { }
                        phT.text = placeholder ?? "";
                    }
                }
                Transform tt = ta != null ? ta.Find("Text") : null;
                if (tt != null)
                {
                    var tx = UiKit.FindOn<TextMeshProUGUI>(tt.gameObject);
                    if (tx != null)
                    {
                        UiKit.EnsureFont(tx);
                        UiKit.StyleTmp(tx, 15f, new Color(0.96f, 0.97f, 0.99f, 1f), TextAlignmentOptions.MidlineLeft, false);
                        try { tx.margin = new Vector4(10f, 2f, 6f, 2f); } catch { }
                    }
                }
                // keep the field's own frame image (native T_Slot_BG_Selected_Frame) clickable as the focus hit area
                var bgImg = UiKit.FindOn<Image>(go);
                if (bgImg != null) { bgImg.raycastTarget = true; }
                // Clicking the field normally lets TMP select itself; schedule our own focus retry too, so clicking works even
                // when EventSystem selection from TMP is refused (UnityExplorer prefix) and DoFocus has to unlock it first.
                try
                {
                    var trig = go.AddComponent<EventTrigger>();
                    if (trig != null)
                    {
                        var entry = new EventTrigger.Entry();
                        entry.eventID = EventTriggerType.PointerDown;
                        entry.callback.AddListener((UnityAction<BaseEventData>)(ed => InvokeAction(onPointerDown)));
                        trig.triggers.Add(entry);
                    }
                }
                catch { }
            }
            catch { }
        }

        private static void InvokeAction(UnityAction a)
        {
            try { if (a != null) a.Invoke(); } catch { }
        }

        /// <summary>Instantiate the native TMP_InputField inside the edit row and wire its events.</summary>
        private static TMP_InputField AddNativeField(FriendRoomsMod m, bool forName, string initial, string placeholder, float x, float top, float w, float h)
        {
            try
            {
                if (_inputTpl == null) return null;
                // dark pill behind the field (same look as the add-friend input; the template's own frame is nearly invisible unfocused)
                AddFieldBg(forName ? "NameFieldBg" : "RemarkFieldBg", x, top, w, h);
                GameObject go = Object.Instantiate(_inputTpl, _content, false) as GameObject;
                if (go == null) return null;
                go.name = "FR_InputField";
                UiKit.RectTL(go, x, top, w, h);
                TMP_InputField f = null;
                try { f = go.GetComponent<TMP_InputField>(); } catch { }
                if (f == null) { try { f = UiKit.FindOn<TMP_InputField>(go); } catch { } }
                if (f == null) { Object.Destroy(go); return null; }
                // the clone source is only a shape donor; always reset it to a plain, unmasked text field (no password/validation inherited)
                string cfgMsg = ApplyPlainInputConfig(f, forName ? 24 : 48);
                try { m.Log("nui field apply " + cfgMsg); } catch { }
                StyleNativeField(go, placeholder, (UnityAction)ScheduleRefocus);
                try { f.SetTextWithoutNotify(initial ?? ""); } catch { try { f.text = initial ?? ""; } catch { } }
                try { f.caretPosition = (initial ?? "").Length; } catch { }
                try { m.Log("nui field cfg srclen=" + (initial ?? "").Length + " " + FieldProps(f)); } catch { }
                try
                {
                    f.onValueChanged.AddListener((UnityAction<string>)(s =>
                    {
                        var mod = FriendRoomsMod.I; if (mod == null) return;
                        int maxLen = forName ? 24 : 48;
                        string v = s ?? "";
                        if (v.Length > maxLen)
                        {
                            // TMP's own characterLimit setter did not persist on the cloned field (readback 0), so enforce the limit here
                            v = v.Substring(0, maxLen);
                            try { f.SetTextWithoutNotify(v); f.caretPosition = v.Length; } catch { }
                        }
                        if (forName) mod.NameText = v; else mod.RemarkText = v;
                    }));
                }
                catch (Exception e) { m.Log("nui field_onvalue_exc " + e.GetType().Name); }
                try
                {
                    f.onSubmit.AddListener((UnityAction<string>)(s =>
                    {
                        var mod = FriendRoomsMod.I; if (mod == null) return;
                        try
                        {
                            string v = s ?? "";
                            int maxLen = forName ? 24 : 48;
                            if (v.Length > maxLen) v = v.Substring(0, maxLen);
                            m.Log("nui field submit len=" + v.Length);
                            if (forName)
                            {
                                if (mod.NameEditActive) { mod.NameText = v; mod.SaveName(); }
                            }
                            else
                            {
                                if (mod.RemarkEditId != 0) { mod.RemarkText = v; mod.SaveRemark(); }
                            }
                        }
                        catch { }
                    }));
                }
                catch (Exception e) { m.Log("nui field_onsubmit_exc " + e.GetType().Name); }
                try
                {
                    f.onValueChanged.AddListener((UnityAction<string>)(s =>
                    {
                        try
                        {
                            string v = s ?? "";
                            int na = 0; for (int k = 0; k < v.Length; k++) if (v[k] > 0x7F) na++;
                            m.Log("nui field value len=" + v.Length + " nonascii=" + na);
                        }
                        catch { }
                    }));
                    f.onSelect.AddListener((UnityAction<string>)(s => { try { m.Log("nui field select"); } catch { } }));
                    f.onDeselect.AddListener((UnityAction<string>)(s => { try { m.Log("nui field deselect"); } catch { } }));
                    f.onEndEdit.AddListener((UnityAction<string>)(s =>
                    {
                        try
                        {
                            bool canceled = false; try { canceled = f.wasCanceled; } catch { }
                            m.Log("nui field endedit len=" + ((s ?? "").Length) + " canceled=" + (canceled ? 1 : 0));
                            // TMP's own Esc handling (KeyPressed -> m_WasCanceled -> DeactivateInputField) bypasses our HandleKeys
                            if (canceled) _pendingCancel = forName ? 1 : 2;
                        }
                        catch { }
                    }));
                }
                catch { }
                try { go.SetActive(true); } catch { }
                _dyn.Add(go);
                _nativeField = f;
                _nativeFieldForName = forName;
                _focusTries = 6;
                _focusFieldAt = m.Now + 0.08;
                return f;
            }
            catch (Exception e) { m.Log("nui field_add_exc " + e.GetType().Name + ": " + e.Message); return null; }
        }

        // ---- UnityExplorer / UniverseLib interop workaround ----------------------------------------------
        // UniverseLib (shipped with UnityExplorer) Harmony-patches EventSystem.SetSelectedGameObject with a prefix
        // (UniverseLib.Input.EventSystemHelper.Prefix_EventSystem_SetSelectedGameObject) that REFUSES any selection outside
        // its own canvas while one of its panels is showing, unless ConfigManager.Allow_UI_Selection_Outside_UIBase is on.
        // With that prefix refusing the call, TMP_InputField.ActivateInputField() still flips m_AllowInput to true, but
        // EventSystem.currentSelectedGameObject stays null: keystrokes then leak to RoomShortcutInputBehaviour as room
        // shortcuts (opening a scene -> panel close -> TMP IME teardown crashed textinputframework.dll, 3 dumps 2026-12-18).
        // We only flip the flag (and restore it on release) when a selection attempt is actually refused.
        private static System.Reflection.PropertyInfo _ueAllowProp;
        private static bool _ueAllowTouched, _ueAllowOld;

        private static string UeState(bool unlock)
        {
            try
            {
                var asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    var a = asms[i];
                    string an = ""; try { an = a.GetName().Name ?? ""; } catch { }
                    if (an.IndexOf("UniverseLib", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var bf = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static;
                    var tUI = a.GetType("UniverseLib.UI.UniversalUI");
                    var tCfg = a.GetType("UniverseLib.Config.ConfigManager");
                    string any = "?", root = "?", allow = "?";
                    try
                    {
                        if (tUI != null)
                        {
                            var p = tUI.GetProperty("AnyUIShowing", bf);
                            if (p != null) { var v = p.GetValue(null); any = v == null ? "?" : v.ToString(); }
                            var p2 = tUI.GetProperty("CanvasRoot", bf);
                            if (p2 != null) root = p2.GetValue(null) != null ? "1" : "0";
                        }
                    }
                    catch { }
                    try
                    {
                        if (tCfg != null)
                        {
                            if (_ueAllowProp == null) _ueAllowProp = tCfg.GetProperty("Allow_UI_Selection_Outside_UIBase", bf);
                            if (_ueAllowProp != null)
                            {
                                if (unlock && !_ueAllowTouched && _ueAllowProp.CanRead && _ueAllowProp.CanWrite)
                                {
                                    object cur = _ueAllowProp.GetValue(null);
                                    bool cv = cur is bool && (bool)cur;
                                    if (!cv) { _ueAllowOld = cv; _ueAllowTouched = true; _ueAllowProp.SetValue(null, true); }
                                }
                                object now = _ueAllowProp.GetValue(null);
                                allow = (now is bool && (bool)now) ? "1" : "0";
                            }
                        }
                    }
                    catch { allow = "exc"; }
                    return "ue(" + an + ") any=" + any + " root=" + root + " allowOutside=" + allow;
                }
            }
            catch { }
            return "ue none";
        }

        private static void UeRestore()
        {
            try
            {
                if (_ueAllowTouched && _ueAllowProp != null) _ueAllowProp.SetValue(null, _ueAllowOld);
            }
            catch { }
            _ueAllowTouched = false;
        }

        /// <summary>
        /// One focus attempt for a native TMP_InputField: select it in EventSystem (unlocking UniverseLib's selection block
        /// only if the first attempt is refused) and activate it only once the selection really points at the field.
        /// Returns 2 = focused, 1 = selected (TMP will flip isFocused in its next LateUpdate), 0 = selection refused.
        /// </summary>
        private static int FocusStep(FriendRoomsMod m, TMP_InputField f, string tag, int tries, out string msg)
        {
            msg = "";
            if (f == null) return 0;
            bool focused = false;
            try { focused = f.isFocused; } catch { }
            if (focused) return 2;
            IntPtr wantGo = IntPtr.Zero;
            try { wantGo = f.gameObject.Pointer; } catch { }
            EventSystem es = null;
            string exc = "-";
            try { es = EventSystem.current; } catch (Exception e) { exc = e.GetType().Name; }
            bool selOk = false;
            string ue = "ue none";
            if (es != null)
            {
                try { es.SetSelectedGameObject(f.gameObject); } catch (Exception e) { exc = e.GetType().Name; }
                try { selOk = es.currentSelectedGameObject != null && es.currentSelectedGameObject.Pointer == wantGo; } catch { }
                ue = UeState(false);
                if (!selOk)
                {
                    string before = ue;
                    ue = UeState(true);
                    try { es.SetSelectedGameObject(f.gameObject); } catch (Exception e) { exc = e.GetType().Name; }
                    try { selOk = es.currentSelectedGameObject != null && es.currentSelectedGameObject.Pointer == wantGo; } catch { }
                    if (ue != before) m.Log(tag + " ue_unlock " + before + " -> " + ue);
                }
                if (selOk)
                {
                    // Only activate after the field really is the EventSystem selection. Activating without selection
                    // lets keystrokes leak to the room shortcuts and crashes textinputframework.dll when the scene changes.
                    try { f.ActivateInputField(); } catch { }
                    try { f.Select(); } catch { }
                }
            }
            try { focused = f.isFocused; } catch { }
            string esName = "null";
            try { if (es != null) esName = (es.name ?? "?") + "@" + (es.enabled ? 1 : 0); } catch { }
            msg = tag + " sel=" + (selOk ? 1 : 0) + " focused=" + (focused ? 1 : 0) + " tries=" + tries + " es=" + esName + " exc=" + exc + " " + ue;
            return focused ? 2 : (selOk ? 1 : 0);
        }

        private static void DoFocusStep(FriendRoomsMod m, TMP_InputField f, string tag, ref double at, ref int tries)
        {
            try
            {
                if (f == null) { at = 0; return; }
                string msg;
                int st = FocusStep(m, f, tag, tries, out msg);
                if (msg.Length > 0) m.Log(msg);
                if (st == 2 || tries <= 0) { at = 0; tries = 0; return; }
                tries--;
                at = m.Now + (st == 1 ? 0.15 : 0.25); // selected: TMP flips isFocused in its next LateUpdate
            }
            catch { at = 0; }
        }

        private static void DoFocusNativeField(FriendRoomsMod m)
        {
            DoFocusStep(m, _nativeField, "nui focus", ref _focusFieldAt, ref _focusTries);
        }

        private static void DoFocusAddField(FriendRoomsMod m)
        {
            DoFocusStep(m, _addField, "nui addfocus", ref _addFocusAt, ref _addFocusTries);
        }

        private static string NativeFieldText()
        {
            try { if (_nativeField != null) return _nativeField.text ?? ""; } catch { }
            return null;
        }

        /// <summary>Ask Tick to (re-)select + activate the native field shortly (after mouse clicks / paste).</summary>
        internal static void ScheduleRefocus()
        {
            try
            {
                var mod = FriendRoomsMod.I;
                if (_nativeField == null || mod == null) return;
                _focusTries = 6;
                _focusFieldAt = mod.Now + 0.03;
            }
            catch { }
        }

        // ------------------------------------------------------------ add-friend input (static, persistent native field)

        internal static bool AddFieldFocused
        {
            get { try { return _addField != null && _addField.isFocused; } catch { return false; } }
        }

        internal static string NativeAddFieldText()
        {
            try { if (_addField != null) return _addField.text ?? ""; } catch { }
            return "";
        }

        internal static void ClearAddField()
        {
            try
            {
                if (_addField != null)
                {
                    _addField.SetTextWithoutNotify("");
                    try { _addField.caretPosition = 0; } catch { }
                }
                var mod = FriendRoomsMod.I; if (mod != null) mod.AddFriendText = "";
            }
            catch { }
        }

        /// <summary>Ask Tick to (re-)select + activate the add-friend input shortly.</summary>
        internal static void ScheduleAddRefocus()
        {
            try
            {
                var mod = FriendRoomsMod.I;
                if (_addField == null || mod == null) return;
                _addFocusTries = 6;
                _addFocusAt = mod.Now + 0.03;
            }
            catch { }
        }

        /// <summary>Create the persistent "add friend by pairing code" native input inside the static host (once the template exists).</summary>
        private static void EnsureAddFriendField(FriendRoomsMod m)
        {
            try
            {
                if (_addHost == null || _addField != null || _inputTpl == null || m == null) return;
                // dark pill behind the input so the field is visibly clickable even before it is focused (template frame is subtle)
                try
                {
                    GameObject hb = new GameObject("AddHostBg");
                    RectTransform hrt = hb.AddComponent<RectTransform>();
                    hb.transform.SetParent(_addHost, false);
                    hrt.anchorMin = Vector2.zero; hrt.anchorMax = Vector2.one; hrt.pivot = new Vector2(0.5f, 0.5f);
                    hrt.offsetMin = Vector2.zero; hrt.offsetMax = Vector2.zero;
                    Image himg = hb.AddComponent<Image>();
                    if (UiKit.SpPill != null)
                    {
                        himg.sprite = UiKit.SpPill; himg.type = Image.Type.Sliced;
                        float sh = 168f; try { sh = himg.sprite.rect.height; } catch { }
                        himg.pixelsPerUnitMultiplier = (sh > 1f) ? (sh / 36f) : 1f;
                        himg.color = new Color(0.80f, 0.86f, 0.94f, 1f);
                    }
                    else himg.color = new Color(0.08f, 0.13f, 0.19f, 1f);
                    himg.raycastTarget = false;
                }
                catch { }
                GameObject go = Object.Instantiate(_inputTpl, _addHost, false) as GameObject;
                if (go == null) return;
                go.name = "FR_AddField";
                UiKit.RectTL(go, 0f, 0f, 230f, 36f);
                TMP_InputField f = null;
                try { f = go.GetComponent<TMP_InputField>(); } catch { }
                if (f == null) { try { f = UiKit.FindOn<TMP_InputField>(go); } catch { } }
                if (f == null) { Object.Destroy(go); return; }
                string cfgMsg = ApplyPlainInputConfig(f, 24);
                StyleNativeField(go, "输入对方配对码…", (UnityAction)ScheduleAddRefocus);
                string init = m.AddFriendText ?? "";
                try { f.SetTextWithoutNotify(init); } catch { try { f.text = init; } catch { } }
                try { f.caretPosition = init.Length; } catch { }
                try
                {
                    f.onValueChanged.AddListener((UnityAction<string>)(s =>
                    {
                        var mod = FriendRoomsMod.I; if (mod == null) return;
                        string v = s ?? "";
                        if (v.Length > 24)
                        {
                            v = v.Substring(0, 24);
                            try { f.SetTextWithoutNotify(v); f.caretPosition = v.Length; } catch { }
                        }
                        mod.AddFriendText = v;
                    }));
                    f.onSubmit.AddListener((UnityAction<string>)(s =>
                    {
                        var mod = FriendRoomsMod.I; if (mod == null) return;
                        try { mod.SubmitAddFriendInput(s ?? ""); } catch { }
                    }));
                    f.onSelect.AddListener((UnityAction<string>)(s => { try { m.Log("nui addfield select"); } catch { } }));
                    f.onDeselect.AddListener((UnityAction<string>)(s => { try { m.Log("nui addfield deselect"); } catch { } }));
                }
                catch { }
                try { go.SetActive(true); } catch { }
                if (_addFallback != null) { try { Object.Destroy(_addFallback); } catch { } _addFallback = null; }
                _addField = f;
                _addFocusAt = 0; _addFocusTries = 0;
                m.Log("nui addfield built " + cfgMsg + " " + FieldProps(f));
            }
            catch (Exception e) { LogOnce(m, "addfielderr", "addfield err " + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>Is a screen point (px, bottom-left origin, same space as Mouse.current.position) inside the panel rect?</summary>
        private static bool PanelContainsScreenPoint(Vector2 sp)
        {
            try
            {
                RectTransform cr = _canvasRt;
                if (cr == null || !UiKit.Alive(cr) || _fitScale <= 0f) return false;
                float cw = cr.rect.width, ch = cr.rect.height;
                if (cw < 10f || ch < 10f) return false;
                float pxw = PanelW * _fitScale * (Screen.width / cw);
                float pxh = PanelH * _fitScale * (Screen.height / ch);
                float x0 = (Screen.width - pxw) * 0.5f, y0 = (Screen.height - pxh) * 0.5f;
                return sp.x >= x0 && sp.x <= x0 + pxw && sp.y >= y0 && sp.y <= y0 + pxh;
            }
            catch { return false; }
        }

        private static bool EntryContainsScreenPoint(Vector2 sp)
        {
            try
            {
                if (_entryRt == null || !UiKit.Alive(_entryRt)) return false;
                return RectTransformUtility.RectangleContainsScreenPoint(_entryRt, sp, null);
            }
            catch { return false; }
        }

        // ============================================================ tick

        public static void Tick(FriendRoomsMod m)
        {
            if (m == null) return;
            double now = m.Now;
            try
            {
                if (_entry == null || _panel == null)
                {
                    if (now >= _nextScan)
                    {
                        _nextScan = now + 1.5;
                        TryEnsure(m);
                    }
                }
                else if (_entry != null && !_entry.activeSelf && now >= _entryActivateAt)
                {
                    try { _entry.SetActive(true); } catch { }
                }
                if (_entry != null && _entryStats != null)
                {
                    if (now < _entryFixUntil) PlaceEntryBeside();
                    else if (now >= _entryFollowAt) { _entryFollowAt = now + 0.5; PlaceEntryBeside(); }
                    if (!_entryDiagFinal && now >= _entryFixUntil) { _entryDiagFinal = true; DiagnoseEntry(m, "final"); }
                }
                // window-fitted panel scale: re-evaluate whenever the game window is resized
                if (_panelRt != null && (Screen.width != _fitW || Screen.height != _fitH)) FitPanel(m, true);
                // native input-field template: pick a plain text TMP_InputField from the loaded scenes (throttled; re-scans until one is captured)
                if (_inputTpl != null && !UiKit.Alive(_inputTpl)) { _inputTpl = null; _inputTplSrc = "-"; }
                if (_inputTpl == null && _panel != null && now >= _nextTplScan)
                {
                    _nextTplScan = now + 1.5;
                    if (NativeUi.IsSceneLoaded("S_RoomScene") || NativeUi.IsMultiRoomHudLoaded()) ScanInputTemplates(m, false);
                }
                if (_addField != null && (_addField.gameObject == null || !UiKit.Alive(_addField.gameObject))) { _addField = null; _addFocusAt = 0; _addFocusTries = 0; }
                if (_panel != null && _addField == null && _addHost != null && _inputTpl != null) EnsureAddFriendField(m);
                if (_addField != null && _addFocusAt > 0 && now >= _addFocusAt) DoFocusAddField(m);
                if (_nativeField != null && _focusFieldAt > 0 && now >= _focusFieldAt) DoFocusNativeField(m);
                if (_pendingCancel != 0)
                {
                    int pc = _pendingCancel; _pendingCancel = 0;
                    if (pc == 1) m.CancelNameEdit(); else m.CancelRemark();
                }
                // left click outside the window closes it — passive detection only (no full-screen blocker: game UI / HUD buttons
                // stay clickable, the same click also reaches the button under the cursor)
                if (_open && _panel != null)
                {
                    try
                    {
                        var ms = Mouse.current;
                        if (ms != null && ms.leftButton.wasPressedThisFrame)
                        {
                            Vector2 mp = ms.position.ReadValue();
                            if (!PanelContainsScreenPoint(mp) && !EntryContainsScreenPoint(mp)) Close(m, "outside");
                        }
                    }
                    catch { }
                }
                // leaving the own room (diary / edit / avatar / join list / multi-room / home / ...) closes the window for real,
                // so it does not pop back open when returning to the room
                if (_open && !SceneAllowsPanel())
                {
                    Close(m, "scene");
                }
                if (_open)
                {
                    // follow the room HUD auto-hide: mirror the HUD visibility on our window (idle fade stays "open", just transparent)
                    float hudA = 1f;
                    try
                    {
                        hudA = HudAlpha();
                        if (_panelCg != null && _panel != null)
                        {
                            if (Math.Abs(_panelCg.alpha - hudA) > 0.002f) _panelCg.alpha = hudA;
                            bool inter = hudA > 0.5f;
                            if (_panelCg.interactable != inter) _panelCg.interactable = inter;
                            if (_panelCg.blocksRaycasts != inter) _panelCg.blocksRaycasts = inter;
                        }
                    }
                    catch { }
                    if (_hudVisLogged < 0) _hudVisLogged = hudA > 0.5f ? 1 : 0;
                    else
                    {
                        int vis = hudA > 0.5f ? 1 : 0;
                        if (vis != _hudVisLogged)
                        {
                            _hudVisLogged = vis;
                            try { m.Log("nui hud_vis=" + vis + " a=" + hudA.ToString("0.##", CultureInfo.InvariantCulture)); } catch { }
                        }
                    }
                    if (hudA > 0.5f) HandleKeys(m);
                    if (now >= _nextRefresh)
                    {
                        _nextRefresh = now + 0.25;
                        Refresh(m, false);
                    }
                }
            }
            catch (Exception e)
            {
                if (_failLogs++ < 5) { try { m.Log("nui tick_exc " + e.GetType().Name + ": " + e.Message); } catch { } }
            }
        }

        // ============================================================ ensure / build

        private static Transform FindTopLeftMenu()
        {
            try
            {
                GameObject g = GameObject.Find("SceneContext/CommonCanvas/UIPartsGroup/Header/P_RoomTopLeftMenuObject");
                if (g != null)
                {
                    string sn = "";
                    try { sn = g.scene.name ?? ""; } catch { }
                    if (sn == "S_RoomScene" || NativeUi.IsMultiRoomHudScene(sn)) return g.transform;
                }
            }
            catch { }
            try
            {
                var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(Transform)));
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        Transform t = null;
                        try { var o = arr[i]; if (o != null) t = o.TryCast<Transform>(); } catch { }
                        if (t == null) continue;
                        string nm = ""; try { nm = t.name ?? ""; } catch { }
                        if (nm != "P_RoomTopLeftMenuObject") continue;
                        bool ok = false;
                        try { var sc = t.gameObject.scene; ok = sc.IsValid() && sc.isLoaded && (sc.name == "S_RoomScene" || NativeUi.IsMultiRoomHudScene(sc.name)); } catch { }
                        if (!ok) continue;
                        return t;
                    }
                }
            }
            catch { }
            return null;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            if (root == null) return null;
            try
            {
                if (root.name == name) return root;
                int n = root.childCount;
                for (int i = 0; i < n; i++)
                {
                    Transform c = null; try { c = root.GetChild(i); } catch { }
                    if (c == null) continue;
                    Transform r = FindDeep(c, name);
                    if (r != null) return r;
                }
            }
            catch { }
            return null;
        }

        private static void TryEnsure(FriendRoomsMod m)
        {
            // entry button + window live in the room HUD (S_RoomScene / S_RoomMultiScene / S_FriendPassMultiRoomScene);
            // other full-screen scenes must never rebuild them
            if (!SceneAllowsPanel()) return;
            UiKit.EnsureSprites();
            UiKit.WarmTypes();
            Transform menu = FindTopLeftMenu();
            if (menu == null) return;
            try
            {
                string scn = menu.gameObject.scene.name ?? "";
                if (scn != "S_RoomScene" && !NativeUi.IsMultiRoomHudScene(scn)) return;
            }
            catch { }
            Transform stats = null;
            try { stats = menu.Find("Body/P_SwitchStatisticsUIShownButtonObject"); } catch { }
            if (stats == null) stats = FindDeep(menu, "P_SwitchStatisticsUIShownButtonObject");
            if (stats == null) { LogOnce(m, "nostats", "top-left menu found but no stats button"); return; }
            if (_entry == null) BuildEntry(m, menu, stats);
            if (_panel == null) BuildPanel(m, stats);
        }

        private static void BuildEntry(FriendRoomsMod m, Transform menu, Transform stats)
        {
            try
            {
                Transform parent = stats.parent;
                if (parent == null) return;
                // stats button lives under Body/BuddyUIArea; the HUD fade CanvasGroup is on Body (walk up to find it)
                _hudCg = null;
                try
                {
                    Transform cur = parent;
                    for (int d = 0; cur != null && d < 4; d++)
                    {
                        CanvasGroup cg = UiKit.FindOn<CanvasGroup>(cur.gameObject);
                        if (cg != null) { _hudCg = cg; break; }
                        cur = cur.parent;
                    }
                }
                catch { _hudCg = null; }
                try { m.Log("nui hud_cg=" + (_hudCg != null ? _hudCg.gameObject.name : "none") + " alpha=" + (_hudCg != null ? _hudCg.alpha.ToString("0.##", CultureInfo.InvariantCulture) : "-")); } catch { }

                // ---- native TMP template from the HUD (label font etc.) ----
                if (!UiKit.Alive(_tplGo)) _tplGo = null;
                if (_tplGo == null)
                {
                    TextMeshProUGUI tpl = null;
                    try
                    {
                        var tmps = parent.GetComponentsInChildren<TextMeshProUGUI>(true);
                        for (int i = 0; tmps != null && i < tmps.Length; i++)
                        {
                            var t = tmps[i];
                            if (t == null) continue;
                            if (tpl == null) tpl = t;
                            bool hasFont = false;
                            try { hasFont = t.font != null; } catch { }
                            if (hasFont) { tpl = t; break; }
                        }
                    }
                    catch { }
                    if (tpl != null)
                    {
                        try { _tplFont = tpl.font; UiKit.SetFontSource(_tplFont); } catch { }
                        GameObject tg = UiKit.CloneInactive(tpl.transform, parent, TplName);
                        if (tg != null)
                        {
                            UiKit.StripLogic(tg);
                            try { tg.SetActive(false); } catch { }
                            _tplGo = tg;
                        }
                    }
                }

                // d0.7.10/0.7.11: stop cloning P_SwitchStatisticsUIShownButtonObject. After the game update its first Image was the
                // 24px icon (not a 64px dark disc) and its anchoredPosition no longer matched the layout, so the clone showed
                // two white icons poking above the HUD with no dark background. Build our own round button instead:
                // 64x64 dark disc (SpCircle, generated fallback) + centered 32x32 SpUsers icon, positioned by PlaceEntryBeside
                // from the stats button's world corners.
                _entrySize = 64f;
                GameObject clone = new GameObject(EntryName);
                clone.AddComponent<RectTransform>();
                clone.transform.SetParent(parent, false);
                RectTransform rt = clone.GetComponent<RectTransform>();
                try { rt.localScale = Vector3.one; rt.localRotation = Quaternion.identity; } catch { }
                Image bgImg = clone.AddComponent<Image>();
                if (UiKit.SpCircle != null)
                {
                    bgImg.sprite = UiKit.SpCircle;
                    bgImg.type = Image.Type.Simple;
                    bgImg.preserveAspect = true;
                }
                bgImg.color = new Color(0f, 24f / 255f, 38f / 255f, 229f / 255f);
                bgImg.raycastTarget = true;
                int iconSwapped = 1;
                Sprite iconSprite = UiKit.SpUsers;
                if (iconSprite == null)
                {
                    try
                    {
                        var simgs = stats.GetComponentsInChildren<Image>(true);
                        for (int i = 0; simgs != null && i < simgs.Length; i++)
                        {
                            Image sim = simgs[i];
                            if (sim == null) continue;
                            Sprite osp = null; try { osp = sim.sprite; } catch { }
                            if (osp != null) { iconSprite = osp; break; }
                        }
                    }
                    catch { }
                }
                if (iconSprite != null)
                {
                    GameObject igo = new GameObject("FR_EntryIcon");
                    igo.AddComponent<RectTransform>();
                    igo.transform.SetParent(clone.transform, false);
                    RectTransform irt = igo.GetComponent<RectTransform>();
                    irt.anchorMin = new Vector2(0.5f, 0.5f);
                    irt.anchorMax = new Vector2(0.5f, 0.5f);
                    irt.pivot = new Vector2(0.5f, 0.5f);
                    irt.anchoredPosition = Vector2.zero;
                    irt.sizeDelta = new Vector2(32f, 32f);
                    Image iimg = igo.AddComponent<Image>();
                    iimg.sprite = iconSprite;
                    iimg.type = Image.Type.Simple;
                    iimg.preserveAspect = true;
                    iimg.color = Color.white;
                    iimg.raycastTarget = false;
                    iconSwapped = 2;
                }
                Button btn = clone.AddComponent<Button>();
                btn.targetGraphic = bgImg;
                btn.transition = Selectable.Transition.ColorTint;
                try
                {
                    ColorBlock cb = btn.colors;
                    cb.normalColor = Color.white;
                    cb.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
                    cb.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
                    cb.selectedColor = Color.white;
                    cb.disabledColor = new Color(0.6f, 0.6f, 0.6f, 0.6f);
                    cb.fadeDuration = 0.08f;
                    btn.colors = cb;
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener((UnityAction)(() => Toggle(FriendRoomsMod.I, "entry")));
                    btn.interactable = true;
                }
                catch { }
                bool ignoreSet = false;
                try
                {
                    LayoutElement le = clone.GetComponent<LayoutElement>();
                    if (le == null) le = clone.AddComponent<LayoutElement>();
                    if (le != null) { le.ignoreLayout = true; ignoreSet = true; }
                }
                catch { }
                try { clone.transform.SetSiblingIndex(stats.GetSiblingIndex() + 1); } catch { }
                _entryStats = stats;
                _entry = clone;
                try { _entryRt = rt; } catch { }
                _entryFixUntil = m.Now + 3.0;
                _entryFollowAt = 0;
                _entryDiagFinal = false;
                PlaceEntryBeside();
                _entryActivateAt = m.Now + 0.05;
                m.Log("nui entry built scene=" + (TrySceneName(stats) ?? "?") + " icon=" + iconSwapped + " btn=" + (btn != null ? 1 : 0) + " tpl=" + (_tplGo != null ? 1 : 0) + " ignoreLayout=" + (ignoreSet ? 1 : 0));
                DiagnoseEntry(m, "built");
            }
            catch (Exception e) { LogOnce(m, "entryerr", "entry err " + e.GetType().Name + ": " + e.Message); }
        }

        private static Transform FindCanvasAncestor(Transform t)
        {
            Transform cur = t;
            for (int d = 0; cur != null && d < 12; d++)
            {
                try { var cv = UiKit.FindOn<Canvas>(cur.gameObject); if (cv != null) return cur; } catch { }
                try { cur = cur.parent; } catch { cur = null; }
            }
            return null;
        }

        /// <summary>Static solid-color rectangle parented directly to the panel (dividers etc., built once).</summary>
        private static void AddStaticRect(Transform parent, string name, float x, float top, float w, float h, Color col)
        {
            try
            {
                GameObject go = new GameObject(name);
                go.AddComponent<RectTransform>();
                go.transform.SetParent(parent, false);
                UiKit.RectTL(go, x, top, w, h);
                Image img = go.AddComponent<Image>();
                img.color = col; img.raycastTarget = false;
            }
            catch { }
        }

        /// <summary>Round dark icon button (native HUD style): T_WhiteCircle tinted dark + centered icon (e.g. T_CloseIcon).</summary>
        private static Button MakeRoundIconButton(Transform parent, string name, float x, float top, float size, Sprite icon, UnityAction act)
        {
            try
            {
                GameObject go = new GameObject(name);
                go.AddComponent<RectTransform>();
                go.transform.SetParent(parent, false);
                UiKit.RectTL(go, x, top, size, size);
                Image bg = go.AddComponent<Image>();
                if (UiKit.SpCircle != null) { bg.sprite = UiKit.SpCircle; bg.type = Image.Type.Simple; bg.preserveAspect = true; }
                bg.color = new Color(0.04f, 0.07f, 0.10f, 0.92f);
                bg.raycastTarget = true;
                Button b = go.AddComponent<Button>();
                b.targetGraphic = bg;
                b.transition = Selectable.Transition.ColorTint;
                try
                {
                    ColorBlock cb = b.colors;
                    cb.normalColor = Color.white;
                    cb.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
                    cb.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
                    cb.selectedColor = Color.white;
                    cb.disabledColor = new Color(0.6f, 0.6f, 0.6f, 0.6f);
                    cb.fadeDuration = 0.08f;
                    b.colors = cb;
                }
                catch { }
                if (act != null) { try { b.onClick.RemoveAllListeners(); b.onClick.AddListener(act); } catch { } }
                if (icon != null)
                {
                    GameObject ig = new GameObject(name + "_icon");
                    ig.AddComponent<RectTransform>();
                    ig.transform.SetParent(go.transform, false);
                    RectTransform irt = ig.GetComponent<RectTransform>();
                    irt.anchorMin = new Vector2(0.5f, 0.5f); irt.anchorMax = new Vector2(0.5f, 0.5f); irt.pivot = new Vector2(0.5f, 0.5f);
                    irt.anchoredPosition = Vector2.zero; irt.sizeDelta = new Vector2(size * 0.5f, size * 0.5f);
                    Image im = ig.AddComponent<Image>();
                    im.sprite = icon; im.type = Image.Type.Simple; im.preserveAspect = true;
                    im.color = new Color(0.95f, 0.97f, 1f, 0.95f); im.raycastTarget = false;
                }
                return b;
            }
            catch { return null; }
        }

        private static void BuildPanel(FriendRoomsMod m, Transform stats)
        {
            try
            {
                Transform canvas = FindCanvasAncestor(stats);
                if (canvas == null) { LogOnce(m, "nocanvas", "no canvas ancestor for panel"); return; }
                // Parent under UIPartsGroup (the HUD group the game hides on idle) so the window follows the HUD auto-hide like native menus
                Transform host = null;
                try { host = canvas.Find("UIPartsGroup"); } catch { }
                if (host == null) host = FindDeep(canvas, "UIPartsGroup");
                if (host == null) host = canvas;

                // drop refs from a previous panel (they belonged to the old scene's canvas and were destroyed with it)
                _addHost = null; _addField = null; _addFallback = null; _addFocusAt = 0; _addFocusTries = 0;

                GameObject panel = new GameObject(PanelName);
                RectTransform prt = panel.AddComponent<RectTransform>();
                panel.transform.SetParent(canvas, false);
                // center the window on screen (canvas center); height shrinks to content each Rebuild
                prt.anchorMin = new Vector2(0.5f, 0.5f);
                prt.anchorMax = new Vector2(0.5f, 0.5f);
                prt.pivot = new Vector2(0.5f, 0.5f);
                prt.anchoredPosition = new Vector2(0f, 0f);
                prt.sizeDelta = new Vector2(PanelW, PanelH);
                try { prt.SetAsLastSibling(); } catch { }

                Image bg = panel.AddComponent<Image>();
                if (UiKit.SpWindowBg != null)
                {
                    // native info-window background: dark rounded panel with the top title bar + star (BG_Animation, border 134/89/77/159, ppuMult 2)
                    bg.sprite = UiKit.SpWindowBg;
                    bg.type = Image.Type.Sliced;
                    bg.pixelsPerUnitMultiplier = 2f;
                    bg.color = Color.white;
                }
                else if (UiKit.SpBg != null)
                {
                    bg.sprite = UiKit.SpBg;
                    bg.type = Image.Type.Sliced;
                    bg.pixelsPerUnitMultiplier = 2f;
                    bg.color = Color.white;
                }
                else bg.color = new Color(0.05f, 0.085f, 0.12f, 0.97f);
                bg.raycastTarget = true;
                // normalize visual size to the own-room HUD scale (1080 reference) in case this canvas uses another scale factor;
                // the final localScale = corr * window-fit factor (see FitPanel)
                try
                {
                    _canvasRt = UiKit.FindOn<RectTransform>(canvas.gameObject);
                    if (_canvasRt == null) _canvasRt = UiKit.FindOn<RectTransform>(host.gameObject);
                    Canvas cv = UiKit.FindOn<Canvas>(canvas.gameObject);
                    float sfC = 1f;
                    if (cv != null) sfC = cv.scaleFactor;
                    float want = Screen.height / 1080f;
                    float corr = (sfC > 0.01f && want > 0.01f) ? (want / sfC) : 1f;
                    if (float.IsNaN(corr) || corr < 0.2f || corr > 5f) corr = 1f;
                    _baseCorr = corr;
                    prt.localScale = new Vector3(corr, corr, 1f);
                    m.Log("nui panel canvas=" + canvas.name + " scene=" + (canvas.gameObject.scene.name ?? "") + " scaleF=" + sfC.ToString("0.###", CultureInfo.InvariantCulture) +
                        " want=" + want.ToString("0.###", CultureInfo.InvariantCulture) + " corr=" + corr.ToString("0.###", CultureInfo.InvariantCulture));
                }
                catch { }
                _panelCg = panel.AddComponent<CanvasGroup>();
                _panelCg.alpha = 1f;
                _panelCg.interactable = true;
                _panelCg.blocksRaycasts = true;

                // extra darkness for the semi-transparent BG_Animation (alpha 204 over the bright un-blurred scene looked washed out).
                // Use a second sliced copy of the same sprite instead of a plain rectangle, so the rounded corners stay round
                // (a plain rect veil produced dark square corners outside the rounded window shape).
                GameObject dim = new GameObject("WindowDim");
                dim.AddComponent<RectTransform>();
                dim.transform.SetParent(panel.transform, false);
                RectTransform drt = dim.GetComponent<RectTransform>();
                drt.anchorMin = new Vector2(0f, 0f); drt.anchorMax = new Vector2(1f, 1f); drt.pivot = new Vector2(0.5f, 0.5f);
                drt.offsetMin = new Vector2(0f, 0f); drt.offsetMax = new Vector2(0f, 0f);
                Image dimImg = dim.AddComponent<Image>();
                if (UiKit.SpWindowBg != null)
                {
                    dimImg.sprite = UiKit.SpWindowBg;
                    dimImg.type = Image.Type.Sliced;
                    dimImg.pixelsPerUnitMultiplier = 2f;
                    dimImg.color = Color.white;
                }
                else dimImg.color = new Color(0.0f, 0.03f, 0.06f, 0.62f);
                dimImg.raycastTarget = false;

                // static hints / close icon (title "好友列表 (N)" is drawn dynamically in the header bar, aligned with the BG star)
                MakeRoundIconButton(panel.transform, "CloseBtn", PanelW - 60f, 18f, 30f, UiKit.SpCloseX, (UnityAction)(() => Close(FriendRoomsMod.I, "button")));
                TextMeshProUGUI cl;

                // ---- static dividers / add-friend row (fixed positions in the right column; dynamic Rebuild aligns to the same constants) ----
                // content top = panel y 82 (BG_Animation title-bar line sits at ref y 66; keep 16px below it)
                const float CT = 82f;
                Color sDim = new Color(0.78f, 0.84f, 0.90f, 1f);
                // vertical column divider: content x 652, y 4..714 → panel (36+652, 82+4, 1, 710)
                AddStaticRect(panel.transform, "ColDivider", 36f + 652f, CT + 4f, 1f, 710f, new Color(0.72f, 0.82f, 0.92f, 0.12f));

                // 添加好友 section: content y 176 → panel y CT+176; RX=676; label 0..60, field host +76 (12px gap from label), 230 wide; button +312
                UiKit.CloneLabel(_tplGo, panel.transform, "LblAdd", "添加好友", 36f + 676f, CT + 154f + 8f, 60f, 24f, 13f, sDim, TextAlignmentOptions.MidlineLeft);
                GameObject ah = new GameObject("AddFriendHost");
                _addHost = ah.AddComponent<RectTransform>();
                ah.transform.SetParent(panel.transform, false);
                UiKit.RectTL(ah, 36f + 676f + 76f, CT + 154f + 2f, 230f, 36f);
                // placeholder look until the native TMP input template is available (replaced by EnsureAddFriendField)
                GameObject fb = new GameObject("AddFallback");
                RectTransform frt = fb.AddComponent<RectTransform>();
                fb.transform.SetParent(ah.transform, false);
                frt.anchorMin = new Vector2(0f, 0f); frt.anchorMax = new Vector2(1f, 1f);
                frt.offsetMin = Vector2.zero; frt.offsetMax = Vector2.zero;
                Image fimg = fb.AddComponent<Image>();
                if (UiKit.SpPill != null)
                {
                    fimg.sprite = UiKit.SpPill; fimg.type = Image.Type.Sliced;
                    float sh = 168f; try { sh = fimg.sprite.rect.height; } catch { }
                    fimg.pixelsPerUnitMultiplier = (sh > 1f) ? (sh / 36f) : 1f;
                    fimg.color = new Color(0.80f, 0.86f, 0.94f, 1f);
                }
                else fimg.color = new Color(0.08f, 0.13f, 0.19f, 1f);
                fimg.raycastTarget = false;
                UiKit.CloneLabel(_tplGo, fb.transform, "AddFallbackPh", "输入对方配对码…", 10f, 7f, 220f, 22f, 14f, new Color(0.70f, 0.77f, 0.85f, 0.85f), TextAlignmentOptions.MidlineLeft);
                _addFallback = fb;

                UiKit.MakeButton(_tplGo, panel.transform, "BtnAdd", "添加", true, 36f + 676f + 312f, CT + 154f + 1f, 84f, 34f,
                    (UnityAction)(() => { try { m.SubmitAddFriendInput(NativeAddFieldText()); } catch { } }), out cl, 14f);

                // dynamic content root: left 36 / right 40 / top 82 (16px below the title-bar line) / bottom 80 (clear of the rounded bottom border)
                GameObject cgo = new GameObject("Content");
                RectTransform crt = cgo.AddComponent<RectTransform>();
                cgo.transform.SetParent(panel.transform, false);
                crt.anchorMin = new Vector2(0f, 0f);
                crt.anchorMax = new Vector2(1f, 1f);
                crt.pivot = new Vector2(0.5f, 0.5f);
                crt.offsetMin = new Vector2(36f, 80f);
                crt.offsetMax = new Vector2(-40f, -CT);
                _content = crt;

                _panelRt = prt;
                try { panel.SetActive(_open); } catch { }
                _panel = panel;
                _fitScale = -1f;
                FitPanel(m, true);
                _sig = "";
                LogOnce(m, "panel", "panel built bg=" + (UiKit.SpBg != null ? 1 : 0) + " tpl=" + (_tplGo != null ? 1 : 0));
            }
            catch (Exception e) { LogOnce(m, "panelerr", "panel err " + e.GetType().Name + ": " + e.Message); }
        }

        // ============================================================ dynamic content

        // ============================================================ avatars (peer avatar / game default avatar)

        private static readonly Dictionary<string, Sprite> _avSprites = new Dictionary<string, Sprite>();
        private static Sprite _myAvSprite;
        private static string _myAvKey = "";

        private static Sprite GetFriendAvatarSprite(FriendEntry f)
        {
            try
            {
                if (f == null) return null;
                var m = FriendRoomsMod.I;
                if (m == null || m.Profile == null) return null;
                string path = m.Profile.FriendAvatarPath(f.SteamId);
                long len = 0;
                try { var fi = new FileInfo(path); if (fi.Exists) len = fi.Length; } catch { }
                if (len <= 0) return null;
                string key = f.SteamId.ToString(CultureInfo.InvariantCulture) + "|" + (f.AvatarHash ?? "") + "|" + len;
                Sprite sp = null;
                if (_avSprites.TryGetValue(key, out sp) && UiKit.Alive(sp)) return sp;
                byte[] data = File.ReadAllBytes(path);
                sp = UiKit.SpriteFromBytes(data, "FR_av_" + f.SteamId.ToString(CultureInfo.InvariantCulture), true);
                if (sp != null)
                {
                    if (_avSprites.Count > 48) _avSprites.Clear();
                    _avSprites[key] = sp;
                    return sp;
                }
            }
            catch { }
            return null;
        }

        private static Sprite GetMyAvatarSprite(FriendRoomsMod m)
        {
            try
            {
                byte[] b = m.MyAvatarBytes;
                if (b == null || b.Length == 0) return null;
                string hash = "";
                try { hash = m.Profile != null ? (m.Profile.AvatarHash ?? "") : ""; } catch { }
                string key = hash + "|" + b.Length;
                if (_myAvSprite != null && UiKit.Alive(_myAvSprite) && _myAvKey == key) return _myAvSprite;
                _myAvSprite = UiKit.SpriteFromBytes(b, "FR_my_av", true);
                _myAvKey = key;
                return _myAvSprite;
            }
            catch { return null; }
        }

        private static string ClipText()
        {
            try { return GUIUtility.systemCopyBuffer ?? ""; } catch { return ""; }
        }

        // ============================================================ dynamic content

        private static TextMeshProUGUI AddLabel(string name, string text, float x, float top, float w, float h, float size, Color col, TextAlignmentOptions al, bool ell = false)
        {
            var tmp = UiKit.CloneLabel(_tplGo, _content, name, text, x, top, w, h, size, col, al, ell);
            if (tmp != null) _dyn.Add(tmp.gameObject);
            return tmp;
        }

        private static Button AddBtn(string name, string text, bool primary, float x, float top, float w, float h, UnityAction act, float fs = 0f)
        {
            TextMeshProUGUI lbl;
            var b = UiKit.MakeButton(_tplGo, _content, name, text, primary, x, top, w, h, act, out lbl, fs);
            if (b != null) _dyn.Add(b.gameObject);
            return b;
        }

        /// <summary>Plain solid-color rectangle (row background / divider line).</summary>
        private static void AddRect(string name, float x, float top, float w, float h, Color col)
        {
            try
            {
                GameObject go = new GameObject(name);
                go.AddComponent<RectTransform>();
                go.transform.SetParent(_content, false);
                UiKit.RectTL(go, x, top, w, h);
                Image img = go.AddComponent<Image>();
                img.color = col; img.raycastTarget = false;
                _dyn.Add(go);
            }
            catch { }
        }

        /// <summary>State line color: own room / editing = green, connected to a multi-room (public/private) = yellow, offline/home/other = default dim.</summary>
        private static Color FriendStateColor(FriendEntry f, Color dim)
        {
            try
            {
                if (f == null || !f.Online) return dim;
                string s = f.State != null ? (f.State.State ?? "") : "";
                if (s == "own_room" || s == "editing") return new Color(0.45f, 0.92f, 0.52f, 1f);           // 绿色：在自己的房间 / 正在编辑房间
                if (s == "in_room_public" || s == "in_room_private") return new Color(1.0f, 0.86f, 0.36f, 1f); // 黄色：联机中（公开房/私人房）
            }
            catch { }
            return dim;
        }

        /// <summary>Round avatar: native circular underlay (T_UserIcon_BG_Circle) + circle-masked picture on top.</summary>
        private static void AddAvatar(string name, Sprite sp, float x, float top, float size)
        {
            try
            {
                GameObject go = new GameObject(name);
                go.AddComponent<RectTransform>();
                go.transform.SetParent(_content, false);
                UiKit.RectTL(go, x, top, size, size);
                Image bg = go.AddComponent<Image>();
                if (UiKit.SpAvatarBg != null) { bg.sprite = UiKit.SpAvatarBg; bg.color = Color.white; }
                else bg.color = new Color(0.20f, 0.30f, 0.40f, 1f);
                bg.type = Image.Type.Simple; bg.preserveAspect = true; bg.raycastTarget = false;
                _dyn.Add(go);

                GameObject ig = new GameObject(name + "_img");
                ig.AddComponent<RectTransform>();
                ig.transform.SetParent(go.transform, false);
                RectTransform irt = ig.GetComponent<RectTransform>();
                irt.anchorMin = Vector2.zero; irt.anchorMax = Vector2.one; irt.pivot = new Vector2(0.5f, 0.5f);
                irt.offsetMin = new Vector2(0.5f, 0.5f); irt.offsetMax = new Vector2(-0.5f, -0.5f);
                Image img = ig.AddComponent<Image>();
                img.sprite = sp; img.type = Image.Type.Simple; img.preserveAspect = true; img.color = Color.white; img.raycastTarget = false;
            }
            catch { }
        }

        private static void AddDefaultAvatar(string name, float x, float top, float size)
        {
            try
            {
                GameObject go = new GameObject(name);
                go.AddComponent<RectTransform>();
                go.transform.SetParent(_content, false);
                UiKit.RectTL(go, x, top, size, size);
                Image bg = go.AddComponent<Image>();
                if (UiKit.SpAvatarBg != null) { bg.sprite = UiKit.SpAvatarBg; bg.color = Color.white; }
                else bg.color = new Color(0.20f, 0.30f, 0.40f, 1f);
                bg.type = Image.Type.Simple; bg.preserveAspect = true; bg.raycastTarget = false;
                _dyn.Add(go);
                if (UiKit.SpAvatarDummy != null)
                {
                    GameObject ig = new GameObject(name + "_d");
                    ig.AddComponent<RectTransform>();
                    ig.transform.SetParent(go.transform, false);
                    RectTransform irt = ig.GetComponent<RectTransform>();
                    irt.anchorMin = new Vector2(0.5f, 0.5f); irt.anchorMax = new Vector2(0.5f, 0.5f); irt.pivot = new Vector2(0.5f, 0.5f);
                    irt.anchoredPosition = new Vector2(0f, -size * 0.02f);
                    irt.sizeDelta = new Vector2(size * 0.74f, size * 0.74f);
                    Image di = ig.AddComponent<Image>();
                    di.sprite = UiKit.SpAvatarDummy; di.type = Image.Type.Simple; di.preserveAspect = true; di.color = Color.white; di.raycastTarget = false;
                }
            }
            catch { }
        }

        private static void AddFieldBg(string name, float x, float top, float w, float h)
        {
            try
            {
                GameObject fgo = new GameObject(name);
                fgo.AddComponent<RectTransform>();
                fgo.transform.SetParent(_content, false);
                UiKit.RectTL(fgo, x, top, w, h);
                Image fimg = fgo.AddComponent<Image>();
                if (UiKit.SpPill != null)
                {
                    fimg.sprite = UiKit.SpPill; fimg.type = Image.Type.Sliced;
                    float sh = 168f; try { sh = fimg.sprite.rect.height; } catch { }
                    fimg.pixelsPerUnitMultiplier = (sh > 1f) ? (sh / h) : 1f;
                    fimg.color = new Color(0.80f, 0.86f, 0.94f, 1f);
                }
                else fimg.color = new Color(0.08f, 0.13f, 0.19f, 1f);
                fimg.raycastTarget = false;
                _dyn.Add(fgo);
            }
            catch { }
        }

        private static string BuildSig(FriendRoomsMod m, bool withEditText = true)
        {
            var p = m.Profile;
            if (p == null) return "";
            var sb = new StringBuilder(640);
            sb.Append(m.RemarkEditId).Append('|').Append(withEditText ? (m.RemarkText ?? "") : "").Append('|').Append(m.FriendPage).Append('|');
            sb.Append(m.NameEditActive ? '1' : '0').Append('|').Append(withEditText ? (m.NameText ?? "") : "").Append('|');
            sb.Append(p.Settings.DisplayName ?? "").Append('|').Append(p.AvatarHash ?? "").Append('|').Append(m.HasCustomAvatar ? '1' : '0').Append('|');
            sb.Append(p.Settings.ShowPublicRoom ? '1' : '0').Append(p.Settings.ShowPrivateRoom ? '1' : '0').Append(p.Settings.AllowRequests ? '1' : '0').Append('|');
            try { sb.Append('L').Append(PresenceCollector.MyCurrentLobby()).Append('|'); } catch { }
            for (int i = 0; i < p.Incoming.Count; i++) { var x = p.Incoming[i]; sb.Append('i').Append(x.SteamId).Append(',').Append(x.Name ?? "").Append(';'); }
            for (int i = 0; i < p.Outgoing.Count; i++) { var x = p.Outgoing[i]; sb.Append('o').Append(x.SteamId).Append(',').Append(x.Status ?? "").Append(',').Append(x.Tries).Append(';'); }
            for (int i = 0; i < p.Friends.Count; i++)
            {
                var f = p.Friends[i];
                long avlen = 0;
                try { var fi = new FileInfo(p.FriendAvatarPath(f.SteamId)); if (fi.Exists) avlen = fi.Length; } catch { }
                sb.Append('f').Append(f.SteamId).Append(',').Append(f.Remark ?? "").Append(',').Append(f.DisplayName ?? "").Append(',').Append(f.AvatarName ?? "").Append(',').Append(f.Online ? '1' : '0')
                  .Append(',').Append(f.State != null ? f.State.Key() : "-").Append(',').Append(f.AvatarHash ?? "").Append(',').Append(avlen).Append(';');
            }
            sb.Append('b'); foreach (ulong b in p.Blocked) sb.Append(b).Append(';');
            sb.Append('e').Append(m.Events.Count);
            int evn = Math.Min(m.Events.Count, EventsMax);
            for (int i = m.Events.Count - evn; i < m.Events.Count; i++) if (i >= 0) sb.Append('|').Append(m.Events[i]);
            bool fb = !string.IsNullOrEmpty(m.Feedback) && m.Now < m.FeedbackUntil;
            sb.Append("|t").Append(fb ? '1' : '0').Append(fb ? m.Feedback : "");
            return sb.ToString();
        }

        private static string _editFbBase = "";

        private static void Refresh(FriendRoomsMod m, bool force)
        {
            if (m.Profile == null || _content == null) return;
            string sig = BuildSig(m);
            // while a native TMP_InputField is being edited, never rebuild the panel (would destroy the field / lose focus & IME composition)
            if (_nativeField != null && !force)
            {
                bool still = _nativeFieldForName ? m.NameEditActive : (m.RemarkEditId != 0);
                if (still)
                {
                    // Keep editing while only the text changes (or a toast merely expires). If a NEW toast appears, a button was
                    // clicked while editing (toggle / avatar reset / ...): leave edit mode and rebuild so the click visibly takes
                    // effect instead of looking frozen (the label/toast used to stay stale because Refresh was skipped).
                    bool fbNow = !string.IsNullOrEmpty(m.Feedback) && m.Now < m.FeedbackUntil;
                    if (!fbNow) return;
                    string fb = m.Feedback ?? "";
                    if (fb == _editFbBase) return;
                    m.NameEditActive = false; m.NameText = "";
                    m.RemarkEditId = 0; m.RemarkText = "";
                    try { m.Log("nui edit_interrupted fb=" + fb); } catch { }
                    sig = BuildSig(m);
                }
            }
            if (!force && sig == _sig) return;
            _sig = sig;
            bool fbc = !string.IsNullOrEmpty(m.Feedback) && m.Now < m.FeedbackUntil;
            _editFbBase = fbc ? (m.Feedback ?? "") : "";
            Rebuild(m);
        }

        private static void Rebuild(FriendRoomsMod m)
        {
            ReleaseNativeField();
            for (int i = 0; i < _dyn.Count; i++) { try { if (_dyn[i] != null) Object.Destroy(_dyn[i]); } catch { } }
            _dyn.Clear();
            if (_inputTpl == null && (m.NameEditActive || m.RemarkEditId != 0)) ScanInputTemplates(m, false);
            var p = m.Profile;
            if (p == null || _content == null) return;

            Color cWhite = new Color(0.96f, 0.97f, 0.99f, 1f);
            Color cDim = new Color(0.78f, 0.84f, 0.90f, 1f);
            Color cAccent = new Color(0.55f, 0.90f, 1.0f, 1f);
            Color cLine = new Color(0.72f, 0.82f, 0.92f, 0.12f);
            const float LW = 628f;               // left column width (content coords)
            const float RX = 676f, RW = 408f;    // right column x + width (content coords; content width 1084)

            // ================= left column: friends list (window title shows the count) =================
            TextMeshProUGUI ttl = AddLabel("Title", "好友列表 (" + p.Friends.Count + ")", 30f, -64f, 420f, 32f, 21f, cWhite, TextAlignmentOptions.MidlineLeft);
            try { if (ttl != null) ttl.fontStyle = FontStyles.Bold; } catch { }

            ulong myLobby = 0;
            try { myLobby = PresenceCollector.MyCurrentLobby(); } catch { }
            float y = 0f;
            if (p.Friends.Count == 0)
            {
                AddLabel("NoFriends", "还没有好友。在右侧输入对方的配对码后点「添加」，或把自己的配对码发给对方。", 0f, y + 2f, LW - 8f, 26f, 13f, cDim, TextAlignmentOptions.MidlineLeft, true);
                y += 32f;
            }
            else
            {
                int total = p.Friends.Count;
                int pages = (total + FriendsPerPage - 1) / FriendsPerPage;
                int page = m.FriendPage;
                if (page >= pages) { page = pages - 1; m.FriendPage = page; }
                if (page < 0) { page = 0; m.FriendPage = 0; }
                int start = page * FriendsPerPage;
                int end = Math.Min(total, start + FriendsPerPage);
                for (int i = start; i < end; i++)
                {
                    var f = p.Friends[i];
                    ulong id = f.SteamId;
                    // native room-player row look (badge removed per user request): dark row + round avatar + bold name + state + buttons + divider
                    AddRect("RowBg" + i, 0f, y, LW, 60f, new Color(0.02f, 0.05f, 0.08f, 0.45f));
                    Sprite av = GetFriendAvatarSprite(f);
                    if (av != null) AddAvatar("Av" + i, av, 6f, y + 6f, 48f);
                    else AddDefaultAvatar("Av" + i, 6f, y + 6f, 48f);
                    string nm = !string.IsNullOrEmpty(f.Remark) ? f.Remark : (!string.IsNullOrEmpty(f.DisplayName) ? f.DisplayName : (!string.IsNullOrEmpty(f.AvatarName) ? f.AvatarName : ("好友 #" + (i + 1))));
                    bool inPub = f.Online && f.State != null && f.State.State == "in_room_public" && f.State.Lobby != 0;
                    bool sameRoom = inPub && myLobby != 0 && myLobby == f.State.Lobby; // already in that room: no 加入 button
                    TextMeshProUGUI ntmp = AddLabel("Name" + i, nm, 68f, y + 6f, 292f, 26f, 17.5f, cWhite, TextAlignmentOptions.MidlineLeft, true);
                    try { if (ntmp != null) ntmp.fontStyle = FontStyles.Bold; } catch { }
                    AddLabel("State" + i, FriendRoomsMod.StateText(f), 68f, y + 32f, 292f, 18f, 11.5f, FriendStateColor(f, cDim), TextAlignmentOptions.MidlineLeft, true);
                    if (inPub && !sameRoom) AddBtn("Join" + i, "加入", true, 372f, y + 14f, 62f, 32f, (UnityAction)(() => m.JoinFriendRoom(id)));
                    AddBtn("Remark" + i, "备注", false, 442f, y + 14f, 58f, 32f, (UnityAction)(() => m.BeginEditRemark(f)));
                    AddBtn("Block" + i, "拉黑", false, 504f, y + 14f, 58f, 32f, (UnityAction)(() => m.BlockFriend(id)));
                    AddBtn("Del" + i, "删除", false, 566f, y + 14f, 58f, 32f, (UnityAction)(() => m.DeleteFriend(id)));
                    AddRect("RowLine" + i, 0f, y + 60f, LW, 1f, cLine);
                    y += 62f;
                }
                if (pages > 1)
                {
                    AddLabel("Pager", "第 " + (page + 1) + "/" + pages + " 页 · 共 " + total + " 位好友", 0f, y + 5f, 300f, 22f, 13f, cDim, TextAlignmentOptions.MidlineLeft);
                    if (page > 0) AddBtn("Prev", "上一页", false, 484f, y, 64f, 30f, (UnityAction)(() => { m.FriendPage = page - 1; }), 13f);
                    if (page < pages - 1) AddBtn("Next", "下一页", false, 554f, y, 64f, 30f, (UnityAction)(() => { m.FriendPage = page + 1; }), 13f);
                    y += 36f;
                }
                y += 4f;
            }

            // ---------------- remark edit row (left column, under the list) ----------------
            if (m.RemarkEditId != 0)
            {
                var ef = p.FindFriend(m.RemarkEditId);
                if (ef == null) { m.CancelRemark(); }
                else
                {
                    string who = !string.IsNullOrEmpty(ef.Remark) ? ef.Remark : (!string.IsNullOrEmpty(ef.DisplayName) ? ef.DisplayName : (!string.IsNullOrEmpty(ef.AvatarName) ? ef.AvatarName : "好友"));
                    if (who.Length > 5) who = who.Substring(0, 5) + "…";
                    AddLabel("RemarkWho", "备注 " + who, 0f, y + 6f, 94f, 24f, 13.5f, cWhite, TextAlignmentOptions.MidlineLeft, true);
                    if (_inputTpl != null)
                    {
                        AddNativeField(m, false, m.RemarkText, "输入备注…", 98f, y + 1f, 232f, 36f);
                    }
                    else
                    {
                        AddFieldBg("RemarkFieldBg", 98f, y + 2f, 230f, 32f);
                        string rtxt = string.IsNullOrEmpty(m.RemarkText) ? "输入备注名…" : m.RemarkText + "▌";
                        AddLabel("RemarkText", rtxt, 110f, y + 6f, 210f, 24f, 14f, string.IsNullOrEmpty(m.RemarkText) ? cDim : cWhite, TextAlignmentOptions.MidlineLeft, true);
                    }
                    AddBtn("RmkSave", "保存", true, 336f, y + 2f, 56f, 30f, (UnityAction)(() =>
                    {
                        string ft = NativeFieldText(); if (ft != null) m.RemarkText = ft;
                        m.SaveRemark();
                    }));
                    AddBtn("RmkClear", "清空", false, 396f, y + 2f, 56f, 30f, (UnityAction)(() => { m.RemarkText = ""; m.SaveRemark(); }));
                    AddBtn("RmkCancel", "取消", false, 456f, y + 2f, 56f, 30f, (UnityAction)(() => m.CancelRemark()));
                    y += 46f;
                }
            }

            // ================= right column: my profile / pairing code / add friend / settings / requests / events =================
            // name section (y 0..64)
            float yR = 0f;
            if (m.NameEditActive)
            {
                AddLabel("NameLbl", "名字", RX + 0f, yR + 6f, 44f, 24f, 13f, cDim, TextAlignmentOptions.MidlineLeft);
                if (_inputTpl != null)
                {
                    AddNativeField(m, true, m.NameText, "输入名字…", RX + 44f, yR + 1f, 188f, 36f);
                }
                else
                {
                    AddFieldBg("NameFieldBg", RX + 44f, yR + 2f, 186f, 32f);
                    string ntxt = string.IsNullOrEmpty(m.NameText) ? "输入名字…" : m.NameText + "▌";
                    AddLabel("NameText", ntxt, RX + 54f, yR + 6f, 170f, 24f, 14f, string.IsNullOrEmpty(m.NameText) ? cDim : cWhite, TextAlignmentOptions.MidlineLeft, true);
                }
                AddBtn("NameSave", "保存", true, RX + 238f, yR + 2f, 54f, 30f, (UnityAction)(() =>
                {
                    string ft = NativeFieldText(); if (ft != null) m.NameText = ft;
                    m.SaveName();
                }));
                AddBtn("NameClear", "清空", false, RX + 296f, yR + 2f, 54f, 30f, (UnityAction)(() => { m.NameText = ""; m.SaveName(); }));
                AddBtn("NameCancel", "取消", false, RX + 354f, yR + 2f, 54f, 30f, (UnityAction)(() => m.CancelNameEdit()));
            }
            else
            {
                AddLabel("NameLbl", "我的名字", RX + 0f, yR + 7f, 60f, 24f, 13f, cDim, TextAlignmentOptions.MidlineLeft);
                string dn = p.Settings.DisplayName ?? "";
                AddLabel("NameVal", string.IsNullOrEmpty(dn) ? "（未设置）" : dn, RX + 64f, yR + 5f, 166f, 26f, 15f, string.IsNullOrEmpty(dn) ? cDim : cWhite, TextAlignmentOptions.MidlineLeft, true);
                AddBtn("NameEdit", "改名", false, RX + 236f, yR + 2f, 56f, 32f, (UnityAction)(() => m.BeginEditName()));
                AddBtn("NameWipe", "清空", false, RX + 296f, yR + 2f, 56f, 32f, (UnityAction)(() =>
                {
                    p.Settings.DisplayName = ""; p.Save(); m.BroadcastState("name"); m.Toast("已清空名字");
                }));
            }

            // avatar section (fixed y = 68, unaffected by name edit row above)
            float yA = 46f;
            AddLabel("AvLbl", "我的头像", RX + 0f, yA + 9f, 58f, 24f, 13f, cDim, TextAlignmentOptions.MidlineLeft);
            Sprite myAv = GetMyAvatarSprite(m);
            if (myAv != null) AddAvatar("AvPreview", myAv, RX + 58f, yA + 3f, 40f);
            else AddDefaultAvatar("AvPreview", RX + 58f, yA + 3f, 40f);
            string avState = m.HasCustomAvatar ? "自定义头像" : ((p.AvatarHash ?? "").Length > 0 ? "游戏头像" : "未设置");
            AddLabel("AvVal", avState, RX + 102f, yA + 11f, 66f, 22f, 11.5f, cWhite, TextAlignmentOptions.MidlineLeft, true);
            AddBtn("AvSet", "设置头像（选择图片）", false, RX + 168f, yA + 5f, 126f, 32f, (UnityAction)(() => m.PickAvatarFile()), 11.5f);
            AddBtn("AvDefault", "恢复游戏头像", false, RX + 300f, yA + 5f, 104f, 32f, (UnityAction)(() => m.ClearCustomAvatar()), 11.5f);

            AddRect("RDiv1", RX, 96f, RW, 1f, cLine);

            // pairing code (fixed y = 130..166)
            AddLabel("LblCode", "我的配对码", RX + 0f, 115f, 68f, 24f, 13f, cDim, TextAlignmentOptions.MidlineLeft);
            AddLabel("CodeVal", PairCode.Encode(m.Me), RX + 68f, 110f, 214f, 32f, 16.5f, cAccent, TextAlignmentOptions.MidlineLeft);
            AddBtn("BtnCopy", "复制配对码", false, RX + 286f, 110f, 104f, 32f, (UnityAction)(() =>
            {
                try { GUIUtility.systemCopyBuffer = PairCode.Encode(m.Me); } catch { }
                m.Toast("配对码已复制到剪贴板");
            }), 12.5f);

            // [ 添加好友 label / native input (_addHost) / 添加 button ] are static at y = 176..212 (see BuildPanel / EnsureAddFriendField)
            AddRect("RDiv2", RX, 206f, RW, 1f, cLine);

            // settings toggles (fixed y = 240..314)
            var cfg = p.Settings;
            AddBtn("SetPub", "好友可见公开房: " + (cfg.ShowPublicRoom ? "开" : "关"), false, RX + 0f, 218f, 199f, 34f, (UnityAction)(() =>
            {
                cfg.ShowPublicRoom = !cfg.ShowPublicRoom; p.Save(); m.Toast("公开房可见: " + (cfg.ShowPublicRoom ? "开" : "关"));
            }), 12.5f);
            AddBtn("SetPrv", "显示在私人房间: " + (cfg.ShowPrivateRoom ? "开" : "关"), false, RX + 205f, 218f, 199f, 34f, (UnityAction)(() =>
            {
                cfg.ShowPrivateRoom = !cfg.ShowPrivateRoom; p.Save(); m.Toast("私人房显示: " + (cfg.ShowPrivateRoom ? "开" : "关"));
            }), 12.5f);
            AddBtn("SetReq", "接收好友请求: " + (cfg.AllowRequests ? "开" : "关"), false, RX + 0f, 258f, 199f, 34f, (UnityAction)(() =>
            {
                cfg.AllowRequests = !cfg.AllowRequests; p.Save(); m.Toast("接收好友请求: " + (cfg.AllowRequests ? "开" : "关"));
            }), 12.5f);

            // requests / blocked / recent events (flow down from yR = 304)
            yR = 304f;
            if (p.Incoming.Count > 0)
            {
                AddLabel("LblIn", "好友请求 (" + p.Incoming.Count + ")", RX, yR, RW, 24f, 15f, cWhite, TextAlignmentOptions.MidlineLeft);
                yR += 26f;
                int n = Math.Min(p.Incoming.Count, IncomingMax);
                for (int i = 0; i < n; i++)
                {
                    var inc = p.Incoming[i];
                    ulong id = inc.SteamId;
                    string nm = string.IsNullOrEmpty(inc.Name) ? "新的好友请求" : ("新的好友请求 · " + inc.Name);
                    AddLabel("InName" + i, nm, RX, yR + 3f, 228f, 24f, 13f, cWhite, TextAlignmentOptions.MidlineLeft, true);
                    AddBtn("InAccept" + i, "同意", true, RX + 232f, yR, 52f, 30f, (UnityAction)(() => m.AcceptIncoming(id)), 12.5f);
                    AddBtn("InReject" + i, "拒绝", false, RX + 288f, yR, 52f, 30f, (UnityAction)(() => m.RejectIncoming(id)), 12.5f);
                    AddBtn("InBlock" + i, "拉黑", false, RX + 344f, yR, 52f, 30f, (UnityAction)(() => m.BlockIncoming(id)), 12.5f);
                    yR += 32f;
                }
                if (p.Incoming.Count > n) { AddLabel("InMore", "… 还有 " + (p.Incoming.Count - n) + " 条待处理请求", RX, yR, RW, 20f, 12f, cDim, TextAlignmentOptions.MidlineLeft); yR += 20f; }
                yR += 6f;
            }
            if (p.Outgoing.Count > 0)
            {
                AddLabel("LblOut", "已发出的请求 (" + p.Outgoing.Count + ")", RX, yR, RW, 24f, 15f, cWhite, TextAlignmentOptions.MidlineLeft);
                yR += 26f;
                int n = Math.Min(p.Outgoing.Count, OutgoingMax);
                for (int i = 0; i < n; i++)
                {
                    var o = p.Outgoing[i];
                    ulong id = o.SteamId; string onm = o.Name ?? "";
                    string stx = o.Status == "pending" ? ("等待对方同意（第 " + o.Tries + " 次）") : (o.Status == "rejected" ? "对方已拒绝" : "无响应");
                    AddLabel("OutName" + i, "好友请求 · " + stx, RX, yR + 4f, 320f, 22f, 12.5f, cDim, TextAlignmentOptions.MidlineLeft, true);
                    if (o.Status != "pending")
                        AddBtn("OutRetry" + i, "重试", false, RX + 330f, yR, 54f, 30f, (UnityAction)(() => m.AddFriendBySteamId(id, onm)), 12.5f);
                    yR += 32f;
                }
                if (p.Outgoing.Count > n) { AddLabel("OutMore", "… 还有 " + (p.Outgoing.Count - n) + " 条", RX, yR, RW, 20f, 12f, cDim, TextAlignmentOptions.MidlineLeft); yR += 20f; }
                yR += 6f;
            }
            if (p.Blocked.Count > 0)
            {
                AddLabel("LblBlocked", "已拉黑 (" + p.Blocked.Count + ")", RX, yR, RW, 24f, 15f, cWhite, TextAlignmentOptions.MidlineLeft);
                yR += 26f;
                int n = 0; int bk = 0;
                foreach (ulong bid in p.Blocked)
                {
                    if (n >= BlockedMax) break;
                    ulong id = bid; bk++;
                    AddLabel("Blk" + n, "已拉黑 #" + bk, RX, yR + 4f, 320f, 22f, 13f, cDim, TextAlignmentOptions.MidlineLeft, true);
                    AddBtn("Unblk" + n, "解除", false, RX + 330f, yR, 54f, 30f, (UnityAction)(() => m.Unblock(id)), 12.5f);
                    yR += 32f; n++;
                }
                if (p.Blocked.Count > n) { AddLabel("BlkMore", "… 还有 " + (p.Blocked.Count - n) + " 个", RX, yR, RW, 20f, 12f, cDim, TextAlignmentOptions.MidlineLeft); yR += 20f; }
                yR += 6f;
            }
            AddLabel("LblEv", "最近事件", RX, yR, 120f, 20f, 12f, cDim, TextAlignmentOptions.MidlineLeft);
            yR += 20f;
            int evn = Math.Min(m.Events.Count, EventsMax);
            for (int i = m.Events.Count - evn; i < m.Events.Count; i++)
            {
                if (i < 0) continue;
                AddLabel("Ev" + i, m.Events[i], RX, yR, RW, 18f, 11.5f, cDim, TextAlignmentOptions.MidlineLeft, true);
                yR += 18f;
            }
            if (!string.IsNullOrEmpty(m.Feedback) && m.Now < m.FeedbackUntil)
            {
                AddLabel("Toast", "• " + m.Feedback, RX, yR + 4f, RW, 24f, 13.5f, cAccent, TextAlignmentOptions.MidlineLeft, true);
                yR += 28f;
            }
        }

        // ============================================================ text keys (no IMGUI): remark editor / name editor

        private static void HandleKeys(FriendRoomsMod m)
        {
            bool nameMode = m.NameEditActive;
            bool rmkMode = !nameMode && m.RemarkEditId != 0;
            if (!nameMode && !rmkMode) return;
            Keyboard kb = null;
            try { kb = Keyboard.current; } catch { }
            if (kb == null) return;
            if (_nativeField != null)
            {
                // the game's native TMP_InputField handles typing / IME / backspace / Enter itself; we only add Esc = cancel
                if (kb.escapeKey.wasPressedThisFrame) { if (nameMode) m.CancelNameEdit(); else m.CancelRemark(); }
                return;
            }
            if (kb.escapeKey.wasPressedThisFrame) { if (nameMode) m.CancelNameEdit(); else m.CancelRemark(); return; }
            if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame) { if (nameMode) m.SaveName(); else m.SaveRemark(); return; }
            if (kb.backspaceKey.wasPressedThisFrame) { if (nameMode) m.NameBackspace(); else m.RemarkBackspace(); return; }
            bool ctrl = false;
            try { ctrl = kb.ctrlKey.isPressed || kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed; } catch { }
            if (ctrl)
            {
                if (kb.vKey.wasPressedThisFrame)
                {
                    string cb = ClipText();
                    if (!string.IsNullOrEmpty(cb)) { if (nameMode) m.AppendName(cb); else m.AppendRemark(cb, false); }
                }
                return;
            }
            // printable characters (incl. Chinese via IME) come from Input System onTextInput / onIMECompositionChange;
            // only fall back to reading key presses when the Input System text feed is not delivering anything
            if (m.TextInputAlive) return;
            bool shift = false, alt = false;
            try { shift = kb.shiftKey.isPressed; alt = kb.altKey.isPressed; } catch { }
            if (alt) return;
            char ch = ReadCharKey(kb, shift);
            if (ch == '\0') return;
            if (nameMode) m.AppendName(ch.ToString()); else m.AppendRemark(ch.ToString(), false);
        }

        private static char ReadCharKey(Keyboard kb, bool shift)
        {
            char ch = '\0';
            try
            {
                if (kb.spaceKey.wasPressedThisFrame) ch = ' ';
                else if (kb.minusKey.wasPressedThisFrame) ch = shift ? '_' : '-';
                else if (kb.periodKey.wasPressedThisFrame) ch = shift ? '>' : '.';
                else if (kb.digit0Key.wasPressedThisFrame || kb.numpad0Key.wasPressedThisFrame) ch = '0';
                else if (kb.digit1Key.wasPressedThisFrame || kb.numpad1Key.wasPressedThisFrame) ch = '1';
                else if (kb.digit2Key.wasPressedThisFrame || kb.numpad2Key.wasPressedThisFrame) ch = '2';
                else if (kb.digit3Key.wasPressedThisFrame || kb.numpad3Key.wasPressedThisFrame) ch = '3';
                else if (kb.digit4Key.wasPressedThisFrame || kb.numpad4Key.wasPressedThisFrame) ch = '4';
                else if (kb.digit5Key.wasPressedThisFrame || kb.numpad5Key.wasPressedThisFrame) ch = '5';
                else if (kb.digit6Key.wasPressedThisFrame || kb.numpad6Key.wasPressedThisFrame) ch = '6';
                else if (kb.digit7Key.wasPressedThisFrame || kb.numpad7Key.wasPressedThisFrame) ch = '7';
                else if (kb.digit8Key.wasPressedThisFrame || kb.numpad8Key.wasPressedThisFrame) ch = '8';
                else if (kb.digit9Key.wasPressedThisFrame || kb.numpad9Key.wasPressedThisFrame) ch = '9';
                else if (kb.aKey.wasPressedThisFrame) ch = 'a';
                else if (kb.bKey.wasPressedThisFrame) ch = 'b';
                else if (kb.cKey.wasPressedThisFrame) ch = 'c';
                else if (kb.dKey.wasPressedThisFrame) ch = 'd';
                else if (kb.eKey.wasPressedThisFrame) ch = 'e';
                else if (kb.fKey.wasPressedThisFrame) ch = 'f';
                else if (kb.gKey.wasPressedThisFrame) ch = 'g';
                else if (kb.hKey.wasPressedThisFrame) ch = 'h';
                else if (kb.iKey.wasPressedThisFrame) ch = 'i';
                else if (kb.jKey.wasPressedThisFrame) ch = 'j';
                else if (kb.kKey.wasPressedThisFrame) ch = 'k';
                else if (kb.lKey.wasPressedThisFrame) ch = 'l';
                else if (kb.mKey.wasPressedThisFrame) ch = 'm';
                else if (kb.nKey.wasPressedThisFrame) ch = 'n';
                else if (kb.oKey.wasPressedThisFrame) ch = 'o';
                else if (kb.pKey.wasPressedThisFrame) ch = 'p';
                else if (kb.qKey.wasPressedThisFrame) ch = 'q';
                else if (kb.rKey.wasPressedThisFrame) ch = 'r';
                else if (kb.sKey.wasPressedThisFrame) ch = 's';
                else if (kb.tKey.wasPressedThisFrame) ch = 't';
                else if (kb.uKey.wasPressedThisFrame) ch = 'u';
                else if (kb.vKey.wasPressedThisFrame) ch = 'v';
                else if (kb.wKey.wasPressedThisFrame) ch = 'w';
                else if (kb.xKey.wasPressedThisFrame) ch = 'x';
                else if (kb.yKey.wasPressedThisFrame) ch = 'y';
                else if (kb.zKey.wasPressedThisFrame) ch = 'z';
            }
            catch { }
            if (shift && ch >= 'a' && ch <= 'z') ch = (char)(ch - 32);
            return ch;
        }
    }
}
