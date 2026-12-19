using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using MelonLoader;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppSteamworks;
using Il2CppZenject;
using Il2CppTanitakaTech.UnityProcessManager;
using Il2CppProject.HomeScene;
using Il2CppProject.HomeScene.RoomScene;
using Il2CppProject.HomeScene.RoomScene.JoinMultiRoomScene;
using Il2CppProject.NetWork;
using Il2CppProject.NetWork.Variables;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Il2CppProject.HomeScene.RoomScene.Variables;
using Il2CppTanitakaTech.StateVariable;

[assembly: MelonInfo(typeof(FriendRooms.FriendRoomsMod), "FriendRooms", "0.7.8", "XingMang")]
[assembly: MelonGame("gogh Japan", "gogh")]

namespace FriendRooms
{
    public class FriendRoomsMod : MelonMod
    {
        internal const int Channel = 7;
        internal const int Reliable = 8; // k_nSteamNetworkingSend_Reliable
        internal const int ProtoVersion = 1;

        internal static FriendRoomsMod I;

        internal bool Ready;
        internal bool Verbose;   // 静音版：默认所有 [FR] 日志关闭；DataDir/verbose.flag 或 dev cmd `verbose on` 可打开
        internal ulong Me;
        internal string MeStr = "";
        internal string MeTag = "";   // non-reversible id tag sent in protocol messages (never the SteamID text)
        internal Profile Profile;
        internal string DataDir = "";

        private IntPtr _user, _msgs;
        private Callback<SteamNetworkingMessagesSessionRequest_t> _cbReq;
        private StreamWriter _logFile;
        private readonly object _logLock = new object();
        private readonly IntPtr[] _msgPtrs = new IntPtr[16];

        private PresenceInfo _lastSent;
        private string _lastAn = null;
        private bool _presenceInit;
        private double _nextInitTry, _nextPresenceTick, _nextReqTick, _nextPing;

        // UI state
        internal readonly List<string> Events = new List<string>();
        internal string Feedback = "";
        internal double FeedbackUntil;
        internal ulong RemarkEditId;
        internal string RemarkText = "";
        internal int FriendPage;

        internal double Now { get { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0; } }

        /// <summary>Privacy: user ids are never shown (masked). Logs / UI fallback strings use this.</summary>
        internal static string ShortId(ulong id)
        {
            return "****";
        }

        /// <summary>Non-reversible id tag for protocol self-identification / validation (never the SteamID text).</summary>
        internal static string TagOf(ulong id)
        {
            try
            {
                byte[] b = Encoding.UTF8.GetBytes("FriendRooms|id-tag|" + id.ToString(CultureInfo.InvariantCulture));
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(b);
                    var sb = new StringBuilder(16);
                    for (int i = 0; i < 8; i++) sb.Append(h[i].ToString("x2", CultureInfo.InvariantCulture));
                    return sb.ToString();
                }
            }
            catch { return "0000000000000000"; }
        }

        internal void Log(string s)
        {
            if (!Verbose) return;
            string line = "[" + DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "][FR] " + s;
            try { MelonLogger.Msg("[FR] " + s); } catch { }
            try { lock (_logLock) { if (_logFile != null) _logFile.WriteLine(line); } } catch { }
        }

        internal void Toast(string s)
        {
            Feedback = s;
            FeedbackUntil = Now + 4.5;
            AddEvent(s);
        }

        internal void AddEvent(string s)
        {
            Events.Add(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + s);
            while (Events.Count > 8) Events.RemoveAt(0);
        }

        // ============================================================ lifecycle

        public override void OnInitializeMelon()
        {
            I = this;
            try { Native.InstallResolver(); } catch { }
            int fail = PairCode.SelfTest(out string detail);
            Log("boot ver=0.7.8 codec_fail=" + fail + " " + detail);
        }

        public override void OnUpdate()
        {
            try
            {
                double now = Now;

                if (!Ready)
                {
                    if (now >= _nextInitTry) { _nextInitTry = now + 0.5; TryInit(now); }
                    return;
                }

                try
                {
                    string flag = Path.Combine(DataDir, "panel.flag");
                    if (File.Exists(flag)) { try { File.Delete(flag); } catch { } NativePanel.Open(this, "flag"); }
                }
                catch { }

                TickDevCmd(now);
                PumpIncoming();
                NativeUi.Tick(this);
                NativePanel.Tick(this);
                TickAvatar(now);
                TickTextInput(now);
                if (now >= _nextPresenceTick) { _nextPresenceTick = now + 0.5; TickPresence(now); }
                if (now >= _nextReqTick) { _nextReqTick = now + 1.0; TickRequests(now); }
                if (Profile != null && Profile.Settings.PingSeconds > 0 && now >= _nextPing)
                {
                    _nextPing = now + Profile.Settings.PingSeconds;
                    TickPing(now);
                }
            }
            catch (Exception e) { Log("tick_exc " + e.GetType().Name + ": " + e.Message); }
        }

        public override void OnApplicationQuit()
        {
            try
            {
                if (!Ready || Profile == null || _msgs == IntPtr.Zero) return;
                string payload = new JObj().N("v", ProtoVersion).S("t", "bye").S("id", MeTag).ToString();
                int n = 0;
                foreach (var f in Profile.Friends) { SendTo(f.SteamId, payload); n++; }
                Log("bye_all n=" + n);
            }
            catch { }
        }

        private void TryInit(double now)
        {
            try
            {
                if (Native.GetHSteamPipe() == 0 || !Native.IsSteamRunning()) return;
                _user = Native.SteamUser_v023();
                if (_user == IntPtr.Zero) return;
                ulong me = Native.ISteamUser_GetSteamID(_user);
                if (me == 0) return;
                _msgs = Native.SteamNetworkingMessages_v002();
                if (_msgs == IntPtr.Zero) { Log("init wait msgs=0"); return; }
                Me = me;
                MeStr = me.ToString(CultureInfo.InvariantCulture);
                MeTag = TagOf(me);
                // privacy: never read/use the Steam persona (Steam name); UI/protocol only use the self-chosen mod name

                // Session request callback via the game's own managed dispatcher (probe-verified; blittable struct works).
                try
                {
                    Action<SteamNetworkingMessagesSessionRequest_t> a = OnSessionRequest;
                    var del = DelegateSupport.ConvertDelegate<Callback<SteamNetworkingMessagesSessionRequest_t>.DispatchDelegate>(a);
                    _cbReq = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(del);
                }
                catch (Exception e) { Log("cb_reg_err " + e.GetType().Name + ": " + e.Message); }

                string baseDir = "";
                try { baseDir = Application.persistentDataPath; } catch { }
                if (string.IsNullOrEmpty(baseDir))
                    baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "gogh");
                DataDir = Path.Combine(Path.Combine(Path.Combine(baseDir, "FriendRooms"), "profiles"), MeStr);
                try { Directory.CreateDirectory(DataDir); } catch { }
                try { Verbose = File.Exists(Path.Combine(DataDir, "verbose.flag")); } catch { Verbose = false; }
                if (Verbose)
                {
                    try
                    {
                        string lp = Path.Combine(DataDir, "friendrooms.log");
                        var fs = new FileStream(lp, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        _logFile = new StreamWriter(fs, new UTF8Encoding(false));
                        _logFile.AutoFlush = true;
                    }
                    catch { }
                }

                Profile = Profile.LoadOrCreate(Me, DataDir);
                _nextPing = now + Math.Max(10, Profile.Settings.PingSeconds);
                _presenceInit = false;
                _lastSent = null;
                _myAvatarKey = ""; _myAvatarHash = ""; _myAvatarBytes = null;
                _avatarReqHash.Clear(); _avatarReqAt.Clear(); _avatarAsm.Clear();
                Ready = true;
                try { RefreshMyAvatar(true, false); } catch { }
                Log("ready me=**** identity=" + (Profile.Existed ? "loaded(已有身份)" : "created(首次生成)") +
                    " friends=" + Profile.Friends.Count +
                    " name=" + ((Profile.Settings.DisplayName ?? "").Length > 0 ? "set" : "empty") +
                    " avatar=" + ((_myAvatarHash ?? "").Length > 0 ? "set" : "none") + " slot=" + MyJoinAvatarId());

                // online announce: hello to all friends (they reply state_res)
                foreach (var f in Profile.Friends) SendHello(f.SteamId);
            }
            catch (Exception e) { Log("init_exc " + e.GetType().Name + ": " + e.Message); }
        }

