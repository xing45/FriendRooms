using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace FriendRooms
{
    /// <summary>
    /// Avatar sources (ported concept from RoomPreviewV2 AvatarIcons, 4.1.2 proven):
    ///  - default: the player's current in-game avatar thumbnail (AvatarSlotThumbnailImage/{slot}_at.png, slot from
    ///    CurrentAvatarCustomsSlotData.bin) shrunk to a network-safe 128x128 JPEG q85;
    ///  - optional custom picture (user-chosen file) overrides the game avatar.
    /// </summary>
    internal static class MyAvatar
    {
        private const string SlotPassword = "Cjzhc!bvKV7N8HSnD%jrd6NhePp3rRky8Nb+2WsG";
        private const string SlotFileName = "CurrentAvatarCustomsSlotData.bin";
        private const string CustomJsonPrefix = "fhx!HZi%hS*(9W.E)NwC";
        private const string CustomJsonFilePrefix = "AvatarCustomJsonSaveData";
        private const string ThumbFolder = "AvatarSlotThumbnailImage";
        public const int NetSize = 128;
        public const int NetQuality = 85;

        private static DateTime _nextResolveAt = DateTime.MinValue;
        private static string _resolvedPath = "";
        private static int _resolvedSlot = -1;
        private static ulong _resolvedFor = 0;

        private static string DataRoot()
        {
            try { return Application.persistentDataPath ?? ""; } catch { return ""; }
        }

        internal static string SaveDataDir(ulong me)
        {
            try
            {
                string root = Path.Combine(Path.Combine(DataRoot(), "SteamCloudSynced"), me.ToString());
                string dir = Path.Combine(root, "SaveData");
                if (Directory.Exists(dir)) return dir;
                string root2 = Path.Combine(DataRoot(), "SteamCloudSynced");
                if (Directory.Exists(root2))
                {
                    foreach (string d in Directory.GetDirectories(root2))
                    {
                        string sd = Path.Combine(d, "SaveData");
                        if (Directory.Exists(sd) && File.Exists(Path.Combine(sd, SlotFileName))) return sd;
                    }
                }
            }
            catch { }
            return null;
        }

        private static int ReadCurrentSlot(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return -1;
                byte[] raw = File.ReadAllBytes(path);
                if (raw.Length < 33) return -1;
                byte[] salt = new byte[16], iv = new byte[16];
                byte[] ct = new byte[raw.Length - 32];
                Array.Copy(raw, 0, salt, 0, 16);
                Array.Copy(raw, 16, iv, 0, 16);
                Array.Copy(raw, 32, ct, 0, ct.Length);
                foreach (int keyLen in new[] { 16, 32 })
                {
                    try
                    {
                        using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(SlotPassword, salt, 1000, HashAlgorithmName.SHA1))
                        using (Aes aes = Aes.Create())
                        {
                            aes.Key = kdf.GetBytes(keyLen);
                            aes.IV = iv;
                            aes.Mode = CipherMode.CBC;
                            aes.Padding = PaddingMode.PKCS7;
                            using (ICryptoTransform dec = aes.CreateDecryptor())
                            {
                                byte[] plain = dec.TransformFinalBlock(ct, 0, ct.Length);
                                if (plain == null || plain.Length == 0) continue;
                                int slot = -1;
                                if (plain.Length >= 5) slot = BitConverter.ToInt32(plain, 1);
                                if (slot < -1 || slot > 10000)
                                    slot = plain.Length >= 4 ? BitConverter.ToInt32(plain, 0) : -1;
                                if (slot >= -1 && slot <= 10000) return slot;
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return -1;
        }

        /// <summary>
        /// Current avatar slot id (decrypted from CurrentAvatarCustomsSlotData.bin; same value the game's join-room flow
        /// passes as MoveToRoomMultiSceneRequest.AvatarId). Returns -1 if unknown.
        /// </summary>
        public static int GetCurrentSlotId(ulong me)
        {
            try
            {
                if (_resolvedFor == me && _resolvedSlot >= -1 && DateTime.UtcNow < _nextResolveAt) return _resolvedSlot;
                string save = SaveDataDir(me);
                if (string.IsNullOrEmpty(save)) return -1;
                return ReadCurrentSlot(Path.Combine(save, SlotFileName));
            }
            catch { return -1; }
        }

        /// <summary>Resolve the game's current avatar thumbnail file (path + change key).</summary>
        public static string GetGameThumb(ulong me, out string key)
        {
            key = "";
            try
            {
                string save = SaveDataDir(me);
                if (string.IsNullOrEmpty(save)) return null;
                string acct = Path.GetDirectoryName(save.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(acct)) return null;
                string thumbs = Path.Combine(acct, ThumbFolder);
                if (!Directory.Exists(thumbs)) return null;

                if (_resolvedFor != me || DateTime.UtcNow >= _nextResolveAt || string.IsNullOrEmpty(_resolvedPath) || !File.Exists(_resolvedPath))
                {
                    _resolvedFor = me;
                    _nextResolveAt = DateTime.UtcNow.AddSeconds(2);
                    string picked = null;
                    int slot = ReadCurrentSlot(Path.Combine(save, SlotFileName));
                    if (slot >= -1)
                    {
                        string p = Path.Combine(thumbs, slot + "_at.png");
                        if (File.Exists(p)) picked = p;
                    }
                    if (picked == null)
                    {
                        DateTime best = DateTime.MinValue;
                        try
                        {
                            foreach (string f in Directory.GetFiles(thumbs, "*_at.png"))
                            {
                                try
                                {
                                    DateTime t = File.GetLastWriteTimeUtc(f);
                                    if (t > best) { best = t; picked = f; }
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                    _resolvedPath = picked ?? "";
                    _resolvedSlot = picked != null ? slot : -1;
                }

                if (string.IsNullOrEmpty(_resolvedPath)) return null;
                FileInfo fi = new FileInfo(_resolvedPath);
                if (!fi.Exists) return null;
                key = _resolvedPath + "|" + _resolvedSlot + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                return _resolvedPath;
            }
            catch { return null; }
        }

        public static Texture2D LoadTexture(byte[] data, string name)
        {
            if (data == null || data.Length == 0) return null;
            try
            {
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, data))
                {
                    try { UnityEngine.Object.Destroy(tex); } catch { }
                    return null;
                }
                try { tex.wrapMode = TextureWrapMode.Clamp; } catch { }
                try { tex.filterMode = FilterMode.Bilinear; } catch { }
                try { if (!string.IsNullOrEmpty(name)) tex.name = name; } catch { }
                return tex;
            }
            catch { return null; }
        }

        /// <summary>Box-filter resize to size x size and encode JPEG q85 (network-safe avatar bytes).</summary>
        public static byte[] ShrinkToJpeg(byte[] srcBytes, int size, int quality)
        {
            Texture2D src = null, dst = null;
            try
            {
                src = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(src, srcBytes)) return null;
                int sw = src.width, sh = src.height;
                if (sw <= 0 || sh <= 0) return null;
                Color32[] sp = src.GetPixels32();
                if (sp == null || sp.Length < sw * sh) return null;
                // center-crop a square first so non-square pictures are not squashed
                int side = Math.Min(sw, sh);
                int ox = (sw - side) / 2, oy = (sh - side) / 2;
                Color32[] dp = new Color32[size * size];
                for (int y = 0; y < size; y++)
                {
                    int y0 = oy + (int)((long)y * side / size);
                    int y1 = oy + (int)((long)(y + 1) * side / size);
                    if (y1 <= y0) y1 = y0 + 1;
                    if (y1 > oy + side) y1 = oy + side;
                    for (int x = 0; x < size; x++)
                    {
                        int x0 = ox + (int)((long)x * side / size);
                        int x1 = ox + (int)((long)(x + 1) * side / size);
                        if (x1 <= x0) x1 = x0 + 1;
                        if (x1 > ox + side) x1 = ox + side;
                        int r = 0, g = 0, b = 0, a = 0, n = 0;
                        for (int yy = y0; yy < y1; yy++)
                        {
                            int row = yy * sw;
                            for (int xx = x0; xx < x1; xx++)
                            {
                                Color32 c = sp[row + xx];
                                r += c.r; g += c.g; b += c.b; a += c.a; n++;
                            }
                        }
                        if (n < 1) n = 1;
                        dp[y * size + x] = new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)(a / n));
                    }
                }
                dst = new Texture2D(size, size, TextureFormat.RGBA32, false);
                dst.SetPixels32(dp);
                dst.Apply(false, false);
                return ImageConversion.EncodeToJPG(dst, quality);
            }
            catch { return null; }
            finally
            {
                if (src != null) { try { UnityEngine.Object.Destroy(src); } catch { } }
                if (dst != null) { try { UnityEngine.Object.Destroy(dst); } catch { } }
            }
        }

        private static string _avName = "";
        private static ulong _avNameFor = 0;
        private static DateTime _avNameNextAt = DateTime.MinValue;

        /// <summary>
        /// Name the player gave to the avatar in the current slot: AvatarCustomJsonSaveData{slot}.bin
        /// (AES-128-CBC, PBKDF2-SHA1/1000, password "fhx!HZi%hS*(9W.E)NwC" + slot; from
        /// AvatarCustomsDataLocalFileRepository.GetFilePassword) → JSON "AvatarName".
        /// </summary>
        public static string GetCurrentAvatarName(ulong me)
        {
            try
            {
                if (_avNameFor == me && DateTime.UtcNow < _avNameNextAt) return _avName ?? "";
                _avNameFor = me; _avNameNextAt = DateTime.UtcNow.AddSeconds(3);
                _avName = "";
                string save = SaveDataDir(me);
                if (string.IsNullOrEmpty(save)) return "";
                int slot = ReadCurrentSlot(Path.Combine(save, SlotFileName));
                if (slot < 0) return "";
                string path = Path.Combine(save, CustomJsonFilePrefix + slot.ToString(CultureInfo.InvariantCulture) + ".bin");
                _avName = ReadAvatarName(path, slot) ?? "";
                return _avName;
            }
            catch { return ""; }
        }

        private static string ReadAvatarName(string path, int slot)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
                byte[] raw = File.ReadAllBytes(path);
                if (raw.Length < 33) return "";
                byte[] salt = new byte[16], iv = new byte[16];
                byte[] ct = new byte[raw.Length - 32];
                Array.Copy(raw, 0, salt, 0, 16);
                Array.Copy(raw, 16, iv, 0, 16);
                Array.Copy(raw, 32, ct, 0, ct.Length);
                string pw = CustomJsonPrefix + slot.ToString(CultureInfo.InvariantCulture);
                using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(pw, salt, 1000, HashAlgorithmName.SHA1))
                using (Aes aes = Aes.Create())
                {
                    aes.Key = kdf.GetBytes(16);
                    aes.IV = iv;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    using (ICryptoTransform dec = aes.CreateDecryptor())
                    {
                        byte[] plain = dec.TransformFinalBlock(ct, 0, ct.Length);
                        if (plain == null || plain.Length == 0) return "";
                        return ExtractJsonString(Encoding.UTF8.GetString(plain), "\"AvatarName\":\"");
                    }
                }
            }
            catch { return ""; }
        }

        private static string ExtractJsonString(string text, string keyPrefix)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int i = text.IndexOf(keyPrefix, StringComparison.Ordinal);
            if (i < 0) return "";
            i += keyPrefix.Length;
            var sb = new StringBuilder();
            while (i < text.Length)
            {
                char c = text[i++];
                if (c == '"') break;
                if (c == '\\' && i < text.Length)
                {
                    char e = text[i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (i + 4 <= text.Length)
                            {
                                ushort cp;
                                if (ushort.TryParse(text.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cp))
                                {
                                    sb.Append((char)cp); i += 4; break;
                                }
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
                if (sb.Length > 64) break;
            }
            string s = sb.ToString().Trim();
            if (s.Length > 24) s = s.Substring(0, 24);
            return s;
        }

        public static string Hash12(byte[] data)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; data != null && i < data.Length; i++)
            {
                h ^= data[i];
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }
    }
}
