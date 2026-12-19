using System;
using System.Security.Cryptography;
using System.Text;

namespace FriendRooms
{
    /// <summary>
    /// 专属配对码 = SteamID64（8 字节，异或固定掩码）+ 15 位校验。
    /// 编码成 16 位 Crockford Base32（去掉 I/L/O/U 防混淆），显示为 XXXX-XXXX-XXXX-XXXX。
    /// 不带本地随机身份：同一个 Steam 账号在任何电脑上算出来的码完全相同，换电脑后好友记录照样有效。
    /// </summary>
    internal static class PairCode
    {
        private const string Alpha = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // Crockford Base32
        private static readonly byte[] Mask = { 0x46, 0x52, 0x4D, 0x31, 0x9E, 0x37, 0xC4, 0x5A };

        public static string Encode(ulong steamId)
        {
            byte[] b = BitConverter.GetBytes(steamId);
            for (int i = 0; i < 8; i++) b[i] ^= Mask[i];
            byte[] check;
            using (var sha = SHA256.Create()) check = sha.ComputeHash(b);
            int bits15 = (check[0] << 7) | (check[1] >> 1);

            char[] c = new char[16];
            int pos = 0, acc = 0, accBits = 0;
            for (int i = 0; i < 8; i++)
            {
                acc = (acc << 8) | b[i];
                accBits += 8;
                while (accBits >= 5 && pos < 13)
                {
                    c[pos++] = Alpha[(acc >> (accBits - 5)) & 31];
                    accBits -= 5;
                }
            }
            if (accBits > 0 && pos < 13) c[pos++] = Alpha[(acc << (5 - accBits)) & 31];
            while (pos < 13) c[pos++] = Alpha[0];
            c[13] = Alpha[(bits15 >> 10) & 31];
            c[14] = Alpha[(bits15 >> 5) & 31];
            c[15] = Alpha[bits15 & 31];
            return new string(c, 0, 4) + "-" + new string(c, 4, 4) + "-" + new string(c, 8, 4) + "-" + new string(c, 12, 4);
        }

        public static bool TryDecode(string text, out ulong steamId)
        {
            steamId = 0;
            if (string.IsNullOrEmpty(text)) return false;
            var sb = new StringBuilder(16);
            foreach (char raw in text)
            {
                char ch = char.ToUpperInvariant(raw);
                if (ch == '-' || ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n') continue;
                if (ch == 'O') ch = '0';
                else if (ch == 'I' || ch == 'L') ch = '1';
                if (Alpha.IndexOf(ch) < 0) return false;
                sb.Append(ch);
            }
            if (sb.Length != 16) return false;
            int[] v = new int[16];
            for (int i = 0; i < 16; i++) v[i] = Alpha.IndexOf(sb[i]);

            byte[] b = new byte[8];
            int acc = 0, accBits = 0, bi = 0;
            for (int i = 0; i < 13; i++)
            {
                acc = (acc << 5) | v[i];
                accBits += 5;
                if (accBits >= 8)
                {
                    b[bi++] = (byte)((acc >> (accBits - 8)) & 0xFF);
                    accBits -= 8;
                }
            }
            if (bi != 8) return false;
            if ((v[12] & 1) != 0) return false; // padding bit

            int bits15 = (v[13] << 10) | (v[14] << 5) | v[15];
            byte[] check;
            using (var sha = SHA256.Create()) check = sha.ComputeHash(b);
            int want = (check[0] << 7) | (check[1] >> 1);
            if (bits15 != want) return false;

            for (int i = 0; i < 8; i++) b[i] ^= Mask[i];
            ulong id = BitConverter.ToUInt64(b, 0);
            if (id == 0) return false;
            if ((id >> 56) != 0x01) return false; // SteamID64 universe
            steamId = id;
            return true;
        }

        /// <summary>Round-trip + tamper test. Returns number of failures (0 = ok).</summary>
        public static int SelfTest(out string detail)
        {
            int fails = 0;
            ulong[] ids = { 76561198000000001UL, 76561198000000002UL, 76561198000000003UL, 76561198000000004UL };
            foreach (ulong id in ids)
            {
                string code = Encode(id);
                if (!TryDecode(code, out ulong back)) { fails++; detail = "decode_fail:" + code; return fails; }
                if (back != id) { fails++; detail = "mismatch:" + id; return fails; }
                // lowercase / no dashes / O/I/L confusions
                string loose = code.Replace("-", "").ToLowerInvariant().Replace("0", "o").Replace("1", "i");
                if (!TryDecode(loose, out ulong back2) || back2 != id) { fails++; detail = "loose_fail:" + code; return fails; }
                // tamper one char -> must fail
                char[] arr = code.ToCharArray();
                arr[0] = arr[0] == 'A' ? 'B' : 'A';
                if (TryDecode(new string(arr), out _)) { fails++; detail = "tamper_accepted:" + code; return fails; }
            }
            // garbage
            if (TryDecode("not-a-code", out _)) fails++;
            if (TryDecode("", out _)) fails++;
            detail = "ok n=" + ids.Length + " sample=" + Encode(ids[1]);
            return fails;
        }
    }
}