        // ============================================================ transport

        private void OnSessionRequest(SteamNetworkingMessagesSessionRequest_t r)
        {
            try
            {
                ulong remote = ((ulong)r.m_identityRemote.m_reserved1 << 32) | r.m_identityRemote.m_reserved0;
                if (remote == 0) return;
                bool ok = false;
                IntPtr id = Marshal.AllocHGlobal(136);
                try
                {
                    Native.Identity_Clear(id);
                    Native.Identity_SetSteamID64(id, remote);
                    ok = Native.Msg_AcceptSessionWithUser(_msgs, id);
                }
                finally { Marshal.FreeHGlobal(id); }
                Log("session_req peer=" + ShortId(remote) + " ok=" + ok);
            }
            catch (Exception e) { Log("session_req_exc " + e.GetType().Name + ": " + e.Message); }
        }

        private void PumpIncoming()
        {
            if (_msgs == IntPtr.Zero) return;
            int n = 0;
            try { n = Native.Msg_ReceiveMessagesOnChannel(_msgs, Channel, _msgPtrs, _msgPtrs.Length); } catch { return; }
            if (n <= 0) return;
            for (int i = 0; i < n && i < _msgPtrs.Length; i++)
            {
                IntPtr m = _msgPtrs[i];
                _msgPtrs[i] = IntPtr.Zero;
                if (m == IntPtr.Zero) continue;
                try
                {
                    int size = Marshal.ReadInt32(m, 8);
                    IntPtr data = Marshal.ReadIntPtr(m, 0);
                    ulong from = Native.Identity_GetSteamID64(m + 0x10);
                    int copy = Math.Max(0, Math.Min(size, 65536));
                    byte[] buf = new byte[copy];
                    if (copy > 0) Marshal.Copy(data, buf, 0, copy);
                    string text = Encoding.UTF8.GetString(buf);
                    Dispatch(from, text);
                }
                catch (Exception e) { Log("rx_exc " + e.GetType().Name + ": " + e.Message); }
                finally { try { Native.Message_Release(m); } catch { } }
            }
        }

        internal int SendTo(ulong peer, string json)
        {
            if (_msgs == IntPtr.Zero || peer == 0) return -1;
            IntPtr id = IntPtr.Zero, buf = IntPtr.Zero;
            try
            {
                id = Marshal.AllocHGlobal(136);
                Native.Identity_Clear(id);
                Native.Identity_SetSteamID64(id, peer);
                byte[] b = Encoding.UTF8.GetBytes(json);
                buf = Marshal.AllocHGlobal(b.Length);
                Marshal.Copy(b, 0, buf, b.Length);
                return Native.Msg_SendMessageToUser(_msgs, id, buf, (uint)b.Length, Reliable, Channel);
            }
            catch { return -2; }
            finally
            {
                if (id != IntPtr.Zero) Marshal.FreeHGlobal(id);
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            }
        }

        // ============================================================ presence

        private void AddPresence(JObj j, PresenceInfo p)
        {
            j.S("s", p.State);
            if (p.State == "in_room_public")
                j.N("host", p.Host ? 1 : 0).N("lobby", (long)p.Lobby).S("rid", p.Rid).S("rn", p.RoomName)
                 .N("cur", p.Cur).N("max", p.Max).N("items", p.Items);
            // mod profile instead of Steam identity: self-chosen display name + avatar hash (never Steam persona / SteamID text)
            string dn = Profile != null ? (Profile.Settings.DisplayName ?? "") : "";
            if (dn.Length > 0) j.S("dn", dn);
            string ah = Profile != null ? (Profile.AvatarHash ?? "") : "";
            if (ah.Length > 0) j.S("ah", ah);
            string an = MyAvatar.GetCurrentAvatarName(Me);
            if (an.Length > 0) j.S("an", an);
        }

        private static PresenceInfo ReadPresence(Dictionary<string, string> d)
        {
            var p = new PresenceInfo();
            p.State = JFlat.G(d, "s") ?? "other";
            if (p.State == "in_room_public")
            {
                p.Host = JFlat.GL(d, "host", 0) == 1;
                p.Lobby = (ulong)JFlat.GL(d, "lobby", 0);
                p.Rid = JFlat.G(d, "rid") ?? "";
                p.RoomName = JFlat.G(d, "rn") ?? "";
                p.Cur = (int)JFlat.GL(d, "cur", 0);
                p.Max = (int)JFlat.GL(d, "max", 0);
                p.Items = (int)JFlat.GL(d, "items", 0);
            }
            return p;
        }

        internal PresenceInfo CurrentPresence()
        {
            if (Profile == null) return new PresenceInfo { State = "other" };
            return PresenceCollector.Collect(Me, Profile.Settings.ShowPublicRoom, Profile.Settings.ShowPrivateRoom, Now);
        }

        private void TickPresence(double now)
        {
            if (Profile == null) return;
            var p = CurrentPresence();
            string anNow = MyAvatar.GetCurrentAvatarName(Me) ?? "";
            if (!_presenceInit) { _presenceInit = true; _lastSent = p; _lastAn = anNow; return; }
            bool anChanged = anNow != (_lastAn ?? "");
            if (_lastSent != null && p.Key() == _lastSent.Key() && !anChanged) return;

            string from = _lastSent != null ? _lastSent.Key() : "-";
            _lastSent = p;
            if (anChanged) { Log("avatar name -> \"" + anNow + "\""); _lastAn = anNow; }
            Log("presence " + from + " -> " + p.Key());

            SendStateAll("presence");
        }

        internal void BroadcastState(string why)
        {
            if (!Ready || Profile == null) return;
            SendStateAll(why);
        }

        private void SendStateAll(string why)
        {
            var p = CurrentPresence();
            var j = new JObj().N("v", ProtoVersion).S("t", "state").S("id", MeTag);
            AddPresence(j, p);
            string payload = j.ToString();
            int cnt = 0;
            foreach (var f in Profile.Friends)
            {
                if (!f.Online) continue;
                int ret = SendTo(f.SteamId, payload);
                cnt++;
                if (ret != 1) Log("tx state -> " + ShortId(f.SteamId) + " ret=" + ret);
            }
            if (cnt > 0) Log("tx state -> online n=" + cnt + " " + why + " " + p.Key());
        }

        private void TickPing(double now)
        {
            if (Profile == null) return;
            string payload = new JObj().N("v", ProtoVersion).S("t", "ping").S("id", MeTag).ToString();
            foreach (var f in Profile.Friends) if (f.Online) SendTo(f.SteamId, payload);
        }

        // ============================================================ send helpers

        private void SendHello(ulong peer)
        {
            var p = CurrentPresence();
            var j = new JObj().N("v", ProtoVersion).S("t", "hello").S("id", MeTag);
            AddPresence(j, p);
            int ret = SendTo(peer, j.ToString());
            Log("tx hello -> " + ShortId(peer) + " ret=" + ret + " " + p.State);
        }

        private void SendStateRes(ulong peer)
        {
            var p = CurrentPresence();
            var j = new JObj().N("v", ProtoVersion).S("t", "state_res").S("id", MeTag);
            AddPresence(j, p);
            int ret = SendTo(peer, j.ToString());
            Log("tx state_res -> " + ShortId(peer) + " ret=" + ret + " " + p.State);
        }

