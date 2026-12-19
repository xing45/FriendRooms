using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppInterop.Runtime;
using Il2CppProject.NetWork;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FriendRooms
{
    /// <summary>What we tell friends about our current activity. From data-probe: SteamNetworkSessionManager + scenes.</summary>
    internal sealed class PresenceInfo
    {
        public string State = "other"; // home | own_room | editing | in_room_public | in_room_private | other
        public bool Host;
        public ulong Lobby;
        public string Rid = "";
        public string RoomName = "";
        public int Cur, Max, Items;

        public string Key()
        {
            if (State == "in_room_public")
                return State + "|" + (Host ? "1" : "0") + "|" + Lobby + "|" + Rid + "|" + RoomName + "|" + Cur + "|" + Max + "|" + Items;
            return State;
        }
    }

    internal static class PresenceCollector
    {
        private static SteamNetworkSessionManager _mgr;
        private static double _nextScan;
        private static readonly HashSet<string> _scenes = new HashSet<string>();

        /// <summary>Lobby id of the multi-room we are currently in (0 if not in any joined multi-room).</summary>
        public static ulong MyCurrentLobby()
        {
            try
            {
                var mgr = GetManager();
                if (mgr == null) return 0;
                var rp = mgr.IsJoinedRoom;
                if (rp == null || !rp.CurrentValue) return 0;
                var cid = mgr.GetCurrentLobbyId();
                return cid.m_SteamID;
            }
            catch { return 0; }
        }

        public static SteamNetworkSessionManager GetManager()
        {
            try
            {
                if (_mgr == null) Scan(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
            }
            catch { }
            return _mgr;
        }

        public static PresenceInfo Collect(ulong me, bool showPublic, bool showPrivate, double now)
        {
            var p = new PresenceInfo();
            bool joined = false;
            try
            {
                if (_mgr == null || now >= _nextScan) Scan(now);
                if (_mgr != null)
                {
                    var rp = _mgr.IsJoinedRoom;
                    if (rp != null) joined = rp.CurrentValue;
                }
            }
            catch { _mgr = null; }

            if (joined && _mgr != null)
            {
                try
                {
                    bool pub = _mgr.GetIsPublicRoom();
                    if (!pub)
                    {
                        p.State = showPrivate ? "in_room_private" : "other";
                        return p;
                    }
                    if (!showPublic) { p.State = "in_room_private"; return p; }

                    var cid = _mgr.GetCurrentLobbyId();
                    ulong lobby = cid.m_SteamID;
                    if (lobby == 0) { p.State = "other"; return p; }
                    string ls = lobby.ToString(CultureInfo.InvariantCulture);
                    string meStr = me.ToString(CultureInfo.InvariantCulture);
                    var rid = _mgr.GetCurrentMultiUserRoomId();

                    p.State = "in_room_public";
                    p.Lobby = lobby;
                    p.Rid = rid != null ? (rid.Value ?? "") : "";
                    p.Host = (_mgr.GetCurrentRoomOwnerId() ?? "") == meStr;
                    p.RoomName = _mgr.GetRoomLobbyName(ls) ?? "";
                    p.Cur = _mgr.GetRoomCurrentPlayerCount();
                    p.Max = _mgr.GetRoomMaxPlayer(ls);
                    p.Items = _mgr.GetRoomItemCount(ls);
                    return p;
                }
                catch { _mgr = null; p.State = "other"; return p; }
            }

            string state = "other";
            try
            {
                FillScenes();
                if (_scenes.Contains("S_RoomEditScene")) state = "editing";
                else if (_scenes.Contains("S_RoomScene")) state = "own_room";
                else if (_scenes.Contains("S_HomeScene")) state = "home";
            }
            catch { }
            p.State = state;
            return p;
        }

        private static void Scan(double now)
        {
            _nextScan = now + 3.0;
            try
            {
                var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(SteamNetworkSessionManager)));
                SteamNetworkSessionManager found = null;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var o = arr[i];
                        if (o == null) continue;
                        var m = o.TryCast<SteamNetworkSessionManager>();
                        if (m == null) continue;
                        bool ok = false;
                        try
                        {
                            var g = m.gameObject;
                            ok = g != null && !string.IsNullOrEmpty(g.scene.name);
                        }
                        catch { }
                        if (ok) { found = m; break; }
                    }
                }
                _mgr = found;
            }
            catch { _mgr = null; }
        }

        private static void FillScenes()
        {
            _scenes.Clear();
            int n = SceneManager.sceneCount;
            for (int i = 0; i < n; i++)
            {
                try
                {
                    var s = SceneManager.GetSceneAt(i);
                    string nm = s.name;
                    if (!string.IsNullOrEmpty(nm)) _scenes.Add(nm);
                }
                catch { }
            }
        }
    }
}
