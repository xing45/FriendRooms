using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace FriendRooms
{
    /// <summary>
    /// Flat Steamworks C API through the game's already-loaded steam_api64.dll (no Init/Shutdown/RunCallbacks).
    /// Transport = SteamNetworkingMessages (probe-verified on gogh 4.1.2 between two non-friend accounts).
    /// </summary>
    internal static class Native
    {
        private const string Dll = "steam_api64";
        private const CallingConvention CC = CallingConvention.Cdecl;

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private static bool _resolverInstalled;

        internal static void InstallResolver()
        {
            if (_resolverInstalled) return;
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, Resolve);
                _resolverInstalled = true;
            }
            catch { }
        }

        private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (!string.Equals(libraryName, Dll, StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
            IntPtr h = GetModuleHandle("steam_api64.dll");
            if (h == IntPtr.Zero) h = GetModuleHandle("steam_api64");
            if (h != IntPtr.Zero) return h;
            try
            {
                string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "gogh_Data", "Plugins", "x86_64", "steam_api64.dll");
                if (File.Exists(p))
                {
                    h = NativeLibrary.Load(p);
                    if (h != IntPtr.Zero) return h;
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_GetHSteamPipe")]
        internal static extern int GetHSteamPipe();

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_IsSteamRunning")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool IsSteamRunning();

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamUser_v023")]
        internal static extern IntPtr SteamUser_v023();

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamUser_GetSteamID")]
        internal static extern ulong ISteamUser_GetSteamID(IntPtr self);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamNetworkingMessages_SteamAPI_v002")]
        internal static extern IntPtr SteamNetworkingMessages_v002();

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamMatchmaking_v009")]
        internal static extern IntPtr SteamMatchmaking_v009();

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamMatchmaking_GetLobbyData")]
        internal static extern IntPtr ISteamMatchmaking_GetLobbyData(IntPtr self, ulong steamIDLobby, string pchKey);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamNetworkingIdentity_Clear")]
        internal static extern void Identity_Clear(IntPtr self);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamNetworkingIdentity_SetSteamID64")]
        internal static extern void Identity_SetSteamID64(IntPtr self, ulong steamID);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamNetworkingIdentity_GetSteamID64")]
        internal static extern ulong Identity_GetSteamID64(IntPtr self);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamNetworkingMessages_SendMessageToUser")]
        internal static extern int Msg_SendMessageToUser(IntPtr self, IntPtr identityRemote, IntPtr pubData, uint cubData, int nSendFlags, int nRemoteChannel);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel")]
        internal static extern int Msg_ReceiveMessagesOnChannel(IntPtr self, int nLocalChannel, IntPtr[] ppOutMessages, int nMaxMessages);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool Msg_AcceptSessionWithUser(IntPtr self, IntPtr identityRemote);

        [DllImport(Dll, CallingConvention = CC, EntryPoint = "SteamAPI_SteamNetworkingMessage_t_Release")]
        internal static extern void Message_Release(IntPtr msg);
    }
}