        private void SendFriendReq(ulong target)
        {
            string dn = Profile != null ? (Profile.Settings.DisplayName ?? "") : "";
            var j = new JObj().N("v", ProtoVersion).S("t", "friend_req").S("id", MeTag);
            if (dn.Length > 0) j.S("dn", dn);
            string an = MyAvatar.GetCurrentAvatarName(Me);
            if (an.Length > 0) j.S("an", an);
            int ret = SendTo(target, j.ToString());
            Log("tx friend_req -> " + ShortId(target) + " ret=" + ret);
        }

        private void SendFriendRes(ulong peer, string res)
        {
            var j = new JObj().N("v", ProtoVersion).S("t", "friend_res").S("id", MeTag).S("res", res);
            int ret = SendTo(peer, j.ToString());
            Log("tx friend_res " + res + " -> " + ShortId(peer) + " ret=" + ret);
        }

        // ============================================================ protocol dispatch

        private void Dispatch(ulong from, string text)
        {
            var d = JFlat.Parse(text);
            if (d == null) return;
            string id = JFlat.G(d, "id") ?? "";
            if (id != TagOf(from))
            {
                Log("drop id_mismatch from=" + ShortId(from));
                return;
            }
            string t = JFlat.G(d, "t") ?? "";
            switch (t)
            {
                case "hello":
                    {
                        var f = Profile.FindFriend(from);
                        if (f == null) { Log("rx hello from non-friend " + ShortId(from)); break; }
                        ApplyFriendState(f, d);
                        Log("rx hello " + FriendLabel(f) + " " + (f.State != null ? f.State.State : "?"));
                        SendStateRes(from);
                        break;
                    }
                case "state_res":
                case "state":
                    {
                        var f = Profile.FindFriend(from);
                        if (f == null) { Log("rx " + t + " from non-friend " + ShortId(from)); break; }
                        string before = f.State != null ? f.State.Key() : "-";
                        ApplyFriendState(f, d);
                        string after = f.State != null ? f.State.Key() : "-";
                        if (before != after || t == "state_res") Log("rx " + t + " " + FriendLabel(f) + " " + after);
                        break;
                    }
                case "bye":
                    {
                        var f = Profile.FindFriend(from);
                        if (f == null) break;
                        if (f.Online) { f.Online = false; f.LastSeen = 0; Log("rx bye " + FriendLabel(f) + " -> offline"); }
                        break;
                    }
                case "ping":
                    {
                        var f = Profile.FindFriend(from);
                        if (f == null) break;
                        f.LastSeen = Now;
                        SendTo(from, new JObj().N("v", ProtoVersion).S("t", "pong").S("id", MeTag).ToString());
                        break;
                    }
                case "pong":
                    {
                        var f = Profile.FindFriend(from);
                        if (f != null) f.LastSeen = Now;
                        break;
                    }
                case "friend_req":
                    HandleFriendReq(from, JFlat.G(d, "dn") ?? "", JFlat.G(d, "an") ?? "");
                    break;
                case "friend_res":
                    HandleFriendRes(from, JFlat.G(d, "res") ?? "");
                    break;
                case "friend_del":
                    HandleFriendDel(from);
                    break;
                case "avatar_req":
                    HandleAvatarReq(from, JFlat.G(d, "h") ?? "");
                    break;
                case "avatar_data":
                    HandleAvatarData(from, d);
                    break;
                default:
                    break;
            }
        }

        private void ApplyFriendState(FriendEntry f, Dictionary<string, string> d)
        {
            f.Online = true;
            f.LastSeen = Now;
            // privacy: only the peer's self-chosen mod name + avatar hash; Steam persona ("n") is ignored
            string dn = JFlat.G(d, "dn"); if (dn == null) dn = "";
            if (dn != (f.DisplayName ?? "")) { f.DisplayName = dn; Profile.Save(); }
            string ah = JFlat.G(d, "ah"); if (ah == null) ah = "";
            if (ah != (f.AvatarHash ?? "")) { f.AvatarHash = ah; Profile.Save(); _avatarReqHash.Remove(f.SteamId); }
            string an = JFlat.G(d, "an"); if (an == null) an = "";
            if (an.Length > 0 && an != (f.AvatarName ?? "")) { f.AvatarName = an; Profile.Save(); }
            f.State = ReadPresence(d);
        }

        // ============================================================ friend requests

        private void HandleFriendReq(ulong from, string name, string avatarName)
        {
            if (from == Me) return;
            if (Profile.Blocked.Contains(from)) { Log("rx friend_req blocked_drop " + ShortId(from)); return; }
            if (Profile.FindFriend(from) != null)
            {
                // already friends: treat as re-sync
                SendFriendRes(from, "accept");
                SendHello(from);
                return;
            }
            var outg = Profile.FindOutgoing(from);
            if (outg != null && outg.Status == "pending")
            {
                // mutual add (we also sent a request) -> accept right away
                AddFriend(from, name, avatarName);
                Profile.Outgoing.Remove(outg);
                Profile.Save();
                SendFriendRes(from, "accept");
                SendHello(from);
                Toast("对方也加了你，已成为好友" + (string.IsNullOrEmpty(name) ? "" : ": " + name));
                Log("friend mutual_accept " + ShortId(from));
                return;
            }
            if (!Profile.Settings.AllowRequests)
            {
                SendFriendRes(from, "reject");
                Log("rx friend_req rejected (allowRequests=0) " + ShortId(from));
                return;
            }
            if (Profile.FindIncoming(from) != null) return; // duplicate pending — ignore silently
            Profile.Incoming.Add(new IncomingEntry { SteamId = from, Name = name ?? "", AvatarName = avatarName ?? "", At = (long)Now });
            // keep pending list bounded
            while (Profile.Incoming.Count > 20) Profile.Incoming.RemoveAt(0);
            Profile.Save();
            Toast("收到好友请求" + (string.IsNullOrEmpty(name) ? "" : ": " + name));
            Log("rx friend_req " + ShortId(from) + " name=\"" + name + "\"");
        }

        private void HandleFriendRes(ulong from, string res)
        {
            var outg = Profile.FindOutgoing(from);
            if (res == "accept")
            {
                if (Profile.FindFriend(from) == null) AddFriend(from, outg != null ? outg.Name : "");
                if (outg != null) Profile.Outgoing.Remove(outg);
                Profile.Save();
                SendHello(from);
                Toast("对方同意了好友请求");
                Log("friend accept from=" + ShortId(from));
            }
            else if (res == "reject" || res == "block")
            {
                if (res == "block")
                {
                    var fr = Profile.FindFriend(from);
                    if (fr != null)
                    {
                        Profile.Friends.Remove(fr);
                        if (RemarkEditId == from) { RemarkEditId = 0; RemarkText = ""; }
                        Profile.Save();
                        Toast("对方已将你拉黑");
                        Log("rx friend_res block from friend " + ShortId(from));
                        return;
                    }
                }
                if (outg != null && outg.Status != "rejected")
                {
                    outg.Status = "rejected";
                    outg.NextTryAt = 0;
                    Profile.Save();
                    Toast("对方拒绝了你的好友请求");
                }
                Log("friend rejected from=" + ShortId(from) + " res=" + res);
            }
        }

        private void AddFriend(ulong id, string name, string avatarName = null)
        {
            if (Profile.FindFriend(id) != null) return;
            Profile.Friends.Add(new FriendEntry { SteamId = id, DisplayName = name ?? "", AvatarName = avatarName ?? "", Remark = "", AddedAt = (long)Now });
        }

        internal static string DisplayOf(FriendEntry f)
        {
            if (f == null) return "好友";
            if (!string.IsNullOrEmpty(f.Remark)) return f.Remark;
            if (!string.IsNullOrEmpty(f.DisplayName)) return f.DisplayName;
            if (!string.IsNullOrEmpty(f.AvatarName)) return f.AvatarName;
            return "好友";
        }

