using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using Il2CppInterop.Runtime;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace FriendRooms
{
    /// <summary>
    /// 「多人房间」(S_JoinMultiRoomScene) 窗口左侧的「好友房间」竖向滚动列表（原生卡片风格）。
    /// 同一个房间 (lobby) 里有多个好友 → 合并成一张卡：缩略图 + 房间名 + 人数/物品/大小 + 好友头像一排（谁在里面一眼可见）。
    /// 数据：FriendRooms presence（在线且 in_room_public 的好友，按 Lobby 聚合）+ Steam lobby data（PreviewImageUrl / FileSizeBytes）。
    /// 挂在 SearchMultiRoomWindow 左侧（anchor(0,1)/pivot(0,1)，anchoredPosition (-313,-45)），随窗口显隐；点一项 = 加入该房间。
    /// </summary>
    internal static class MyRoomsPanel
    {
        private const float PanelW = 295f, PanelH = 942f;
        private const float ScrollTop = 70f, ScrollW = 255f, ScrollH = 860f;
        private const float ItemW = 255f, ItemH = 238f, ItemGap = 10f;
        private const float ThumbW = 235f, ThumbH = 132f;
        private const float PanelX = -(PanelW + 18f), PanelY = 0f;
        private static float Step { get { return ItemH + ItemGap; } }

        private static GameObject _root;
        private static RectTransform _content;
        private static double _nextTry;
        private static string _sig;

        private struct Member { public ulong Id; public string Who; }
        private class Row
        {
            public ulong Lobby;
            public string Room;
            public int Cur, Max, Items;
            public long FSize;
            public string ThumbUrl;
            public List<Member> Members;
        }
        private static readonly List<Row> _rows = new List<Row>();
        private static readonly List<Image> _thumbImgs = new List<Image>();
        private static readonly List<string> _thumbUrls = new List<string>();
        private static readonly Dictionary<ulong, Sprite> _avSprites = new Dictionary<ulong, Sprite>();
        private static readonly HashSet<ulong> _avTried = new HashSet<ulong>();

        // ---- thumb download (background threads -> main thread pump) ----
        private static HttpClient _http;
        private static readonly object _urlLock = new object();
        private static readonly Dictionary<string, byte[]> _urlData = new Dictionary<string, byte[]>();
        private static readonly HashSet<string> _urlAsked = new HashSet<string>();
        private static readonly Dictionary<string, Sprite> _urlSprites = new Dictionary<string, Sprite>();
        private static readonly HashSet<string> _urlFailed = new HashSet<string>();
        private static readonly Dictionary<string, long> _urlFailAt = new Dictionary<string, long>();
        private static int _thumbLog;

        // ============================================================ tick

        public static void Tick(FriendRoomsMod m)
        {
            if (m == null || m.Profile == null) return;
            try
            {
                if (!NativeUi.IsSceneLoaded(NativeUi.JoinScene)) { _root = null; _content = null; _sig = null; return; }
                string sig = BuildSig(m);
                if (_root != null && UiKit.Alive(_root))
                {
                    if (sig != _sig) { _sig = sig; Rebuild(m); }
                    PumpDownloads();
                    RetryThumbs();
                    return;
                }
                if (m.Now < _nextTry) return;
                _nextTry = m.Now + 0.5;
                if (Build(m)) { _sig = sig; PumpDownloads(); RetryThumbs(); }
            }
            catch (Exception e) { try { m.Log("frow_panel exc " + e.GetType().Name + ": " + e.Message); } catch { } }
        }

        private static string BuildSig(FriendRoomsMod m)
        {
            var sb = new StringBuilder();
            var fr = m.Profile.Friends;
            for (int i = 0; i < fr.Count; i++)
            {
                var f = fr[i];
                if (f == null || !f.Online || f.State == null) continue;
                if (f.State.State != "in_room_public" || f.State.Lobby == 0) continue;
                // lobby data (PreviewImageUrl / FileSizeBytes) appears a few seconds after the room is created → include it in the sig
                string thumbUrl = "";
                long fsize = 0;
                try
                {
                    IntPtr mm = Native.SteamMatchmaking_v009();
                    if (mm != IntPtr.Zero)
                    {
                        IntPtr p = Native.ISteamMatchmaking_GetLobbyData(mm, f.State.Lobby, "PreviewImageUrl");
                        if (p != IntPtr.Zero) thumbUrl = System.Runtime.InteropServices.Marshal.PtrToStringUTF8(p) ?? "";
                        p = Native.ISteamMatchmaking_GetLobbyData(mm, f.State.Lobby, "FileSizeBytes");
                        if (p != IntPtr.Zero) long.TryParse(System.Runtime.InteropServices.Marshal.PtrToStringUTF8(p), NumberStyles.Integer, CultureInfo.InvariantCulture, out fsize);
                    }
                }
                catch { }
                sb.Append(f.SteamId).Append(':').Append(f.Remark ?? "").Append(':').Append(f.DisplayName ?? "").Append(':').Append(f.AvatarName ?? "")
                  .Append(':').Append(f.State.Lobby).Append(':').Append(f.State.RoomName ?? "").Append(':').Append(f.State.Cur).Append(':').Append(f.State.Max).Append(':').Append(f.State.Items)
                  .Append(':').Append(fsize).Append(':').Append(thumbUrl).Append(';');
            }
            return sb.ToString();
        }

        private static void LoadRows(FriendRoomsMod m)
        {
            _rows.Clear();
            try
            {
                var map = new Dictionary<ulong, Row>();
                var fr = m.Profile.Friends;
                for (int i = 0; i < fr.Count; i++)
                {
                    var f = fr[i];
                    if (f == null || !f.Online || f.State == null) continue;
                    if (f.State.State != "in_room_public" || f.State.Lobby == 0) continue;
                    string who = !string.IsNullOrEmpty(f.Remark) ? f.Remark
                        : (!string.IsNullOrEmpty(f.DisplayName) ? f.DisplayName
                        : (!string.IsNullOrEmpty(f.AvatarName) ? f.AvatarName : FriendRoomsMod.ShortId(f.SteamId)));
                    Row row;
                    if (!map.TryGetValue(f.State.Lobby, out row))
                    {
                        string thumbUrl = "";
                        long fsize = 0;
                        try
                        {
                            IntPtr mm = Native.SteamMatchmaking_v009();
                            if (mm != IntPtr.Zero)
                            {
                                IntPtr p = Native.ISteamMatchmaking_GetLobbyData(mm, f.State.Lobby, "PreviewImageUrl");
                                if (p != IntPtr.Zero) thumbUrl = System.Runtime.InteropServices.Marshal.PtrToStringUTF8(p) ?? "";
                                p = Native.ISteamMatchmaking_GetLobbyData(mm, f.State.Lobby, "FileSizeBytes");
                                if (p != IntPtr.Zero) long.TryParse(System.Runtime.InteropServices.Marshal.PtrToStringUTF8(p), NumberStyles.Integer, CultureInfo.InvariantCulture, out fsize);
                            }
                        }
                        catch { }
                        row = new Row
                        {
                            Lobby = f.State.Lobby, Room = f.State.RoomName ?? "",
                            Cur = f.State.Cur, Max = f.State.Max, Items = f.State.Items,
                            FSize = fsize, ThumbUrl = thumbUrl ?? "", Members = new List<Member>()
                        };
                        map[f.State.Lobby] = row;
                    }
                    row.Members.Add(new Member { Id = f.SteamId, Who = who });
                }
                foreach (var kv in map) _rows.Add(kv.Value);
                try { _rows.Sort((a, b) => string.CompareOrdinal(a.Room ?? "", b.Room ?? "")); } catch { }
            }
            catch { }
        }

        private static Transform FindSceneTransform(string name)
        {
            try
            {
                var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(Transform)));
                if (arr == null) return null;
                for (int i = 0; i < arr.Length; i++)
                {
                    Transform t = null;
                    try { var o = arr[i]; if (o != null) t = o.TryCast<Transform>(); } catch { }
                    if (t == null) continue;
                    string nm = "";
                    try { nm = t.gameObject.name; } catch { }
                    if (nm != name) continue;
                    string sc = "";
                    try { sc = t.gameObject.scene.name; } catch { }
                    if (sc != NativeUi.JoinScene) continue;
                    bool inh = false;
                    try { inh = t.gameObject.activeInHierarchy; } catch { }
                    if (!inh) continue;
                    return t;
                }
            }
            catch { }
            return null;
        }

        // ============================================================ build

        private static bool Build(FriendRoomsMod m)
        {
            Transform win = FindSceneTransform("SearchMultiRoomWindow");
            if (win == null) return false;
            Transform ex = null;
            try { ex = win.Find("FR_FriendRoomsPanel"); } catch { }
            if (ex != null) { try { UnityEngine.Object.Destroy(ex.gameObject); } catch { } }

            UiKit.EnsureSprites();
            Transform tpl = null;
            try { tpl = win.Find("MultiRoomListLayout/MultiRoomsLayout_Recent/CommonLocalizeText/Text (TMP)"); } catch { }
            GameObject tplGo = tpl != null ? tpl.gameObject : null;

            var root = new GameObject("FR_FriendRoomsPanel");
            root.AddComponent<RectTransform>();
            root.transform.SetParent(win, false);
            var rrt = root.GetComponent<RectTransform>();
            rrt.anchorMin = new Vector2(0f, 1f);
            rrt.anchorMax = new Vector2(0f, 1f);
            rrt.pivot = new Vector2(0f, 1f);
            rrt.anchoredPosition = new Vector2(PanelX, PanelY);
            rrt.sizeDelta = new Vector2(PanelW, PanelH);
            try { root.transform.SetAsLastSibling(); } catch { }

            var bg = root.AddComponent<Image>();
            if (UiKit.SpWindowBg != null)
            {
                bg.sprite = UiKit.SpWindowBg; bg.type = Image.Type.Sliced; bg.pixelsPerUnitMultiplier = 2f; bg.color = Color.white;
            }
            else if (UiKit.SpBg != null)
            {
                bg.sprite = UiKit.SpBg; bg.type = Image.Type.Sliced; bg.pixelsPerUnitMultiplier = 2f; bg.color = Color.white;
            }
            else bg.color = new Color(0.05f, 0.085f, 0.12f, 0.97f);
            bg.raycastTarget = true;

            if (tplGo != null)
            {
                UiKit.CloneLabel(tplGo, root.transform, "Title", "好友所在房间 (0)",
                    60f, 34f, 205f, 30f, 19f, new Color(0.95f, 0.97f, 1f, 1f), TextAlignmentOptions.MidlineLeft, true);
            }

            var scrollGo = new GameObject("Scroll");
            scrollGo.AddComponent<RectTransform>();
            scrollGo.transform.SetParent(root.transform, false);
            UiKit.RectTL(scrollGo, 20f, ScrollTop, ScrollW, ScrollH);
            var sr = scrollGo.AddComponent<ScrollRect>();

            var vp = new GameObject("Viewport");
            vp.AddComponent<RectTransform>();
            vp.transform.SetParent(scrollGo.transform, false);
            var vrt = vp.GetComponent<RectTransform>();
            vrt.anchorMin = new Vector2(0f, 0f);
            vrt.anchorMax = new Vector2(1f, 1f);
            vrt.pivot = new Vector2(0.5f, 0.5f);
            vrt.offsetMin = new Vector2(0f, 0f);
            vrt.offsetMax = new Vector2(0f, 0f);
            var vimg = vp.AddComponent<Image>();
            vimg.color = new Color(0f, 0f, 0f, 0.02f);
            vimg.raycastTarget = true;
            vp.AddComponent<RectMask2D>();

            var content = new GameObject("Content");
            content.AddComponent<RectTransform>();
            content.transform.SetParent(vp.transform, false);
            var crt = content.GetComponent<RectTransform>();
            crt.anchorMin = new Vector2(0.5f, 1f);
            crt.anchorMax = new Vector2(0.5f, 1f);
            crt.pivot = new Vector2(0.5f, 1f);
            crt.anchoredPosition = new Vector2(0f, 0f);
            crt.sizeDelta = new Vector2(ScrollW, 1f);

            sr.viewport = vrt;
            sr.content = crt;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.inertia = false;
            sr.scrollSensitivity = 30f;

            _root = root;
            _content = crt;
            LoadRows(m);
            var titleT = root.transform.Find("Title");
            if (titleT != null)
            {
                var t = titleT.GetComponent<TextMeshProUGUI>();
                if (t != null) t.text = "好友所在房间 (" + _rows.Count + ")";
            }
            FillList(m, tplGo);
            m.Log("frow_panel built rooms=" + _rows.Count + " win=" + win.name + " tpl=" + (tplGo != null ? 1 : 0));
            return true;
        }

        private static void Rebuild(FriendRoomsMod m)
        {
            try
            {
                if (_root == null || !UiKit.Alive(_root)) return;
                LoadRows(m);
                Transform tpl = null;
                try { tpl = _root.transform.parent.Find("MultiRoomListLayout/MultiRoomsLayout_Recent/CommonLocalizeText/Text (TMP)"); } catch { }
                GameObject tplGo = tpl != null ? tpl.gameObject : null;
                var title = _root.transform.Find("Title");
                if (title != null)
                {
                    var t = title.GetComponent<TextMeshProUGUI>();
                    if (t != null) t.text = "好友所在房间 (" + _rows.Count + ")";
                }
                FillList(m, tplGo);
            }
            catch (Exception e) { try { m.Log("frow_panel rebuild_exc " + e.GetType().Name + ": " + e.Message); } catch { } }
        }

        private static void FillList(FriendRoomsMod m, GameObject tplGo)
        {
            if (_content == null || !UiKit.Alive(_content)) return;
            try
            {
                int cc = _content.childCount;
                for (int i = cc - 1; i >= 0; i--)
                {
                    var ch = _content.GetChild(i);
                    if (ch != null) UnityEngine.Object.Destroy(ch.gameObject);
                }
            }
            catch { }
            _thumbImgs.Clear();
            _thumbUrls.Clear();

            if (_rows.Count == 0)
            {
                if (tplGo != null)
                    UiKit.CloneLabel(tplGo, _content, "Empty", "暂无好友在公开房间", 0f, 20f, ScrollW, 30f, 15f,
                        new Color(0.70f, 0.77f, 0.85f, 0.85f), TextAlignmentOptions.Center, true);
                _content.sizeDelta = new Vector2(ScrollW, 80f);
                return;
            }

            float y = 0f;
            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i];
                ulong lobby = r.Lobby;
                ulong firstId = (r.Members != null && r.Members.Count > 0) ? r.Members[0].Id : 0;

                var item = new GameObject("FRoom" + i);
                item.AddComponent<RectTransform>();
                item.transform.SetParent(_content, false);
                var irt = item.GetComponent<RectTransform>();
                irt.anchorMin = new Vector2(0.5f, 1f);
                irt.anchorMax = new Vector2(0.5f, 1f);
                irt.pivot = new Vector2(0.5f, 1f);
                irt.anchoredPosition = new Vector2(0f, -y);
                irt.sizeDelta = new Vector2(ItemW, ItemH);
                var ibg = item.AddComponent<Image>();
                if (UiKit.SpBg != null)
                {
                    ibg.sprite = UiKit.SpBg; ibg.type = Image.Type.Sliced; ibg.pixelsPerUnitMultiplier = 2f; ibg.color = Color.white;
                }
                else ibg.color = new Color(0.04f, 0.07f, 0.1f, 0.65f);
                ibg.raycastTarget = true;
                try
                {
                    var btn = item.AddComponent<Button>();
                    btn.targetGraphic = ibg;
                    btn.onClick.AddListener((UnityAction)(() => { try { m.JoinFriendRoom(firstId); } catch { } }));
                }
                catch { }

                // thumbnail (235x132, 16:9, rounded corners baked into the texture)
                var tg = new GameObject("Thumb");
                tg.AddComponent<RectTransform>();
                tg.transform.SetParent(item.transform, false);
                UiKit.RectTL(tg, 10f, 18f, ThumbW, ThumbH);
                var ti = tg.AddComponent<Image>();
                Sprite cached = null;
                try { if (!string.IsNullOrEmpty(r.ThumbUrl)) _urlSprites.TryGetValue(r.ThumbUrl, out cached); } catch { }
                if (cached != null) { ti.sprite = cached; ti.color = Color.white; }
                else { ti.sprite = null; ti.color = new Color(0.12f, 0.16f, 0.2f, 0.55f); }
                ti.raycastTarget = false;
                _thumbImgs.Add(ti);
                _thumbUrls.Add(r.ThumbUrl ?? "");
                RequestThumb(r.ThumbUrl);

                // room name (same room = one card even when several friends are inside)
                if (tplGo != null)
                {
                    var nm = UiKit.CloneLabel(tplGo, item.transform, "Name", r.Room ?? "", 10f, 154f, 235f, 22f, 15f,
                        new Color(0.95f, 0.97f, 1f, 1f), TextAlignmentOptions.MidlineLeft, true);
                    try { if (nm != null) nm.fontStyle = FontStyles.Bold; } catch { }
                }

                // info line: 1/8 人   x19   10.0KB
                string info = r.Cur.ToString(CultureInfo.InvariantCulture) + "/" + r.Max.ToString(CultureInfo.InvariantCulture) + " 人";
                if (r.Items > 0) info += "   x" + r.Items.ToString(CultureInfo.InvariantCulture);
                string sz = FormatSize(r.FSize);
                if (sz.Length > 0) info += "   " + sz;
                if (tplGo != null)
                {
                    UiKit.CloneLabel(tplGo, item.transform, "Info", info, 10f, 176f, 235f, 18f, 11.5f,
                        new Color(0.78f, 0.84f, 0.90f, 0.95f), TextAlignmentOptions.MidlineLeft, true);
                }

                // friends inside this room — round avatars in a row
                int nmem = r.Members != null ? r.Members.Count : 0;
                int show = Math.Min(nmem, 7);
                for (int k = 0; k < show; k++)
                {
                    var mem = r.Members[k];
                    var ag = new GameObject("Av" + k);
                    ag.AddComponent<RectTransform>();
                    ag.transform.SetParent(item.transform, false);
                    UiKit.RectTL(ag, 10f + k * 32f, 198f, 28f, 28f);
                    var ai = ag.AddComponent<Image>();
                    Sprite asp = GetAvatarSprite(mem.Id);
                    if (asp != null) { ai.sprite = asp; ai.color = Color.white; }
                    else { ai.sprite = UiKit.SpAvatarBg; ai.color = new Color(0.75f, 0.82f, 0.9f, 1f); }
                    ai.raycastTarget = false;
                }
                if (nmem > 7 && tplGo != null)
                {
                    UiKit.CloneLabel(tplGo, item.transform, "AvMore", "+" + (nmem - 7), 10f + 7 * 32f, 198f, 40f, 28f, 12f,
                        new Color(0.78f, 0.84f, 0.90f, 0.9f), TextAlignmentOptions.MidlineLeft, true);
                }

                y += Step;
            }
            _content.sizeDelta = new Vector2(ScrollW, Math.Max(1f, y - ItemGap));
        }

        private static string FormatSize(long bytes)
        {
            try
            {
                if (bytes <= 0) return "";
                if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + "B";
                if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + "KB";
                return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + "MB";
            }
            catch { return ""; }
        }

        // ============================================================ friend avatar sprites

        private static Sprite GetAvatarSprite(ulong id)
        {
            try
            {
                Sprite sp;
                if (_avSprites.TryGetValue(id, out sp) && sp != null) return sp;
                if (_avTried.Contains(id)) return null;
                _avTried.Add(id);
                var p = FriendRoomsMod.I != null ? FriendRoomsMod.I.Profile : null;
                if (p == null) return null;
                string path = p.FriendAvatarPath(id);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                sp = UiKit.SpriteFromBytes(File.ReadAllBytes(path), "fr_fav_" + id.ToString(CultureInfo.InvariantCulture), true);
                if (sp == null) return null;
                _avSprites[id] = sp;
                return sp;
            }
            catch { return null; }
        }

        // ============================================================ thumbnail download

        private static void RetryThumbs()
        {
            try
            {
                for (int i = 0; i < _thumbUrls.Count; i++)
                {
                    string u = _thumbUrls[i];
                    if (!string.IsNullOrEmpty(u)) RequestThumb(u);
                }
            }
            catch { }
        }

        private static void RequestThumb(string url)
        {
            try
            {
                if (string.IsNullOrEmpty(url)) return;
                if (_urlSprites.ContainsKey(url)) return;
                long fa;
                if (_urlFailAt.TryGetValue(url, out fa) && Environment.TickCount64 - fa < 4000) return;
                lock (_urlLock) { if (!_urlAsked.Add(url)) return; }
                if (_http == null)
                {
                    _http = new HttpClient();
                    try { _http.Timeout = TimeSpan.FromSeconds(20); } catch { }
                }
                ThreadPool.QueueUserWorkItem(new WaitCallback(FetchThumbWorker), url);
            }
            catch { }
        }

        private static void FetchThumbWorker(object state)
        {
            string u = state as string;
            try
            {
                if (string.IsNullOrEmpty(u) || _http == null) return;
                byte[] b = _http.GetByteArrayAsync(u).GetAwaiter().GetResult();
                if (b != null && b.Length > 0)
                {
                    lock (_urlLock) { _urlData[u] = b; }
                    if (_thumbLog < 8) { _thumbLog++; try { FriendRoomsMod.I.Log("frow_thumb got bytes=" + b.Length + " url=" + u); } catch { } }
                }
                else { if (_thumbLog < 8) { _thumbLog++; try { FriendRoomsMod.I.Log("frow_thumb empty url=" + u); } catch { } } }
            }
            catch (Exception e)
            {
                try { lock (_urlLock) { _urlAsked.Remove(u ?? ""); } } catch { }
                try { _urlFailAt[u ?? ""] = Environment.TickCount64; } catch { }
                if (_thumbLog < 8) { _thumbLog++; try { FriendRoomsMod.I.Log("frow_thumb fail " + e.GetType().Name + ": " + e.Message + " url=" + u); } catch { } }
            }
        }

        private static Texture2D RoundCorners(Texture2D src, float frac)
        {
            try
            {
                if (src == null) return null;
                int w = src.width, h = src.height;
                if (w < 8 || h < 8) return null;
                Color32[] px = src.GetPixels32();
                if (px == null || px.Length < w * h) return null;
                int r = (int)(Math.Min(w, h) * frac);
                if (r < 2) return null;
                if (r * 2 > w) r = w / 2;
                if (r * 2 > h) r = h / 2;
                for (int cy = 0; cy < 2; cy++)
                {
                    for (int cx = 0; cx < 2; cx++)
                    {
                        int ox = cx == 0 ? 0 : w - r;
                        int oy = cy == 0 ? 0 : h - r;
                        int ccx = cx == 0 ? r : w - 1 - r;
                        int ccy = cy == 0 ? r : h - 1 - r;
                        for (int y = oy; y < oy + r; y++)
                        {
                            int row = y * w;
                            int dy = y - ccy;
                            for (int x = ox; x < ox + r; x++)
                            {
                                int dx = x - ccx;
                                if (dx * dx + dy * dy > r * r)
                                {
                                    Color32 c = px[row + x];
                                    c.a = 0;
                                    px[row + x] = c;
                                }
                            }
                        }
                    }
                }
                Texture2D dst = new Texture2D(w, h, TextureFormat.RGBA32, false);
                dst.SetPixels32(px);
                dst.Apply(false, false);
                try { dst.wrapMode = TextureWrapMode.Clamp; dst.filterMode = FilterMode.Bilinear; } catch { }
                return dst;
            }
            catch { return null; }
        }

        private static void PumpDownloads()
        {
            try
            {
                List<string> done = null;
                lock (_urlLock)
                {
                    if (_urlData.Count > 0)
                    {
                        done = new List<string>();
                        foreach (var kv in _urlData) if (!_urlSprites.ContainsKey(kv.Key) && !_urlFailed.Contains(kv.Key)) done.Add(kv.Key);
                    }
                }
                if (done != null)
                {
                    for (int i = 0; i < done.Count; i++)
                    {
                        string url = done[i];
                        byte[] b = null;
                        lock (_urlLock) { _urlData.TryGetValue(url, out b); }
                        if (b == null) continue;
                        Texture2D tex = MyAvatar.LoadTexture(b, "fr_roomthumb");
                        Sprite sp = null;
                        if (tex != null)
                        {
                            Texture2D rnd = null;
                            try { rnd = RoundCorners(tex, 0.09f); } catch { }
                            Texture2D use = rnd != null ? rnd : tex;
                            try { sp = Sprite.Create(use, new Rect(0f, 0f, use.width, use.height), new Vector2(0.5f, 0.5f), 100f); } catch { }
                            if (sp != null && rnd != null) { try { UnityEngine.Object.Destroy(tex); } catch { } }
                        }
                        if (sp != null) _urlSprites[url] = sp; else _urlFailed.Add(url);
                    }
                }
                // apply to visible images
                for (int i = 0; i < _thumbImgs.Count && i < _thumbUrls.Count; i++)
                {
                    var img = _thumbImgs[i];
                    if (img == null || !UiKit.Alive(img)) continue;
                    Sprite sp2;
                    if (!string.IsNullOrEmpty(_thumbUrls[i]) && _urlSprites.TryGetValue(_thumbUrls[i], out sp2) && sp2 != null && img.sprite != sp2)
                    {
                        img.sprite = sp2;
                        img.color = Color.white;
                    }
                }
            }
            catch { }
        }
    }
}
