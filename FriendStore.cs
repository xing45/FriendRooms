using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FriendRooms
{
    internal sealed class FriendEntry
    {
        public ulong SteamId;
        public string Name = "";          // legacy column (Steam persona no longer used)
        public string Remark = "";        // local remark (only this user sees it)
        public long AddedAt;
        public string DisplayName = "";   // peer's self-chosen mod name (sent in presence)
        public string AvatarName = "";    // peer's current in-game avatar name (sent in presence; fallback when DisplayName is empty)
        public string AvatarHash = "";    // peer's current avatar hash (sent in presence)
        // transient (not persisted)
        public bool Online;
        public double LastSeen;
        public PresenceInfo State;
    }

    internal sealed class IncomingEntry
    {
        public ulong SteamId;
        public string Name = "";
        public string AvatarName = "";
        public long At;
    }

    internal sealed class OutgoingEntry
    {
        public ulong SteamId;
        public string Name = "";
        public long SentAt;
        public int Tries;
        public double NextTryAt;
        public string Status = "pending"; // pending | rejected | expired
    }

    internal sealed class ModSettings
    {
        public bool ShowPublicRoom = true;
        public bool ShowPrivateRoom = true;
        public bool AllowRequests = true;
        public int PingSeconds = 60;
        public string DisplayName = "";   // my self-chosen mod name (replaces Steam persona in the UI / protocol)
    }

    /// <summary>
    /// Per-SteamID profile under persistentDataPath/FriendRooms/profiles/&lt;SteamID64&gt;/.
    /// "Identity exists" == friends.tsv already on disk (SteamID64 itself is the identity / pairing code).
    /// </summary>
    internal sealed class Profile
    {
        public ulong Me;
        public string Dir = "";
        public bool Existed;
        public List<FriendEntry> Friends = new List<FriendEntry>();
        public List<IncomingEntry> Incoming = new List<IncomingEntry>();
        public List<OutgoingEntry> Outgoing = new List<OutgoingEntry>();
        public HashSet<ulong> Blocked = new HashSet<ulong>();
        public ModSettings Settings = new ModSettings();
        public string AvatarHash = "";
        public byte[] AvatarPng;   // my avatar (avatar.png in profile dir)

        public string AvatarDir { get { return Path.Combine(Dir, "avatars"); } }
        public string MyAvatarPath { get { return Path.Combine(Dir, "avatar.png"); } }
        public string FriendAvatarPath(ulong id) { return Path.Combine(AvatarDir, id.ToString(CultureInfo.InvariantCulture) + ".png"); }
        public string FriendAvatarHashPath(ulong id) { return Path.Combine(AvatarDir, id.ToString(CultureInfo.InvariantCulture) + ".hash"); }

        public FriendEntry FindFriend(ulong id) { for (int i = 0; i < Friends.Count; i++) if (Friends[i].SteamId == id) return Friends[i]; return null; }
        public IncomingEntry FindIncoming(ulong id) { for (int i = 0; i < Incoming.Count; i++) if (Incoming[i].SteamId == id) return Incoming[i]; return null; }
        public OutgoingEntry FindOutgoing(ulong id) { for (int i = 0; i < Outgoing.Count; i++) if (Outgoing[i].SteamId == id) return Outgoing[i]; return null; }

        public static Profile LoadOrCreate(ulong me, string dir)
        {
            var p = new Profile { Me = me, Dir = dir };
            try { Directory.CreateDirectory(dir); } catch { }
            string friendsPath = Path.Combine(dir, "friends.tsv");
            p.Existed = File.Exists(friendsPath);
            if (p.Existed) p.Load();
            else p.Save(); // first run: write empty baseline files
            return p;
        }

        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n");
        }

        private static string Unesc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char e = s[i + 1];
                    if (e == 't') { sb.Append('\t'); i++; }
                    else if (e == 'n') { sb.Append('\n'); i++; }
                    else if (e == '\\') { sb.Append('\\'); i++; }
                    else sb.Append(c);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static ulong PU(string s) { ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong v); return v; }
        private static long PL(string s) { long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v); return v; }
        private static double PD(string s) { double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v); return v; }

        private void Load()
        {
            try
            {
                string fp = Path.Combine(Dir, "friends.tsv");
                if (File.Exists(fp))
                {
                    foreach (string line in File.ReadAllLines(fp, Encoding.UTF8))
                    {
                        if (string.IsNullOrEmpty(line)) continue;
                        string[] a = line.Split('\t');
                        if (a.Length < 4) continue;
                        ulong id = PU(a[0]); if (id == 0) continue;
                        if (FindFriend(id) != null) continue;
                        Friends.Add(new FriendEntry
                        {
                            SteamId = id, Name = "", Remark = Unesc(a[2]), AddedAt = PL(a[3]),
                            DisplayName = a.Length > 4 ? Unesc(a[4]) : "",
                            AvatarHash = a.Length > 5 ? Unesc(a[5]) : "",
                            AvatarName = a.Length > 6 ? Unesc(a[6]) : ""
                        });
                    }
                }
                string ip = Path.Combine(Dir, "incoming.tsv");
                if (File.Exists(ip))
                {
                    foreach (string line in File.ReadAllLines(ip, Encoding.UTF8))
                    {
                        if (string.IsNullOrEmpty(line)) continue;
                        string[] a = line.Split('\t');
                        if (a.Length < 3) continue;
                        ulong id = PU(a[0]); if (id == 0) continue;
                        if (FindIncoming(id) != null) continue;
                        Incoming.Add(new IncomingEntry { SteamId = id, Name = Unesc(a[1]), AvatarName = a.Length > 3 ? Unesc(a[3]) : "", At = PL(a[2]) });
                    }
                }
                string op = Path.Combine(Dir, "outgoing.tsv");
                if (File.Exists(op))
                {
                    foreach (string line in File.ReadAllLines(op, Encoding.UTF8))
                    {
                        if (string.IsNullOrEmpty(line)) continue;
                        string[] a = line.Split('\t');
                        if (a.Length < 6) continue;
                        ulong id = PU(a[0]); if (id == 0) continue;
                        if (FindOutgoing(id) != null) continue;
                        Outgoing.Add(new OutgoingEntry
                        {
                            SteamId = id, Name = Unesc(a[1]), SentAt = PL(a[2]), Tries = (int)PL(a[3]),
                            NextTryAt = PD(a[4]), Status = a[5] ?? "pending"
                        });
                    }
                }
                string bp = Path.Combine(Dir, "blocked.tsv");
                if (File.Exists(bp))
                {
                    foreach (string line in File.ReadAllLines(bp, Encoding.UTF8))
                    {
                        ulong id = PU(line.Trim()); if (id != 0) Blocked.Add(id);
                    }
                }
                string sp = Path.Combine(Dir, "settings.tsv");
                if (File.Exists(sp))
                {
                    foreach (string line in File.ReadAllLines(sp, Encoding.UTF8))
                    {
                        if (string.IsNullOrEmpty(line)) continue;
                        string[] a = line.Split('\t');
                        if (a.Length < 2) continue;
                        switch (a[0])
                        {
                            case "showPublicRoom": Settings.ShowPublicRoom = a[1] != "0"; break;
                            case "showPrivateRoom": Settings.ShowPrivateRoom = a[1] != "0"; break;
                            case "allowRequests": Settings.AllowRequests = a[1] != "0"; break;
                            case "pingSeconds": int.TryParse(a[1], out Settings.PingSeconds); break;
                            case "displayName": Settings.DisplayName = Unesc(a[1]); break;
                            case "avatarHash": AvatarHash = Unesc(a[1]); break;
                        }
                    }
                }
                try
                {
                    if (File.Exists(MyAvatarPath))
                    {
                        byte[] b = File.ReadAllBytes(MyAvatarPath);
                        if (b != null && b.Length > 0) AvatarPng = b;
                    }
                }
                catch { }
            }
            catch { }
        }

        private static void WriteAtomic(string path, string content)
        {
            try
            {
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, content, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }

        public void Save()
        {
            try
            {
                if (string.IsNullOrEmpty(Dir)) return;
                Directory.CreateDirectory(Dir);
                var sb = new StringBuilder();
                foreach (var f in Friends)
                    sb.Append(f.SteamId.ToString(CultureInfo.InvariantCulture)).Append('\t').Append("").Append('\t').Append(Esc(f.Remark)).Append('\t').Append(f.AddedAt.ToString(CultureInfo.InvariantCulture))
                      .Append('\t').Append(Esc(f.DisplayName ?? "")).Append('\t').Append(Esc(f.AvatarHash ?? "")).Append('\t').Append(Esc(f.AvatarName ?? "")).Append('\n');
                WriteAtomic(Path.Combine(Dir, "friends.tsv"), sb.ToString());

                sb.Clear();
                foreach (var r in Incoming)
                    sb.Append(r.SteamId.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(Esc(r.Name)).Append('\t').Append(r.At.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(Esc(r.AvatarName ?? "")).Append('\n');
                WriteAtomic(Path.Combine(Dir, "incoming.tsv"), sb.ToString());

                sb.Clear();
                foreach (var o in Outgoing)
                    sb.Append(o.SteamId.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(Esc(o.Name)).Append('\t').Append(o.SentAt.ToString(CultureInfo.InvariantCulture)).Append('\t')
                      .Append(o.Tries.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(o.NextTryAt.ToString("0.###", CultureInfo.InvariantCulture)).Append('\t').Append(o.Status ?? "pending").Append('\n');
                WriteAtomic(Path.Combine(Dir, "outgoing.tsv"), sb.ToString());

                sb.Clear();
                foreach (ulong b in Blocked) sb.Append(b.ToString(CultureInfo.InvariantCulture)).Append('\n');
                WriteAtomic(Path.Combine(Dir, "blocked.tsv"), sb.ToString());

                sb.Clear();
                sb.Append("showPublicRoom\t").Append(Settings.ShowPublicRoom ? "1" : "0").Append('\n');
                sb.Append("showPrivateRoom\t").Append(Settings.ShowPrivateRoom ? "1" : "0").Append('\n');
                sb.Append("allowRequests\t").Append(Settings.AllowRequests ? "1" : "0").Append('\n');
                sb.Append("pingSeconds\t").Append(Settings.PingSeconds.ToString(CultureInfo.InvariantCulture)).Append('\n');
                sb.Append("displayName\t").Append(Esc(Settings.DisplayName ?? "")).Append('\n');
                sb.Append("avatarHash\t").Append(Esc(AvatarHash ?? "")).Append('\n');
                WriteAtomic(Path.Combine(Dir, "settings.tsv"), sb.ToString());
            }
            catch { }
        }
    }
}