        // ---- UI entry points ----

        /// <summary>Current text of the panel's "enter a friend's pairing code" input.</summary>
        internal string AddFriendText = "";

        /// <summary>Submit the pairing code typed into the panel's add-friend input (Enter in the field or clicking 添加).</summary>
        internal void SubmitAddFriendInput(string raw)
        {
            string code = (raw ?? "").Trim();
            if (code.Length == 0) { Toast("请输入配对码"); return; }
            if (!PairCode.TryDecode(code, out ulong target))
            {
                Toast("配对码无效");
                Log("add_by_code invalid");
                return;
            }
            AddFriendBySteamId(target, "");
            AddFriendText = "";
            NativePanel.ClearAddField();
        }

        internal void AddFriendBySteamId(ulong target, string nameOpt)
        {
            if (Profile == null) return;
            if (target == Me) { Toast("这是你自己的配对码"); return; }
            if (Profile.Blocked.Contains(target)) { Toast("已拉黑该用户"); return; }
            if (Profile.FindFriend(target) != null) { Toast("已经是好友"); return; }
            var outg = Profile.FindOutgoing(target);
            double now = Now;
            if (outg != null && outg.Status == "pending") { Toast("请求已发出，等待对方同意"); return; }
            if (outg != null)
            {
                // manual retry after reject / expire
                outg.Status = "pending";
                outg.Tries = 1;
                outg.SentAt = (long)now;
                outg.NextTryAt = now + 60.0;
                if (!string.IsNullOrEmpty(nameOpt)) outg.Name = nameOpt;
            }
            else
            {
                outg = new OutgoingEntry { SteamId = target, Name = nameOpt ?? "", SentAt = (long)now, Tries = 1, NextTryAt = now + 60.0, Status = "pending" };
                Profile.Outgoing.Add(outg);
            }
            Profile.Save();
            SendFriendReq(target);
            Toast("已发送好友请求");
        }

        internal void AcceptIncoming(ulong id)
        {
            if (Profile == null) return;
            var inc = Profile.FindIncoming(id);
            if (inc == null) return;
            Profile.Incoming.Remove(inc);
            if (Profile.Blocked.Contains(id)) { Profile.Save(); return; }
            AddFriend(id, inc.Name, inc.AvatarName);
            Profile.Save();
            SendFriendRes(id, "accept");
            SendHello(id);
            Toast("已同意好友请求");
            Log("friend accept_by_me " + ShortId(id));
        }

        internal void RejectIncoming(ulong id)
        {
            if (Profile == null) return;
            var inc = Profile.FindIncoming(id);
            if (inc == null) return;
            Profile.Incoming.Remove(inc);
            Profile.Save();
            SendFriendRes(id, "reject");
            Toast("已拒绝好友请求");
            Log("friend reject_by_me " + ShortId(id));
        }

        internal void BlockIncoming(ulong id)
        {
            BlockCommon(id, "incoming");
        }

        internal void BlockFriend(ulong id)
        {
            BlockCommon(id, "friend");
        }

        private void BlockCommon(ulong id, string why)
        {
            if (Profile == null) return;
            var inc = Profile.FindIncoming(id);
            if (inc != null) Profile.Incoming.Remove(inc);
            var f = Profile.FindFriend(id);
            if (f != null) Profile.Friends.Remove(f);
            var o = Profile.FindOutgoing(id);
            if (o != null) Profile.Outgoing.Remove(o);
            Profile.Blocked.Add(id);
            if (RemarkEditId == id) { RemarkEditId = 0; RemarkText = ""; }
            Profile.Save();
            SendFriendRes(id, "block");
            Toast("已拉黑");
            Log("friend block_by_me " + ShortId(id) + " src=" + why);
        }

        internal void Unblock(ulong id)
        {
            if (Profile == null) return;
            if (Profile.Blocked.Remove(id))
            {
                Profile.Save();
                Toast("已解除拉黑");
                Log("friend unblock " + ShortId(id));
            }
        }

        internal void DeleteFriend(ulong id)
        {
            if (Profile == null) return;
            var f = Profile.FindFriend(id);
            if (f == null) return;
            Profile.Friends.Remove(f);
            var o = Profile.FindOutgoing(id);
            if (o != null) Profile.Outgoing.Remove(o);
            var inc = Profile.FindIncoming(id);
            if (inc != null) Profile.Incoming.Remove(inc);
            if (RemarkEditId == id) { RemarkEditId = 0; RemarkText = ""; }
            Profile.Save();
            var j = new JObj().N("v", ProtoVersion).S("t", "friend_del").S("id", MeTag);
            int ret = SendTo(id, j.ToString());
            Log("friend delete_by_me " + ShortId(id) + " tx_ret=" + ret);
            Toast("已删除好友");
        }

        private void HandleFriendDel(ulong from)
        {
            if (Profile == null) return;
            if (Profile.Blocked.Contains(from)) return;
            var f = Profile.FindFriend(from);
            var o = Profile.FindOutgoing(from);
            var inc = Profile.FindIncoming(from);
            bool any = false;
            if (f != null) { Profile.Friends.Remove(f); any = true; }
            if (o != null) { Profile.Outgoing.Remove(o); any = true; }
            if (inc != null) { Profile.Incoming.Remove(inc); any = true; }
            if (RemarkEditId == from) { RemarkEditId = 0; RemarkText = ""; }
            if (!any) return;
            Profile.Save();
            Toast("对方已将你移出好友");
            Log("rx friend_del " + ShortId(from));
        }

        // ---- remark editing (keys handled in NativePanel) ----

        internal void BeginEditRemark(FriendEntry f)
        {
            if (f == null) return;
            RemarkEditId = f.SteamId;
            RemarkText = f.Remark ?? "";
            Log("remark edit_begin " + ShortId(f.SteamId) + " cur=\"" + RemarkText + "\" len=" + RemarkText.Length);
            NativePanel.RefreshNow(this);
        }

        internal void CancelRemark()
        {
            if (RemarkEditId != 0) Log("remark edit_cancel " + ShortId(RemarkEditId));
            RemarkEditId = 0;
            RemarkText = "";
            NativePanel.RefreshNow(this);
        }

