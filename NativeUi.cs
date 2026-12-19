using System;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppProject.HomeScene.RoomScene;
using Il2CppProject.HomeScene.RoomScene.FocusParty;
using Il2CppProject.HomeScene.RoomScene.JoinMultiRoomScene.JoinMultiRoomMultiRoomsListObject;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FriendRooms
{
    /// <summary>Native-UI helpers for the join multi-room scene (S_JoinMultiRoomScene).</summary>
    internal static class NativeUi
    {
        internal const string JoinScene = "S_JoinMultiRoomScene";

        // ---- native friend-room cells in the "最新" list (Harmony prefix on JoinMultiRoomMultiRoomsListBehaviour.UpdateCellData) ----
        private const string HarmonyId = "FriendRooms.nativeui.v1";
        private static bool _patched;
        private static int _patchTries;
        private static double _nextPatchTry;
        private static double _nextTick;
        private static object _lastRecent;
        private static string _lastKey;
        private static int _injLog, _lastInjN, _dbg;
        private const string FriendPrefix = "★好友 ";

        public static bool Patched { get { return _patched; } }

        public static void Tick(FriendRoomsMod m)
        {
            if (m == null) return;
            double now = m.Now;
            if (now < _nextTick) return;
            _nextTick = now + 0.5;
            if (!_patched)
            {
                if (_patchTries < 120 && now >= _nextPatchTry)
                {
                    _nextPatchTry = now + 1.0;
                    TryPatch(m);
                }
                return;
            }
            if (!IsSceneLoaded(JoinScene))
            {
                _lastRecent = null;
                _lastKey = null;
                return;
            }
            if (m.Profile == null) return;
            try { MyRoomsPanel.Tick(m); } catch { }
            string key = BuildFriendKey(m);
            if (key == _lastKey) return;
            _lastKey = key;
            try
            {
                var beh = _lastRecent as JoinMultiRoomMultiRoomsListBehaviour;
                if (beh != null)
                {
                    var list = beh._cellDatas;
                    if (list != null)
                    {
                        beh.UpdateCellData(list);
                        m.Log("fr_cells refresh inj=" + _lastInjN);
                    }
                }
            }
            catch (Exception e) { m.Log("fr_cells refresh_exc " + e.GetType().Name + ": " + e.Message); }
        }

        private static string BuildFriendKey(FriendRoomsMod m)
        {
            var sb = new StringBuilder();
            var fr = m.Profile.Friends;
            for (int i = 0; i < fr.Count; i++)
            {
                var f = fr[i];
                if (f.State == null) continue;
                sb.Append(f.SteamId).Append(':').Append(f.Online ? '1' : '0').Append(':').Append(f.State.Key()).Append(':').Append(f.Remark ?? "").Append(':').Append(f.DisplayName ?? "").Append(':').Append(f.AvatarName ?? "").Append(';');
            }
            return sb.ToString();
        }

        private static void TryPatch(FriendRoomsMod m)
        {
            _patchTries++;
            try
            {
                Type t = null;
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try { t = asm.GetType("Il2CppProject.HomeScene.RoomScene.JoinMultiRoomScene.JoinMultiRoomMultiRoomsListObject.JoinMultiRoomMultiRoomsListBehaviour", false); } catch { }
                    if (t != null) break;
                }
                if (t == null) { if (_patchTries <= 5) m.Log("fr_cells patch_wait type_missing"); return; }
                MethodInfo target = null;
                foreach (MethodInfo mi in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (mi.Name != null && mi.Name.IndexOf("UpdateCellData", StringComparison.Ordinal) >= 0 && mi.GetParameters().Length == 1) { target = mi; break; }
                }
                if (target == null) { m.Log("fr_cells patch_fail method_missing"); return; }
                MethodInfo pre = typeof(NativeUi).GetMethod(nameof(PrefixUpdateCellData), BindingFlags.Static | BindingFlags.NonPublic);
                var harmony = new HarmonyLib.Harmony(HarmonyId);
                harmony.Patch(target, prefix: new HarmonyMethod(pre));
                _patched = true;
                m.Log("fr_cells patch_ok target=" + t.Name + "." + target.Name);
            }
            catch (Exception e) { m.Log("fr_cells patch_exc " + e.GetType().Name + ": " + e.Message + " try=" + _patchTries); }
        }

        private static bool PrefixUpdateCellData(object[] __args, object __instance)
        {
            try
            {
                FriendRoomsMod m = FriendRoomsMod.I;
                if (m == null || !m.Ready || m.Profile == null) return true;
                bool dbg = _dbg < 3;
                if (dbg) { _dbg++; try { m.Log("fr_cells prefix enter args=" + (__args == null ? -1 : __args.Length) + " a0=" + (__args != null && __args.Length > 0 && __args[0] != null ? __args[0].GetType().Name : "null") + " inst=" + (__instance == null ? "null" : __instance.GetType().Name)); } catch { } }
                if (__args == null || __args.Length < 1 || __args[0] == null) return true;

                // only the top "最新" (Recent) row: walk up a few ancestors looking for MultiRoomsLayout_Recent
                string chain = "";
                bool isRecent = false;
                try
                {
                    var comp = __instance as Component;
                    if (comp != null)
                    {
                        var cur = comp.transform;
                        for (int d = 0; d < 5 && cur != null; d++)
                        {
                            string nm = "";
                            try { nm = cur.name ?? ""; } catch { }
                            chain += nm + "/";
                            if (nm == "MultiRoomsLayout_Recent") isRecent = true;
                            cur = cur.parent;
                        }
                    }
                }
                catch { }
                if (dbg) { try { m.Log("fr_cells prefix chain=" + chain + " recent=" + (isRecent ? 1 : 0)); } catch { } }
                if (!isRecent) return true;
                _lastRecent = __instance;

                var typed = __args[0] as Il2CppSystem.Collections.Generic.List<JoinMultiRoomMultiRoomCellData>;
                IList il = __args[0] as IList;
                if (typed == null && il == null) return true;

                var friends = m.Profile.Friends;
                var desired = new System.Collections.Generic.HashSet<string>();
                for (int fi = 0; fi < friends.Count; fi++)
                {
                    var f = friends[fi];
                    if (f == null || !f.Online || f.State == null) continue;
                    if (f.State.State != "in_room_public" || f.State.Lobby == 0) continue;
                    desired.Add(f.State.Lobby.ToString(CultureInfo.InvariantCulture));
                }

                int Count() { try { return typed != null ? typed.Count : il.Count; } catch { return 0; } }
                object GetAt(int k) { try { return typed != null ? (object)typed[k] : il[k]; } catch { return null; } }
                void RemoveAt(int k) { try { if (typed != null) typed.RemoveAt(k); else il.RemoveAt(k); } catch { } }
                void Insert0(JoinMultiRoomMultiRoomCellData c) { if (typed != null) typed.Insert(0, c); else il.Insert(0, c); }

                // 1) drop stale fr_cells (friend left room / offline / removed)
                for (int k = Count() - 1; k >= 0; k--)
                {
                    var cd = GetAt(k) as JoinMultiRoomMultiRoomCellData;
                    if (cd == null) continue;
                    string nm = cd.LobbyName ?? "";
                    if (!nm.StartsWith(FriendPrefix, StringComparison.Ordinal)) continue;
                    if (cd.LobbyId == null || !desired.Contains(cd.LobbyId)) RemoveAt(k);
                }

                // 2) inject current friend rooms at the top (reverse order so the first friend ends up at index 0)
                int injected = 0;
                for (int fi = friends.Count - 1; fi >= 0; fi--)
                {
                    var f = friends[fi];
                    if (f == null || !f.Online || f.State == null) continue;
                    if (f.State.State != "in_room_public" || f.State.Lobby == 0) continue;
                    string lid = f.State.Lobby.ToString(CultureInfo.InvariantCulture);

                    bool exists = false;
                    int nativeIdx = -1;
                    int cnt = Count();
                    for (int k = 0; k < cnt; k++)
                    {
                        var cd = GetAt(k) as JoinMultiRoomMultiRoomCellData;
                        if (cd == null || cd.LobbyId != lid) continue;
                        string nm = cd.LobbyName ?? "";
                        if (nm.StartsWith(FriendPrefix, StringComparison.Ordinal)) { exists = true; break; }
                        nativeIdx = k;
                    }
                    if (exists) continue;
                    if (nativeIdx >= 0) RemoveAt(nativeIdx); // replace the native card for the same lobby with our friend-marked card

                    string who = !string.IsNullOrEmpty(f.Remark) ? f.Remark : (!string.IsNullOrEmpty(f.DisplayName) ? f.DisplayName : (!string.IsNullOrEmpty(f.AvatarName) ? f.AvatarName : FriendRoomsMod.ShortId(f.SteamId)));
                    string rn = f.State.RoomName ?? "";
                    string title = FriendPrefix + who + " · " + rn;

                    // extra lobby data from Steam (thumbnail + file size) so the card looks like a native one
                    string thumb = "";
                    long fsize = 0;
                    try
                    {
                        IntPtr mm = Native.SteamMatchmaking_v009();
                        if (mm != IntPtr.Zero)
                        {
                            IntPtr p = Native.ISteamMatchmaking_GetLobbyData(mm, f.State.Lobby, "PreviewImageUrl");
                            if (p != IntPtr.Zero) thumb = Marshal.PtrToStringUTF8(p) ?? "";
                            p = Native.ISteamMatchmaking_GetLobbyData(mm, f.State.Lobby, "FileSizeBytes");
                            if (p != IntPtr.Zero) long.TryParse(Marshal.PtrToStringUTF8(p), NumberStyles.Integer, CultureInfo.InvariantCulture, out fsize);
                        }
                    }
                    catch { }

                    MultiUserRoomId rid = null;
                    try { if (!string.IsNullOrEmpty(f.State.Rid)) rid = new MultiUserRoomId(f.State.Rid); } catch { }

                    JoinMultiRoomMultiRoomCellData cell = null;
                    try
                    {
                        cell = new JoinMultiRoomMultiRoomCellData(
                            JoinMultiRoomMultiRoomCellType.Normal, lid, title,
                            f.State.Cur, f.State.Max, thumb ?? "", fsize, default(Il2CppSystem.DateTime), f.State.Items,
                            false, false, false, null, FocusPartyEventState.Ended, rid);
                    }
                    catch (Exception e) { m.Log("fr_cells ctor_exc " + e.GetType().Name + ": " + e.Message); break; }

                    bool ok = false;
                    try { Insert0(cell); ok = true; }
                    catch (Exception e) { m.Log("fr_cells insert_exc " + e.GetType().Name + ": " + e.Message); }
                    if (ok)
                    {
                        injected++;
                        if (_injLog < 8)
                            m.Log("fr_cells inject lobby=" + lid + " title=\"" + title + "\" cur=" + f.State.Cur + "/" + f.State.Max + " items=" + f.State.Items + " fs=" + fsize + " thumb=" + (string.IsNullOrEmpty(thumb) ? 0 : 1));
                    }
                }
                _lastInjN = injected;
                if (injected > 0) _injLog++;
            }
            catch (Exception e) { try { FriendRoomsMod.I.Log("fr_cells prefix_exc " + e.GetType().Name + ": " + e.Message); } catch { } }
            return true;
        }

        public static bool IsSceneLoaded(string name)
        {
            try
            {
                int n = SceneManager.sceneCount;
                for (int i = 0; i < n; i++)
                {
                    var s = SceneManager.GetSceneAt(i);
                    if (s.name == name) return true;
                }
            }
            catch { }
            return false;
        }

        public static void DumpSubtree(FriendRoomsMod m, string name, int maxDepth, int maxNodes)
        {
            try
            {
                var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(Transform)));
                int dumped = 0, found = 0;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length && dumped < maxNodes; i++)
                    {
                        Transform t = null;
                        try { var o = arr[i]; if (o != null) t = o.TryCast<Transform>(); } catch { }
                        if (t == null) continue;
                        GameObject go = null;
                        try { go = t.gameObject; } catch { }
                        if (go == null) continue;
                        string nm = "";
                        try { nm = go.name; } catch { }
                        if (nm != name) continue;
                        bool inh = false;
                        try { inh = go.activeInHierarchy; } catch { }
                        if (!inh) continue;
                        found++;
                        m.Log("uidump subtree begin name=" + name + " #" + found);
                        DumpNode(m, t, 0, maxDepth, ref dumped, maxNodes);
                    }
                }
                m.Log("uidump subtree end name=" + name + " found=" + found + " dumped=" + dumped);
            }
            catch (Exception e) { m.Log("uidump_sub_exc " + e.GetType().Name + ": " + e.Message); }
        }

        public static void DumpJoinUi(FriendRoomsMod m, int maxDepth, int maxNodes)
        {
            try
            {
                var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(Transform)));
                int total = 0, dumped = 0;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        Transform t = null;
                        try { var o = arr[i]; if (o != null) t = o.TryCast<Transform>(); } catch { }
                        if (t == null) continue;
                        string sc = "";
                        try { sc = t.gameObject.scene.name; } catch { }
                        if (sc == JoinScene) total++;
                    }
                    for (int i = 0; i < arr.Length && dumped < maxNodes; i++)
                    {
                        Transform t = null;
                        try { var o = arr[i]; if (o != null) t = o.TryCast<Transform>(); } catch { }
                        if (t == null) continue;
                        GameObject go = null;
                        try { go = t.gameObject; } catch { }
                        if (go == null) continue;
                        string sc = "";
                        try { sc = go.scene.name; } catch { }
                        if (sc != JoinScene) continue;
                        Transform par = null;
                        try { par = t.parent; } catch { }
                        if (par != null) continue;
                        DumpNode(m, t, 0, maxDepth, ref dumped, maxNodes);
                    }
                }
                m.Log("uidump scene=" + JoinScene + " transforms=" + total + " dumped=" + dumped + " loaded=" + IsSceneLoaded(JoinScene));
            }
            catch (Exception e) { m.Log("uidump_exc " + e.GetType().Name + ": " + e.Message); }
        }

        private static string Indent(int depth)
        {
            var sb = new StringBuilder(depth * 2);
            for (int i = 0; i < depth; i++) sb.Append("  ");
            return sb.ToString();
        }

        private static string ClsName(Component c)
        {
            try
            {
                IntPtr ptr = c.Pointer;
                IntPtr klass = Il2CppInterop.Runtime.IL2CPP.il2cpp_object_get_class(ptr);
                IntPtr nm = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_name(klass);
                string s = Marshal.PtrToStringAnsi(nm);
                return string.IsNullOrEmpty(s) ? "?" : s;
            }
            catch { return "?"; }
        }

        private static void DumpNode(FriendRoomsMod m, Transform t, int depth, int maxDepth, ref int dumped, int maxNodes)
        {
            if (t == null || dumped >= maxNodes) return;
            dumped++;
            var line = new StringBuilder("uidump ");
            line.Append(Indent(depth));
            try
            {
                var go = t.gameObject;
                line.Append(go.name);
                line.Append(go.activeSelf ? " [on" : " [off");
                line.Append(go.activeInHierarchy ? "]" : "/inh]");
                var rt = t.TryCast<RectTransform>();
                if (rt != null)
                {
                    var r = rt.rect;
                    var ap = rt.anchoredPosition;
                    var amin = rt.anchorMin; var amax = rt.anchorMax; var pv = rt.pivot; var sd = rt.sizeDelta;
                    line.Append(" rt=").Append((int)r.width).Append('x').Append((int)r.height)
                        .Append('@').Append(ap.x.ToString("0.#", CultureInfo.InvariantCulture)).Append(',').Append(ap.y.ToString("0.#", CultureInfo.InvariantCulture))
                        .Append(" am=").Append(amin.x.ToString("0.##", CultureInfo.InvariantCulture)).Append(',').Append(amin.y.ToString("0.##", CultureInfo.InvariantCulture))
                        .Append("..").Append(amax.x.ToString("0.##", CultureInfo.InvariantCulture)).Append(',').Append(amax.y.ToString("0.##", CultureInfo.InvariantCulture))
                        .Append(" pv=").Append(pv.x.ToString("0.##", CultureInfo.InvariantCulture)).Append(',').Append(pv.y.ToString("0.##", CultureInfo.InvariantCulture))
                        .Append(" sd=").Append(sd.x.ToString("0.#", CultureInfo.InvariantCulture)).Append('x').Append(sd.y.ToString("0.#", CultureInfo.InvariantCulture));
                }
                var comps = t.GetComponents<Component>();
                if (comps != null && comps.Length > 0)
                {
                    line.Append(" comps=[");
                    int cn = Math.Min(comps.Length, 16);
                    for (int k = 0; k < cn; k++)
                    {
                        if (k > 0) line.Append(',');
                        line.Append(ClsName(comps[k]));
                    }
                    if (comps.Length > cn) line.Append(",…");
                    line.Append(']');

                    for (int k = 0; k < comps.Length; k++)
                    {
                        Component c = comps[k];
                        if (c == null) continue;
                        try
                        {
                            var im = c.TryCast<UnityEngine.UI.Image>();
                            if (im != null)
                            {
                                string spn = "-";
                                try { var sp = im.sprite; if (sp != null) spn = sp.name ?? "-"; } catch { }
                                var col = im.color;
                                line.Append(" IMG=").Append(spn)
                                    .Append(" col=").Append((int)(col.r * 255f)).Append(',').Append((int)(col.g * 255f)).Append(',').Append((int)(col.b * 255f)).Append(',').Append((int)(col.a * 255f))
                                    .Append(" type=").Append((int)im.type).Append(" ray=").Append(im.raycastTarget ? 1 : 0);
                            }
                        }
                        catch { }
                        try
                        {
                            var tmp = c.TryCast<TextMeshProUGUI>();
                            if (tmp != null)
                            {
                                string s = tmp.text ?? "";
                                if (s.Length > 24) s = s.Substring(0, 24);
                                line.Append(" TMP=\"").Append(s.Replace("\r", " ").Replace("\n", " ")).Append("\" fs=").Append(tmp.fontSize.ToString("0.#", CultureInfo.InvariantCulture));
                            }
                        }
                        catch { }
                        try
                        {
                            var btn = c.TryCast<UnityEngine.UI.Button>();
                            if (btn != null) line.Append(" BTN=").Append(btn.interactable ? 1 : 0);
                        }
                        catch { }
                    }
                }
            }
            catch (Exception e) { line.Append(" <err ").Append(e.GetType().Name).Append('>'); }
            m.Log(line.ToString());

            if (depth >= maxDepth) return;
            int cc = 0;
            try { cc = t.childCount; } catch { }
            for (int i = 0; i < cc && dumped < maxNodes; i++)
            {
                Transform ch = null;
                try { ch = t.GetChild(i); } catch { }
                if (ch != null) DumpNode(m, ch, depth + 1, maxDepth, ref dumped, maxNodes);
            }
        }
    }
}
