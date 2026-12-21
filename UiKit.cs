using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace FriendRooms
{
    /// <summary>Native uGUI building helpers (ported from RoomPreviewV2 native UI patterns, 4.1.2 proven).</summary>
    internal static class UiKit
    {
        public static Sprite SpBg;        // ShapeEditorBG (border 64) - dark rounded panel background
        public static Sprite SpWindowBg;  // BG_Animation (border 134/89/77/159) - native info-window background w/ title bar + star
        public static Sprite SpPrimary;   // T_Button_Primary (border 80,0,80,0) - white pill button, dark text
        public static Sprite SpSecondary; // T_Button_Secondary (border 80,0,80,0) - dark pill button, white text
        public static Sprite SpPill;      // T_AmbientMenu_Outside_3Button (border 80,0,80,0) - dark pill bar
        public static Sprite SpUsers;     // T_Icon_OtherUsersAvatar (multi-user icon for HUD entry)
        public static Sprite SpCloseX;    // T_CloseIcon
        public static Sprite SpCircle;    // T_WhiteCircle (white disc, tinted for round icon buttons)
        public static Sprite SpWhitePill; // generated plain white 9-slice pill (primary button, NO star caps)
        public static Sprite SpAvatarBg;  // T_UserIcon_BG_Circle (game default avatar circle)
        public static Sprite SpAvatarDummy; // T_UserIcon_Dummy (game default avatar silhouette)

        private static TMP_FontAsset _fontAsset;
        private static bool _warmed, _fontScanned;

        // ------------------------------------------------------------ embedded sprites
        private static byte[] EmbeddedBytes(string res)
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream st = asm.GetManifestResourceStream(res))
                {
                    if (st == null) return null;
                    byte[] bytes = new byte[st.Length];
                    int read = 0;
                    while (read < bytes.Length)
                    {
                        int n = st.Read(bytes, read, bytes.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    return bytes;
                }
            }
            catch { return null; }
        }

        public static Sprite EmbeddedSprite(string res, Vector4 border)
        {
            try
            {
                byte[] bytes = EmbeddedBytes(res);
                if (bytes == null || bytes.Length == 0) return null;
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, bytes)) return null;
                tex.name = res;
                tex.hideFlags = HideFlags.HideAndDontSave;
                Sprite sp = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
                if (sp != null) sp.hideFlags = HideFlags.HideAndDontSave;
                return sp;
            }
            catch { return null; }
        }

        public static bool Alive(UnityEngine.Object o)
        {
            try { return o != null; } catch { return false; }
        }

        public static void EnsureSprites()
        {
            bool any = false;
            if (!Alive(SpBg)) { SpBg = EmbeddedSprite("FriendRooms.Assets.ShapeEditorBG.png", new Vector4(64f, 64f, 64f, 64f)); any = true; }
            if (!Alive(SpWindowBg)) { SpWindowBg = EmbeddedSprite("FriendRooms.Assets.BG_Animation.png", new Vector4(134f, 89f, 77f, 159f)); any = true; }
            if (!Alive(SpPrimary)) { SpPrimary = EmbeddedSprite("FriendRooms.Assets.T_Button_Primary.png", new Vector4(80f, 0f, 80f, 0f)); any = true; }
            if (!Alive(SpSecondary)) { SpSecondary = EmbeddedSprite("FriendRooms.Assets.T_Button_Secondary.png", new Vector4(80f, 0f, 80f, 0f)); any = true; }
            if (!Alive(SpPill)) { SpPill = EmbeddedSprite("FriendRooms.Assets.T_AmbientMenu_Outside_3Button.png", new Vector4(80f, 0f, 80f, 0f)); any = true; }
            if (!Alive(SpUsers)) { SpUsers = EmbeddedSprite("FriendRooms.Assets.T_Icon_OtherUsersAvatar.png", Vector4.zero); any = true; }
            if (!Alive(SpCloseX)) { SpCloseX = EmbeddedSprite("FriendRooms.Assets.T_CloseIcon.png", Vector4.zero); any = true; }
            if (!Alive(SpCircle))
            {
                SpCircle = EmbeddedSprite("FriendRooms.Assets.T_WhiteCircle.png", Vector4.zero);
                // d0.7.10: fallback to a generated white disc if the embedded PNG fails to decode (game update)
                if (!Alive(SpCircle)) SpCircle = MakeWhiteCircle();
                any = true;
            }
            if (!Alive(SpWhitePill)) { SpWhitePill = MakeWhitePill(); any = true; }
            if (!Alive(SpAvatarBg)) { SpAvatarBg = EmbeddedSprite("FriendRooms.Assets.T_UserIcon_BG_Circle.png", Vector4.zero); any = true; }
            if (!Alive(SpAvatarDummy)) { SpAvatarDummy = EmbeddedSprite("FriendRooms.Assets.T_UserIcon_Dummy.png", Vector4.zero); any = true; }
            if (any)
            {
                try
                {
                    FriendRoomsMod.I.Log("nui sprites(reload) bg=" + (SpBg != null ? 1 : 0) + " pri=" + (SpPrimary != null ? 1 : 0) +
                        " sec=" + (SpSecondary != null ? 1 : 0) + " pill=" + (SpPill != null ? 1 : 0) +
                        " users=" + (SpUsers != null ? 1 : 0) + " close=" + (SpCloseX != null ? 1 : 0) + " circle=" + (SpCircle != null ? 1 : 0));
                }
                catch { }
            }
        }

        /// <summary>Generated white disc (64x64 RGBA, 4x4 supersampled) - fallback for T_WhiteCircle (tinted dark for HUD round buttons).</summary>
        private static Sprite MakeWhiteCircle()
        {
            try
            {
                const int W = 64, H = 64; const float R = 32f;
                Texture2D tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
                Color32[] px = new Color32[W * H];
                for (int y = 0; y < H; y++)
                {
                    for (int x = 0; x < W; x++)
                    {
                        int cov = 0;
                        for (int sy = 0; sy < 4; sy++)
                        {
                            for (int sx = 0; sx < 4; sx++)
                            {
                                float fx = x + (sx + 0.5f) / 4f - R;
                                float fy = y + (sy + 0.5f) / 4f - R;
                                if (fx * fx + fy * fy <= (R - 0.6f) * (R - 0.6f)) cov++;
                            }
                        }
                        byte a = (byte)(cov * 255 / 16);
                        px[y * W + x] = new Color32(255, 255, 255, a);
                    }
                }
                tex.SetPixels32(px);
                tex.Apply(false, false);
                tex.name = "FR_WhiteCircle";
                tex.hideFlags = HideFlags.HideAndDontSave;
                Sprite sp = Sprite.Create(tex, new Rect(0f, 0f, W, H), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, Vector4.zero);
                if (sp != null) sp.hideFlags = HideFlags.HideAndDontSave;
                return sp;
            }
            catch { return null; }
        }

        /// <summary>Plain white rounded pill (96x48, 9-slice border 24/0/24/0) — primary buttons without the star end-caps.</summary>
        private static Sprite MakeWhitePill()
        {
            try
            {
                const int W = 96, H = 48; const float R = 24f;
                Texture2D tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
                Color32[] px = new Color32[W * H];
                for (int y = 0; y < H; y++)
                {
                    for (int x = 0; x < W; x++)
                    {
                        // signed distance to the stadium (pill) shape; 4x4 supersampled coverage for smooth edges
                        int cov = 0;
                        for (int sy = 0; sy < 4; sy++)
                        {
                            for (int sx = 0; sx < 4; sx++)
                            {
                                float fx = x + (sx + 0.5f) / 4f;
                                float fy = y + (sy + 0.5f) / 4f;
                                float cx = Mathf.Clamp(fx, R, W - R);
                                float cy = H * 0.5f;
                                float dx = fx - cx, dy = fy - cy;
                                if (dx * dx + dy * dy <= (R - 0.4f) * (R - 0.4f)) cov++;
                            }
                        }
                        byte a = (byte)(cov * 255 / 16);
                        px[y * W + x] = new Color32(255, 255, 255, a);
                    }
                }
                tex.SetPixels32(px);
                tex.Apply(false, false);
                tex.name = "FR_WhitePill";
                tex.hideFlags = HideFlags.HideAndDontSave;
                Sprite sp = Sprite.Create(tex, new Rect(0f, 0f, W, H), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(24f, 0f, 24f, 0f));
                if (sp != null) sp.hideFlags = HideFlags.HideAndDontSave;
                return sp;
            }
            catch { return null; }
        }

        /// <summary>Create a runtime Sprite from encoded image bytes (PNG/JPG). round=true cuts it into a circle (alpha mask).</summary>
        public static Sprite SpriteFromBytes(byte[] data, string name, bool round = false)
        {
            Texture2D src = null; Texture2D tex = null;
            try
            {
                if (data == null || data.Length == 0) return null;
                src = MyAvatar.LoadTexture(data, name);
                if (src == null) return null;
                int sw = src.width, sh = src.height;
                Color32[] sp = src.GetPixels32();
                if (sp == null || sw <= 0 || sh <= 0 || sp.Length < sw * sh) return null;
                // center-crop a square so non-square pictures are not stretched
                int outSize = Math.Min(sw, sh);
                Color32[] px = sp;
                if (sw != sh)
                {
                    int ox = (sw - outSize) / 2, oy = (sh - outSize) / 2;
                    px = new Color32[outSize * outSize];
                    for (int y = 0; y < outSize; y++) Array.Copy(sp, (oy + y) * sw + ox, px, y * outSize, outSize);
                }
                if (round)
                {
                    int w = outSize, h = outSize;
                    float cx = (w - 1) * 0.5f, cy = (h - 1) * 0.5f;
                    float rad = Mathf.Min(w, h) * 0.5f - 0.5f;
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = 0; x < w; x++)
                        {
                            int cov = 0;
                            for (int sy = 0; sy < 2; sy++)
                            {
                                for (int sx = 0; sx < 2; sx++)
                                {
                                    float dx = x + (sx + 0.5f) * 0.5f - cx;
                                    float dy = y + (sy + 0.5f) * 0.5f - cy;
                                    if (dx * dx + dy * dy <= rad * rad) cov++;
                                }
                            }
                            int idx = y * w + x;
                            Color32 c = px[idx];
                            c.a = (byte)((c.a * cov) / 4);
                            px[idx] = c;
                        }
                    }
                }
                // ImageConversion.LoadImage turns JPEGs into RGB24 (no alpha channel). Writing alpha into that texture silently
                // dropped the circle mask (avatars rendered square). Always copy the pixels into a fresh RGBA32 texture.
                tex = new Texture2D(outSize, outSize, TextureFormat.RGBA32, false);
                tex.SetPixels32(px);
                tex.Apply(false, false);
                try { tex.wrapMode = TextureWrapMode.Clamp; } catch { }
                try { tex.filterMode = FilterMode.Bilinear; } catch { }
                tex.hideFlags = HideFlags.HideAndDontSave;
                Sprite spOut = Sprite.Create(tex, new Rect(0f, 0f, outSize, outSize), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, Vector4.zero);
                if (spOut != null) { try { spOut.name = name ?? ""; } catch { } spOut.hideFlags = HideFlags.HideAndDontSave; }
                tex = null; // owned by the sprite now
                return spOut;
            }
            catch { return null; }
            finally
            {
                if (src != null) { try { Object.Destroy(src); } catch { } }
                if (tex != null) { try { Object.Destroy(tex); } catch { } }
            }
        }

        // ------------------------------------------------------------ warm-up / font
        public static void WarmTypes()
        {
            if (_warmed) return;
            _warmed = true;
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(TextMeshProUGUI))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(TMP_FontAsset))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(UnityEngine.UI.Image))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(UnityEngine.UI.Button))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(Canvas))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(CanvasGroup))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(RectTransform))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(VerticalLayoutGroup))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(HorizontalLayoutGroup))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(LayoutElement))); } catch { }
            try { Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(ContentSizeFitter))); } catch { }
        }

        public static void SetFontSource(TMP_FontAsset f)
        {
            try
            {
                if (_fontAsset != null && !Alive(_fontAsset)) _fontAsset = null;
                if (f != null && Alive(f) && _fontAsset == null) _fontAsset = f;
            }
            catch { }
        }

        // Robust component lookup: FindObjectsOfTypeAll(type) + gameObject pointer match, GetComponent<T>() fallback
        // (GetComponent can return null before the IL2CPP class is pre-warmed on some machines).
        public static T FindOn<T>(GameObject go) where T : Component
        {
            if (go == null) return null;
            try
            {
                var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(T)));
                if (arr != null)
                {
                    IntPtr want = go.Pointer;
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var o = arr[i];
                        if (o == null) continue;
                        T c = null;
                        try { c = o.TryCast<T>(); } catch { }
                        if (c == null) continue;
                        IntPtr gp = IntPtr.Zero;
                        try { gp = c.gameObject.Pointer; } catch { }
                        if (gp == want) return c;
                    }
                }
            }
            catch { }
            try { return go.GetComponent<T>(); } catch { return null; }
        }

        public static void EnsureFont(TextMeshProUGUI tmp)
        {
            if (tmp == null) return;
            WarmTypes();
            try
            {
                if (_fontAsset != null && !Alive(_fontAsset)) { _fontAsset = null; _fontScanned = false; }
                if (tmp.font != null && Alive(tmp.font))
                {
                    if (_fontAsset == null) _fontAsset = tmp.font;
                    return;
                }
                if (_fontAsset == null && !_fontScanned)
                {
                    _fontScanned = true;
                    TextMeshProUGUI[] arr = null;
                    try { arr = Resources.FindObjectsOfTypeAll<TextMeshProUGUI>(); } catch { }
                    for (int i = 0; arr != null && i < arr.Length; i++)
                    {
                        var t = arr[i];
                        if (t == null) continue;
                        try { if (t.font != null && Alive(t.font)) { _fontAsset = t.font; break; } } catch { }
                    }
                }
                if (_fontAsset != null && Alive(_fontAsset)) tmp.font = _fontAsset;
            }
            catch { }
        }

        // ------------------------------------------------------------ cloning / stripping
        public static GameObject CloneInactive(Transform tpl, Transform parent, string name)
        {
            if (tpl == null || parent == null) return null;
            bool active = false;
            try { active = tpl.gameObject.activeSelf; } catch { }
            try { if (active) tpl.gameObject.SetActive(false); } catch { }
            GameObject go = null;
            try { go = Object.Instantiate(tpl.gameObject, parent, false) as GameObject; }
            finally { if (active) { try { tpl.gameObject.SetActive(true); } catch { } } }
            if (go != null)
            {
                go.name = name;
                try { go.SetActive(false); } catch { }
            }
            return go;
        }

        // True only for plain UI widgets we must keep (Image/Button/TMP/Text/layouts...).
        public static bool IsUiBehaviour(MonoBehaviour mb)
        {
            if (mb == null) return true;
            try
            {
                if (mb is Image || mb is RawImage || mb is Button || mb is Toggle || mb is Slider || mb is ScrollRect
                    || mb is Text || mb is InputField || mb is Mask || mb is RectMask2D || mb is LayoutElement
                    || mb is HorizontalLayoutGroup || mb is VerticalLayoutGroup || mb is GridLayoutGroup
                    || mb is ContentSizeFitter || mb is AspectRatioFitter) return true;
                if (mb is TextMeshProUGUI || mb is TMP_InputField) return true;
            }
            catch { }
            try
            {
                if (mb.TryCast<Image>() != null || mb.TryCast<Button>() != null || mb.TryCast<Text>() != null
                    || mb.TryCast<InputField>() != null || mb.TryCast<TextMeshProUGUI>() != null
                    || mb.TryCast<TMP_InputField>() != null) return true;
                if (mb.TryCast<RawImage>() != null || mb.TryCast<Toggle>() != null || mb.TryCast<Slider>() != null
                    || mb.TryCast<ScrollRect>() != null || mb.TryCast<Mask>() != null || mb.TryCast<RectMask2D>() != null
                    || mb.TryCast<LayoutElement>() != null || mb.TryCast<HorizontalLayoutGroup>() != null
                    || mb.TryCast<VerticalLayoutGroup>() != null || mb.TryCast<GridLayoutGroup>() != null
                    || mb.TryCast<ContentSizeFitter>() != null || mb.TryCast<AspectRatioFitter>() != null) return true;
            }
            catch { }
            string fn = "";
            try { fn = mb.GetType().FullName ?? ""; } catch { }
            if (fn.StartsWith("UnityEngine.UI.", StringComparison.Ordinal)
                || fn.StartsWith("Il2CppTMPro.", StringComparison.Ordinal)
                || fn.StartsWith("TMPro.", StringComparison.Ordinal)) return true;
            // il2cpp class namespace fallback (interop wrappers sometimes report a base type via GetType())
            try
            {
                IntPtr ptr = mb.Pointer;
                IntPtr klass = IL2CPP.il2cpp_object_get_class(ptr);
                IntPtr nsp = IL2CPP.il2cpp_class_get_namespace(klass);
                string ns = Marshal.PtrToStringAnsi(nsp) ?? "";
                if (ns == "UnityEngine.UI" || ns == "TMPro") return true;
            }
            catch { }
            return false;
        }

        public static int StripLogic(GameObject go)
        {
            if (go == null) return 0;
            int n = 0;
            MonoBehaviour[] mbs = null;
            try { mbs = go.GetComponentsInChildren<MonoBehaviour>(true); } catch { }
            if (mbs == null) return 0;
            for (int i = 0; i < mbs.Length; i++)
            {
                var mb = mbs[i];
                if (mb == null) continue;
                if (IsUiBehaviour(mb)) continue;
                try { Object.Destroy(mb); n++; } catch { }
            }
            return n;
        }

        // ------------------------------------------------------------ rect / labels / buttons
        public static RectTransform RectTL(GameObject go, float x, float top, float w, float h)
        {
            RectTransform rt = go != null ? go.GetComponent<RectTransform>() : null;
            if (rt == null) return null;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -top);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        public static void StyleTmp(TextMeshProUGUI tmp, float size, Color color, TextAlignmentOptions align, bool ellipsis)
        {
            if (tmp == null) return;
            try { tmp.enableAutoSizing = false; } catch { }
            try { tmp.fontSize = size; } catch { }
            try { tmp.enableWordWrapping = false; } catch { }
            try { tmp.overflowMode = ellipsis ? TextOverflowModes.Ellipsis : TextOverflowModes.Overflow; } catch { }
            try { tmp.lineSpacing = 0f; } catch { }
            try { tmp.paragraphSpacing = 0f; } catch { }
            try { tmp.characterSpacing = 0f; } catch { }
            try { tmp.wordSpacing = 0f; } catch { }
            try { tmp.margin = Vector4.zero; } catch { }
            try { tmp.alignment = align; } catch { }
            try { tmp.color = color; } catch { }
            try { tmp.alpha = 1f; } catch { }
            try { tmp.raycastTarget = false; } catch { }
        }

        public static TextMeshProUGUI CloneLabel(GameObject tplGo, Transform parent, string name, string text,
            float x, float top, float w, float h, float size, Color color, TextAlignmentOptions align, bool ellipsis = false)
        {
            if (parent == null) return null;
            GameObject go = null;
            try { if (tplGo != null) go = Object.Instantiate(tplGo, parent, false) as GameObject; } catch { }
            if (go == null)
            {
                go = new GameObject(name);
                go.AddComponent<RectTransform>();
                go.transform.SetParent(parent, false);
                go.AddComponent<TextMeshProUGUI>();
            }
            go.name = name;
            if (tplGo != null) StripLogic(go);
            RectTL(go, x, top, w, h);
            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            if (tmp != null)
            {
                EnsureFont(tmp);
                StyleTmp(tmp, size, color, align, ellipsis);
                try { tmp.text = text ?? ""; } catch { }
            }
            try { go.SetActive(true); } catch { }
            return tmp;
        }

        public static Button MakeButton(GameObject tplGo, Transform parent, string name, string text, bool primary,
            float x, float top, float w, float h, UnityAction onClick, out TextMeshProUGUI label, float fontSize = 0f)
        {
            label = null;
            if (parent == null) return null;
            try
            {
                GameObject go = new GameObject(name);
                go.AddComponent<RectTransform>();
                go.transform.SetParent(parent, false);
                RectTL(go, x, top, w, h);
                Image img = go.AddComponent<Image>();
                // plain pills without the star end-caps: white pill for primary, native dark pill (T_AmbientMenu_Outside_3Button) for secondary
                Sprite sp = primary ? SpWhitePill : SpPill;
                if (sp != null)
                {
                    img.sprite = sp;
                    img.type = Image.Type.Sliced;
                    float mult = 1f;
                    try { float sh = sp.rect.height; if (sh > 1f && h > 1f) mult = sh / h; } catch { }
                    img.pixelsPerUnitMultiplier = mult;
                    img.color = Color.white;
                }
                else img.color = primary ? new Color(0.9f, 0.93f, 0.96f, 1f) : new Color(0.12f, 0.18f, 0.24f, 0.95f);
                img.raycastTarget = true;
                Button btn = go.AddComponent<Button>();
                btn.targetGraphic = img;
                btn.transition = Selectable.Transition.ColorTint;
                try
                {
                    ColorBlock cb = btn.colors;
                    cb.normalColor = Color.white;
                    cb.highlightedColor = new Color(0.95f, 0.97f, 1f, 1f);
                    cb.pressedColor = new Color(0.82f, 0.86f, 0.9f, 1f);
                    cb.selectedColor = Color.white;
                    cb.disabledColor = new Color(1f, 1f, 1f, 0.5f);
                    cb.colorMultiplier = 1f;
                    cb.fadeDuration = 0.08f;
                    btn.colors = cb;
                }
                catch { }
                btn.onClick.RemoveAllListeners();
                if (onClick != null) btn.onClick.AddListener(onClick);
                float fs = fontSize > 0f ? fontSize : (primary ? 15.5f : 14.5f);
                Color tc = primary ? new Color32(12, 12, 12, 255) : Color.white;
                label = CloneLabel(tplGo, go.transform, "Label", text, 0f, 0f, w, h, fs, tc, TextAlignmentOptions.Center, false);
                if (label != null)
                {
                    RectTransform lrt = label.GetComponent<RectTransform>();
                    if (lrt != null)
                    {
                        lrt.anchorMin = Vector2.zero;
                        lrt.anchorMax = Vector2.one;
                        lrt.offsetMin = Vector2.zero;
                        lrt.offsetMax = Vector2.zero;
                    }
                }
                return btn;
            }
            catch (Exception e) { try { FriendRoomsMod.I.Log("nui btn_err " + e.GetType().Name + ": " + e.Message); } catch { } return null; }
        }
    }
}