        internal void AppendRemark(string s, bool replace)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(s))
            {
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c == '\r' || c == '\n' || c == '\t') sb.Append(' ');
                    else if (!char.IsControl(c)) sb.Append(c);
                }
            }
            string t = sb.ToString();
            if (t.Length == 0) return;
            if (replace) RemarkText = "";
            RemarkText = (RemarkText ?? "") + t;
            if (RemarkText.Length > 48) RemarkText = RemarkText.Substring(0, 48);
            Log("remark input len=" + RemarkText.Length);
        }

        internal void RemarkBackspace()
        {
            if (string.IsNullOrEmpty(RemarkText)) return;
            int n = RemarkText.Length;
            if (n >= 2 && char.IsLowSurrogate(RemarkText[n - 1]) && char.IsHighSurrogate(RemarkText[n - 2])) n -= 2;
            else n -= 1;
            RemarkText = RemarkText.Substring(0, n);
            Log("remark back len=" + RemarkText.Length);
        }

        internal void SaveRemark()
        {
            if (Profile == null) { RemarkEditId = 0; RemarkText = ""; return; }
            var f = Profile.FindFriend(RemarkEditId);
            if (f == null) { RemarkEditId = 0; RemarkText = ""; return; }
            string r = (RemarkText ?? "").Trim();
            if (r.Length > 48) r = r.Substring(0, 48);
            f.Remark = r;
            Profile.Save();
            Log("friend_remark id=" + ShortId(f.SteamId) + " remark=\"" + r + "\"");
            Toast("已保存备注: " + (string.IsNullOrEmpty(r) ? "(清空)" : r));
            RemarkEditId = 0;
            RemarkText = "";
        }

        // ============================================================ mod profile: self-chosen name (no Steam name)

        internal bool NameEditActive;
        internal string NameText = "";

        internal void BeginEditName()
        {
            if (Profile == null) return;
            NameEditActive = true;
            NameText = Profile.Settings.DisplayName ?? "";
            RemarkEditId = 0; RemarkText = "";
            Log("name edit_begin len=" + NameText.Length);
            NativePanel.RefreshNow(this);
        }

        internal void CancelNameEdit()
        {
            if (NameEditActive) Log("name edit_cancel");
            NameEditActive = false;
            NameText = "";
            NativePanel.RefreshNow(this);
        }

        internal void AppendName(string s)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(s))
            {
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c == '\r' || c == '\n' || c == '\t') sb.Append(' ');
                    else if (!char.IsControl(c)) sb.Append(c);
                }
            }
            string t = sb.ToString();
            if (t.Length == 0) return;
            NameText = (NameText ?? "") + t;
            if (NameText.Length > 24) NameText = NameText.Substring(0, 24);
            Log("name input len=" + NameText.Length);
        }

        internal void NameBackspace()
        {
            if (string.IsNullOrEmpty(NameText)) return;
            int n = NameText.Length;
            if (n >= 2 && char.IsLowSurrogate(NameText[n - 1]) && char.IsHighSurrogate(NameText[n - 2])) n -= 2;
            else n -= 1;
            NameText = NameText.Substring(0, n);
            Log("name back len=" + NameText.Length);
        }

        internal void SaveName()
        {
            if (Profile == null) { NameEditActive = false; NameText = ""; return; }
            string n = (NameText ?? "").Trim();
            if (n.Length > 24) n = n.Substring(0, 24);
            Profile.Settings.DisplayName = n;
            Profile.Save();
            NameEditActive = false; NameText = "";
            Log("profile name_set len=" + n.Length);
            Toast("已保存名字: " + (string.IsNullOrEmpty(n) ? "(清空)" : n));
            BroadcastState("name");
        }

        // ============================================================ mod profile: avatar (default = in-game avatar thumbnail, optional custom)

        private byte[] _myAvatarBytes;
        private string _myAvatarHash = "";
        private string _myAvatarKey = "";
        private double _nextAvatarTick;
        private readonly Dictionary<ulong, string> _avatarReqHash = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, double> _avatarReqAt = new Dictionary<ulong, double>();
        private sealed class AvatarAsm { public int Total; public string[] Parts; public int Got; public double At; }
        private readonly Dictionary<string, AvatarAsm> _avatarAsm = new Dictionary<string, AvatarAsm>();
        private const int AvatarChunkRaw = 2400;

        internal byte[] MyAvatarBytes { get { return _myAvatarBytes; } }
        private string CustomAvatarPath { get { return Path.Combine(Profile.Dir, "avatar_custom.jpg"); } }
        internal bool HasCustomAvatar { get { try { return Profile != null && File.Exists(CustomAvatarPath); } catch { return false; } } }

        /// <summary>Recompute my avatar bytes/hash: custom picture if present, otherwise the current in-game avatar thumbnail.</summary>
        internal void RefreshMyAvatar(bool force, bool broadcast)
        {
            if (Profile == null) return;
            try
            {
                byte[] jpg = null; string key = ""; string hash = "";
                if (File.Exists(CustomAvatarPath))
                {
                    byte[] raw = null;
                    try { raw = File.ReadAllBytes(CustomAvatarPath); } catch { }
                    if (raw != null && raw.Length > 0)
                    {
                        key = "custom|" + raw.Length + "|" + File.GetLastWriteTimeUtc(CustomAvatarPath).Ticks;
                        if (!force && key == _myAvatarKey && _myAvatarBytes != null) return;
                        jpg = raw; hash = MyAvatar.Hash12(raw);
                    }
                }
                if (jpg == null)
                {
                    string gkey = "";
                    string path = MyAvatar.GetGameThumb(Me, out gkey);
                    if (!string.IsNullOrEmpty(path))
                    {
                        key = "game|" + gkey;
                        if (!force && key == _myAvatarKey && _myAvatarBytes != null) return;
                        try
                        {
                            byte[] raw = File.ReadAllBytes(path);
                            jpg = MyAvatar.ShrinkToJpeg(raw, MyAvatar.NetSize, MyAvatar.NetQuality);
                        }
                        catch { }
                        if (jpg != null && jpg.Length > 0) hash = MyAvatar.Hash12(jpg);
                    }
                    else if (!force && _myAvatarKey == "none") return;
                }
                if (jpg == null || jpg.Length == 0) { key = "none"; jpg = null; hash = ""; }
                bool changed = !string.Equals(hash ?? "", _myAvatarHash ?? "", StringComparison.Ordinal);
                _myAvatarKey = key; _myAvatarBytes = jpg; _myAvatarHash = hash ?? "";
                if ((Profile.AvatarHash ?? "") != _myAvatarHash) { Profile.AvatarHash = _myAvatarHash; Profile.Save(); }
                if (changed || force)
                {
                    Log("profile avatar hash=" + (_myAvatarHash.Length > 0 ? _myAvatarHash.Substring(0, Math.Min(8, _myAvatarHash.Length)) : "none") +
                        " bytes=" + (jpg != null ? jpg.Length : 0) + " src=" + (key.StartsWith("custom") ? "custom" : (key == "none" ? "none" : "game")));
                    if (changed && broadcast) BroadcastState("avatar");
                }
            }
            catch (Exception e) { Log("avatar_refresh_exc " + e.GetType().Name); }
        }

        /// <summary>Open the Windows file picker and set the chosen image as custom avatar.</summary>
        internal void PickAvatarFile()
        {
            if (!Ready || Profile == null) return;
            string p = null;
            try { p = WinDialog.PickImageFile("选择头像图片"); } catch { }
            if (string.IsNullOrEmpty(p)) { Log("avatar pick cancelled"); return; }
            Log("avatar pick file len=" + p.Length);
            SetCustomAvatarFromText(p);
        }

        internal void SetCustomAvatarFromText(string text)
        {
            if (!Ready || Profile == null) return;
            string p = (text ?? "").Trim().Trim('"');
            if (p.Length == 0) { Toast("剪贴板里没有图片文件路径"); return; }
            try
            {
                if (!File.Exists(p)) { Toast("找不到图片文件（先复制图片文件路径）"); return; }
                byte[] raw = File.ReadAllBytes(p);
                byte[] jpg = MyAvatar.ShrinkToJpeg(raw, MyAvatar.NetSize, MyAvatar.NetQuality);
                if (jpg == null || jpg.Length == 0) { Toast("图片无法读取"); return; }
                File.WriteAllBytes(CustomAvatarPath, jpg);
                _myAvatarKey = "";
                RefreshMyAvatar(true, true);
                Toast("头像已更新");
                Log("profile avatar custom set bytes=" + jpg.Length);
            }
            catch (Exception e) { Toast("设置头像失败"); Log("avatar_set_exc " + e.GetType().Name); }
        }

        internal void ClearCustomAvatar()
        {
            if (Profile == null) return;
            try { if (File.Exists(CustomAvatarPath)) File.Delete(CustomAvatarPath); } catch { }
            _myAvatarKey = "";
            RefreshMyAvatar(true, true);
            Toast("已恢复游戏头像");
            Log("profile avatar custom cleared");
        }

        private void SendAvatarChunks(ulong peer)
        {
            byte[] raw = _myAvatarBytes; string hash = _myAvatarHash ?? "";
            if (raw == null || raw.Length == 0 || hash.Length == 0) return;
            int total = (raw.Length + AvatarChunkRaw - 1) / AvatarChunkRaw;
            for (int i = 0; i < total; i++)
            {
                int off = i * AvatarChunkRaw;
                int cnt = Math.Min(AvatarChunkRaw, raw.Length - off);
                string b64 = Convert.ToBase64String(raw, off, cnt);
                var j = new JObj().N("v", ProtoVersion).S("t", "avatar_data").S("id", MeTag).S("h", hash).N("i", i).N("n", total).S("d", b64);
                int ret = SendTo(peer, j.ToString());
                if (ret != 1) Log("tx avatar_data -> " + ShortId(peer) + " chunk=" + i + "/" + total + " ret=" + ret);
            }
            Log("tx avatar_data -> " + ShortId(peer) + " chunks=" + total + " bytes=" + raw.Length);
        }

        private void HandleAvatarReq(ulong from, string h)
        {
            if (Profile == null) return;
            if (Profile.FindFriend(from) == null) return;
            if (string.IsNullOrEmpty(h) || h != (_myAvatarHash ?? "") || _myAvatarBytes == null) return;
            SendAvatarChunks(from);
        }

        private void HandleAvatarData(ulong from, Dictionary<string, string> d)
        {
            if (Profile == null) return;
            var f = Profile.FindFriend(from);
            if (f == null) return;
            string h = JFlat.G(d, "h") ?? "";
            if (h.Length == 0 || h != (f.AvatarHash ?? "")) return;
            int total = (int)JFlat.GL(d, "n", 0), idx = (int)JFlat.GL(d, "i", -1);
            string b64 = JFlat.G(d, "d") ?? "";
            if (total <= 0 || total > 64 || idx < 0 || idx >= total || b64.Length == 0 || b64.Length > 8192) return;
            string key = from.ToString(CultureInfo.InvariantCulture) + "|" + h;
            AvatarAsm a;
            if (!_avatarAsm.TryGetValue(key, out a) || a == null || a.Total != total) { a = new AvatarAsm { Total = total, Parts = new string[total] }; _avatarAsm[key] = a; }
            if (a.Parts[idx] == null) { a.Parts[idx] = b64; a.Got++; }
            a.At = Now;
            if (a.Got < total) return;
            _avatarAsm.Remove(key);
            try
            {
                var sb = new StringBuilder();
                for (int i = 0; i < total; i++) sb.Append(a.Parts[i]);
                byte[] jpg = Convert.FromBase64String(sb.ToString());
                if (jpg == null || jpg.Length == 0) return;
                Directory.CreateDirectory(Profile.AvatarDir);
                File.WriteAllBytes(Profile.FriendAvatarPath(from), jpg);
                File.WriteAllText(Profile.FriendAvatarHashPath(from), h);
                Log("rx avatar_data from=" + ShortId(from) + " bytes=" + jpg.Length + " hash=" + h.Substring(0, Math.Min(8, h.Length)));
            }
            catch (Exception e) { Log("avatar_save_exc " + e.GetType().Name); }
        }

        private void TickAvatar(double now)
        {
            if (Profile == null) return;
            RefreshMyAvatar(false, true);
            if (now < _nextAvatarTick) return;
            _nextAvatarTick = now + 1.5;
            for (int i = 0; i < Profile.Friends.Count; i++)
            {
                var f = Profile.Friends[i];
                if (!f.Online) continue;
                string ah = f.AvatarHash ?? "";
                if (ah.Length == 0) continue;
                try
                {
                    string hp = Profile.FriendAvatarHashPath(f.SteamId);
                    if (File.Exists(hp) && File.Exists(Profile.FriendAvatarPath(f.SteamId)))
                    {
                        string have = "";
                        try { have = File.ReadAllText(hp).Trim(); } catch { }
                        if (have == ah) continue;
                    }
                }
                catch { }
                string prev; double at;
                if (_avatarReqHash.TryGetValue(f.SteamId, out prev) && prev == ah && _avatarReqAt.TryGetValue(f.SteamId, out at) && now - at < 8.0) continue;
                _avatarReqHash[f.SteamId] = ah; _avatarReqAt[f.SteamId] = now;
                var j = new JObj().N("v", ProtoVersion).S("t", "avatar_req").S("id", MeTag).S("h", ah);
                SendTo(f.SteamId, j.ToString());
                Log("tx avatar_req -> " + ShortId(f.SteamId));
            }
        }

        // ============================================================ text input (Input System text + IME) & edit flag

        private Action<char> _onTextInput;
        private Action<IMECompositionString> _onIme;
        private bool _inputHooked;
        private bool _textInputAlive;   // true once the Input System delivers text/IME events
        private string _imeComp = "";
        private IVariableSetter<IsEdittingInputFiledVariable> _editFlagSetter;
        private bool _editFlagResolved;
        private bool _editFlagOn;
        private bool _editFlagFailedLogged;

        internal bool TextInputAlive { get { return _textInputAlive; } }

        private void EnsureTextInputHooked()
        {
            if (_inputHooked) return;
            try
            {
                var kb = Keyboard.current;
                if (kb == null) return;
                _onTextInput = OnSysTextInput;
                _onIme = OnSysIme;
                _pendingIme = ""; _imeComp = "";
                // il2cpp interop exposes the add/remove accessors (events are not generated as C# events)
                kb.add_onTextInput(_onTextInput);
                kb.add_onIMECompositionChange(_onIme);
                _inputHooked = true;
                Log("textinput hooked");
            }
            catch (Exception e) { Log("textinput hook_exc " + e.GetType().Name + ": " + e.Message); }
        }

        private double _pendingImeAt, _textAt;
        private string _pendingIme = "";

        private void OnSysTextInput(char c)
        {
            try
            {
                // native TMP_InputField handles keyboard + IME itself (ignore the fallback hook while a template exists,
                // otherwise characters typed in the short gap before the field is built get inserted twice)
                if (NativePanel.HasNativeField || NativePanel.HasTemplate) return;
                if (NameEditActive || RemarkEditId != 0)
                {
                    _textInputAlive = true;
                    _textAt = Now;
                    _pendingIme = ""; // committed text arrived via text input; drop any pending IME fallback
                    OnEditChar(c);
                }
            }
            catch { }
        }

        private void OnEditChar(char c)
        {
            // Backspace / Enter / Esc / Ctrl+V stay on the key-state path in NativePanel.HandleKeys (avoid double handling)
            if (char.IsControl(c)) return;
            if (NameEditActive) AppendName(c.ToString()); else AppendRemark(c.ToString(), false);
        }

        private void OnSysIme(IMECompositionString s)
        {
            try
            {
                if (NativePanel.HasNativeField || NativePanel.HasTemplate) return; // native TMP_InputField handles IME itself
                if (!(NameEditActive || RemarkEditId != 0)) return;
                string cur = "";
                try { cur = s.ToString() ?? ""; } catch { }
                if (cur.Length == 0)
                {
                    // composition finished: normally the committed characters arrive via onTextInput right after this;
                    // keep the last composition text as a short-lived fallback in case no text input follows.
                    if (!string.IsNullOrEmpty(_imeComp))
                    {
                        _pendingIme = _imeComp;
                        _pendingImeAt = Now;
                        Log("textinput ime_end len=" + _imeComp.Length);
                    }
                }
                else
                {
                    _imeComp = cur;
                    _textInputAlive = true;
                }
            }
            catch { }
        }

        private void TickTextInput(double now)
        {
            bool editing = NameEditActive || RemarkEditId != 0 || NativePanel.AddFieldFocused;
            if (editing)
            {
                SetEditFlag(true);
                if (NativePanel.HasNativeField || NativePanel.HasTemplate)
                {
                    // The game's own TMP_InputField (cloned from a native field) handles keyboard + IME itself.
                    // Never call Input System's Keyboard.SetIMEEnabled here: TMP drives the OS IME via its own path, and
                    // toggling SetIMEEnabled on top of it crashed textinputframework.dll (0xc0000005 in textinputframework.dll,
                    // two crash dumps on 2026-12-18 15:25:21 / 15:26:49, right after our "textinput ime_on" log).
                    _imeComp = ""; _pendingIme = "";
                    return;
                }
                // Emergency fallback only (no native field template available at all): ASCII characters via Input System text events.
                EnsureTextInputHooked();
                return;
            }
            _imeComp = ""; _pendingIme = "";
            if (_editFlagOn) SetEditFlag(false);
        }

        /// <summary>Set the game's own "editing input field" variable so game hotkeys (camera/emote shortcuts...) are suppressed while we edit.</summary>
        private void SetEditFlag(bool on)
        {
            if (_editFlagOn == on) return;
            try
            {
                if (!_editFlagResolved)
                {
                    _editFlagResolved = true;
                    var r = ResolveFromDi(typeof(IVariableSetter<IsEdittingInputFiledVariable>), Now);
                    if (r != null)
                    {
                        var ob = r as Il2CppObjectBase;
                        _editFlagSetter = ob != null ? ob.TryCast<IVariableSetter<IsEdittingInputFiledVariable>>() : null;
                    }
                    Log("textinput editflag_resolve setter=" + (_editFlagSetter != null ? 1 : 0));
                }
                if (_editFlagSetter == null)
                {
                    if (!_editFlagFailedLogged) { _editFlagFailedLogged = true; Log("textinput editflag_missing"); }
                    return;
                }
                _editFlagSetter.Set(new IsEdittingInputFiledVariable(on));
                _editFlagOn = on;
                Log("textinput editflag=" + (on ? 1 : 0));
            }
            catch (Exception e)
            {
                if (!_editFlagFailedLogged) { _editFlagFailedLogged = true; Log("textinput editflag_exc " + e.GetType().Name + ": " + e.Message); }
            }
        }

        // ============================================================ periodic

        private void TickRequests(double now)
        {
            if (Profile == null) return;
            bool dirty = false;

            // prune incoming older than 7 days
            for (int i = Profile.Incoming.Count - 1; i >= 0; i--)
            {
                if (now - Profile.Incoming[i].At > 7 * 86400.0)
                {
                    Profile.Incoming.RemoveAt(i);
                    dirty = true;
                }
            }
            // outgoing retries: sends at t0, +60s, +360s; expires after +1800s more
            foreach (var o in Profile.Outgoing)
            {
                if (o.Status != "pending") continue;
                if (now < o.NextTryAt) continue;
                if (o.Tries >= 3)
                {
                    o.Status = "expired";
                    dirty = true;
                    AddEvent("好友请求超时无响应");
                    Log("friend_req expired " + ShortId(o.SteamId));
                    continue;
                }
                SendFriendReq(o.SteamId);
                o.Tries++;
                o.NextTryAt = now + (o.Tries == 2 ? 300.0 : 1800.0);
                dirty = true;
                Log("friend_req retry#" + o.Tries + " -> " + ShortId(o.SteamId));
            }
            if (dirty) Profile.Save();

            // liveness: any message from a friend resets LastSeen; offline when silent too long
            int ping = Profile.Settings.PingSeconds;
            double timeout = ping > 0 ? Math.Max(120.0, ping * 2.0 + 30.0) : 0.0;
            if (timeout > 0)
            {
                foreach (var f in Profile.Friends)
                {
                    if (f.Online && f.LastSeen > 0 && now - f.LastSeen > timeout)
                    {
                        f.Online = false;
                        Log("friend timeout -> offline " + ShortId(f.SteamId));
                    }
                }
            }
        }

        // ============================================================ room join / dev commands

        // ---- DI container access (Zenject) for the game's native request pushers ----
        private static readonly List<object> _diContainers = new List<object>();
        private static double _nextDiRefresh;

        private static IntPtr PtrOf(object o)
        {
            try { return o is Il2CppObjectBase ob ? ob.Pointer : IntPtr.Zero; } catch { return IntPtr.Zero; }
        }

        private static void EnsureContainers(double now, bool force)
        {
            if (!force && now < _nextDiRefresh) return;
            _nextDiRefresh = now + 5.0;
            var list = new List<object>();
            try
            {
                var pc = ProjectContext.Instance;
                if (pc != null)
                {
                    var c = pc.Container;
                    if (c != null) list.Add(c);
                }
            }
            catch { }
            try
            {
                var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(SceneContext)));
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var o = arr[i];
                        if (o == null) continue;
                        var sc = o.TryCast<SceneContext>();
                        if (sc == null) continue;
                        DiContainer c = null;
                        try { c = sc.Container; } catch { }
                        if (c == null) continue;
                        IntPtr p = PtrOf(c);
                        bool dup = false;
                        for (int k = 0; k < list.Count; k++) { if (PtrOf(list[k]) == p) { dup = true; break; } }
                        if (!dup) list.Add(c);
                    }
                }
            }
            catch { }
            _diContainers.Clear();
            _diContainers.AddRange(list);
        }

        private object ResolveFromDi(Type ifaceType, double now)
        {
            try
            {
                EnsureContainers(now, false);
                Il2CppSystem.Type ilType = Il2CppType.From(ifaceType);
                if (ilType == null) return null;
                for (int i = 0; i < _diContainers.Count; i++)
                {
                    try
                    {
                        var dc = _diContainers[i] as DiContainer;
                        if (dc == null) continue;
                        var r = dc.Resolve(ilType);
                        if (r != null) return r;
                    }
                    catch { }
                }
            }
            catch (Exception e) { Log("di_resolve_exc " + e.GetType().Name + ": " + e.Message); }
            return null;
        }

        /// <summary>Current avatar slot id used for joining / creating a multi-room (same value as the game's own join flow; 0 = first slot fallback).</summary>
        private int MyJoinAvatarId()
        {
            try
            {
                int slot = MyAvatar.GetCurrentSlotId(Me);
                if (slot >= 0) return slot;
            }
            catch { }
            return 0;
        }

        private bool PushCloseAndJoin(ulong lobbyId)
        {
            try
            {
                string ls = lobbyId.ToString(CultureInfo.InvariantCulture);
                int av = MyJoinAvatarId();
                var req = MoveToRoomMultiSceneRequest.RequestAsJoiner(ls, av, -1);
                var cj = new CloseAndJoinMultiRoomRequest(req);
                var pusher = ResolveFromDi(typeof(IRequestPusher<CloseAndJoinMultiRoomRequest>), Now);
                if (pusher == null) { Log("push_closejoin pusher=null containers=" + _diContainers.Count); return false; }
                var ob = pusher as Il2CppObjectBase;
                var typed = ob != null ? ob.TryCast<IRequestPusher<CloseAndJoinMultiRoomRequest>>() : null;
                if (typed == null) { Log("push_closejoin cast=null raw=" + pusher.GetType().Name); return false; }
                typed.PushRequest(cj);
                Log("push_closejoin ok lobby=" + ls + " avatarId=" + av);
                return true;
            }
            catch (Exception e) { Log("push_closejoin_exc " + e.GetType().Name + ": " + e.Message); return false; }
        }

        private bool PushMoveToRoomMulti(ulong lobbyId)
        {
            try
            {
                string ls = lobbyId.ToString(CultureInfo.InvariantCulture);
                int av = MyJoinAvatarId();
                var req = MoveToRoomMultiSceneRequest.RequestAsJoiner(ls, av, -1);
                var pusher = ResolveFromDi(typeof(IRequestPusher<MoveToRoomMultiSceneRequest>), Now);
                if (pusher == null) { Log("push_movemulti pusher=null containers=" + _diContainers.Count); return false; }
                var ob = pusher as Il2CppObjectBase;
                var typed = ob != null ? ob.TryCast<IRequestPusher<MoveToRoomMultiSceneRequest>>() : null;
                if (typed == null) { Log("push_movemulti cast=null raw=" + pusher.GetType().Name); return false; }
                typed.PushRequest(req);
                Log("push_movemulti ok lobby=" + ls + " avatarId=" + av);
                return true;
            }
            catch (Exception e) { Log("push_movemulti_exc " + e.GetType().Name + ": " + e.Message); return false; }
        }

        internal void JoinLobbyById(string lobbyId)
        {
            if (string.IsNullOrEmpty(lobbyId)) { Toast("房间ID为空"); return; }
            if (!ulong.TryParse(lobbyId, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong lid) || lid == 0) { Toast("房间ID无效"); return; }
            // 1) native flow: CloseAndJoinMultiRoomRequest (blocked check + push MoveToRoomMultiSceneRequest)
            if (PushCloseAndJoin(lid)) { Toast("正在加入房间…"); return; }
            // 2) push MoveToRoomMultiSceneRequest directly; MoveToRoomMultiProcessProvider does the join + room data download itself
            if (PushMoveToRoomMulti(lid)) { Toast("正在加入房间…"); return; }
            Toast("加入房间失败");
        }

        internal void JoinFriendRoom(ulong friendId)
        {
            var f = Profile != null ? Profile.FindFriend(friendId) : null;
            if (f == null || f.State == null || f.State.State != "in_room_public" || f.State.Lobby == 0) { Toast("好友当前不在公开房间"); return; }
            if (PresenceCollector.MyCurrentLobby() == f.State.Lobby) { Toast("你们已经在同一个房间了"); return; }
            JoinLobbyById(f.State.Lobby.ToString(CultureInfo.InvariantCulture));
        }

        private double _nextCmd;
        private void TickDevCmd(double now)
        {
            if (now < _nextCmd) return;
            _nextCmd = now + 0.5;
            try
            {
                string p = Path.Combine(DataDir, "cmd.txt");
                if (!File.Exists(p)) return;
                string[] lines;
                try { lines = File.ReadAllLines(p); } catch { return; }
                try { File.Delete(p); } catch { }
                foreach (string raw in lines)
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0) continue;
                    string[] parts = line.Split(new[] { ' ' }, 2);
                    string cmd = parts[0].ToLowerInvariant();
                    Log("dev_cmd " + cmd);
                    string arg = parts.Length > 1 ? parts[1].Trim() : "";
                    switch (cmd)
                    {
                        case "verbose":
                            Verbose = (arg == "1" || arg == "on" || arg == "true");
                            Log("verbose=" + (Verbose ? 1 : 0));
                            break;
                        case "create_room": DevCreateRoom(arg); break;
                        case "leave_room": DevLeaveRoom(); break;
                        case "join": JoinLobbyById(arg); break;
                        case "panel": NativePanel.Toggle(this, "devcmd"); break;
                        case "open_panel": NativePanel.Open(this, "devcmd"); break;
                        case "close_panel": NativePanel.Close(this, "devcmd"); break;
                        case "nui_info": NativePanel.LogState(this); break;
                        case "set_name":
                            if (Profile != null) { Profile.Settings.DisplayName = (arg ?? "").Trim(); Profile.Save(); BroadcastState("name"); Log("dev name_set len=" + Profile.Settings.DisplayName.Length); }
                            break;
                        case "avatar": SetCustomAvatarFromText(arg); break;
                        case "clear_avatar": ClearCustomAvatar(); break;
                        case "avatar_info":
                            Log("avatar info myhash=" + (_myAvatarHash ?? "") + " bytes=" + (_myAvatarBytes != null ? _myAvatarBytes.Length : 0) + " custom=" + (HasCustomAvatar ? 1 : 0) + " name=" + ((Profile != null && Profile.Settings.DisplayName != null) ? Profile.Settings.DisplayName : ""));
                            break;
                        case "add_friend":
                            if (ulong.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong afid)) { AddFriendBySteamId(afid, ""); }
                            else Log("dev_cmd add_friend bad_arg " + arg);
                            break;
                        case "accept_all":
                            for (int i = Profile.Incoming.Count - 1; i >= 0; i--) AcceptIncoming(Profile.Incoming[i].SteamId);
                            Log("dev_cmd accept_all done");
                            break;
                        case "dump_join_ui": NativeUi.DumpJoinUi(this, 8, 300); break;
                        case "dump_tree":
                            {
                                string[] pp = arg.Split(new[] { ' ' }, 2);
                                string tn = pp.Length > 0 ? pp[0] : "";
                                int td = 12;
                                if (pp.Length > 1) int.TryParse(pp[1], out td);
                                if (tn.Length > 0) NativeUi.DumpSubtree(this, tn, td, 700);
                                else Log("dev_cmd dump_tree bad_arg");
                                break;
                            }
                        default: Log("dev_cmd unknown " + cmd); break;
                    }
                }
            }
            catch (Exception e) { Log("dev_cmd_exc " + e.GetType().Name + ": " + e.Message); }
        }

        // native room creation: MoveToRoomMultiSceneRequest.RequestAsOwner -> MoveToRoomMultiProcessProvider
        // (uploads room data to workshop, creates lobby with full data, loads S_RoomMultiScene)
        private bool PushMoveToRoomMultiOwner(string lobbyName)
        {
            try
            {
                var lTags = new Il2CppSystem.Collections.Generic.List<string>();
                var lOff = new Il2CppSystem.Collections.Generic.List<int>();
                var eTags = lTags.TryCast<Il2CppSystem.Collections.Generic.IEnumerable<string>>();
                var eOff = lOff.TryCast<Il2CppSystem.Collections.Generic.IEnumerable<int>>();
                int av = MyJoinAvatarId();
                var req = MoveToRoomMultiSceneRequest.RequestAsOwner(lobbyName, "", 8, true, false,
                    LobbyCloseMode.WhenAllPlayersLeft, av, GraffitiPermissions.AnyoneOpen, 0, TextChatPermissions.AnyoneOpen, 0,
                    eOff, eTags, false);
                var pusher = ResolveFromDi(typeof(IRequestPusher<MoveToRoomMultiSceneRequest>), Now);
                if (pusher == null) { Log("push_owner pusher=null containers=" + _diContainers.Count); return false; }
                var ob = pusher as Il2CppObjectBase;
                var typed = ob != null ? ob.TryCast<IRequestPusher<MoveToRoomMultiSceneRequest>>() : null;
                if (typed == null) { Log("push_owner cast=null raw=" + pusher.GetType().Name); return false; }
                typed.PushRequest(req);
                Log("push_owner ok name=" + lobbyName + " avatarId=" + av);
                return true;
            }
            catch (Exception e) { Log("push_owner_exc " + e.GetType().Name + ": " + e.Message); return false; }
        }

        private void DevCreateRoom(string nameOpt)
        {
            try
            {
                string lobbyName = string.IsNullOrEmpty(nameOpt) ? "FR room" : nameOpt;
                if (PushMoveToRoomMultiOwner(lobbyName)) { Toast("正在创建房间…"); return; }
                Log("dev_create owner_push failed name=" + lobbyName);
            }
            catch (Exception e) { Log("dev_create_exc " + e.GetType().Name + ": " + e.Message); }
        }

        private void DevLeaveRoom()
        {
            try
            {
                var mgr = PresenceCollector.GetManager();
                if (mgr == null) { Log("dev_leave mgr=null"); return; }
                mgr.LeaveRoom();
                Log("dev_leave called");
            }
            catch (Exception e) { Log("dev_leave_exc " + e.GetType().Name + ": " + e.Message); }
        }

        // ============================================================ UI text

        internal static string FriendLabel(FriendEntry f)
        {
            return DisplayOf(f);
        }

        internal static string StateText(FriendEntry f)
        {
            if (!f.Online) return "离线";
            var s = f.State;
            if (s == null) return "在线";
            switch (s.State)
            {
                case "in_room_public":
                    return (s.Host ? "房主" : "客机") + " · 公开房「" + s.RoomName + "」 " + s.Cur + "/" + s.Max;
                case "in_room_private":
                    return "在私人房间";
                case "editing":
                    return "正在编辑房间";
                case "own_room":
                    return "在自己的房间";
                case "home":
                    return "在主界面";
                default:
                    return "在线";
            }
        }
    }
}
