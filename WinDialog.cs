using System;
using System.Runtime.InteropServices;

namespace FriendRooms
{
    /// <summary>Native Windows open-file dialog for picking an avatar image.</summary>
    internal static class WinDialog
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OPENFILENAMEW
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public string lpstrFilter;
            public string lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public string lpstrFileTitle;
            public int nMaxFileTitle;
            public string lpstrInitialDir;
            public string lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public string lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public string lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int FlagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetOpenFileNameW(ref OPENFILENAMEW ofn);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        public static string PickImageFile(string title)
        {
            IntPtr buf = IntPtr.Zero;
            try
            {
                const int MAX = 1024;
                buf = Marshal.AllocHGlobal(MAX * 2);
                for (int i = 0; i < MAX * 2; i++) Marshal.WriteByte(buf, i, 0);
                OPENFILENAMEW ofn = new OPENFILENAMEW();
                ofn.lStructSize = Marshal.SizeOf(typeof(OPENFILENAMEW));
                ofn.hwndOwner = GetActiveWindow();
                ofn.lpstrFilter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)\0*.png;*.jpg;*.jpeg;*.bmp\0所有文件 (*.*)\0*.*\0\0";
                ofn.nFilterIndex = 1;
                ofn.lpstrFile = buf;
                ofn.nMaxFile = MAX;
                ofn.lpstrTitle = title ?? "选择头像图片";
                ofn.lpstrDefExt = "png";
                // OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_HIDEREADONLY
                ofn.Flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000008 | 0x00000004;
                bool ok = GetOpenFileNameW(ref ofn);
                if (!ok) return null;
                return Marshal.PtrToStringUni(buf) ?? "";
            }
            catch { return null; }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        }
    }
}
