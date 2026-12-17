using System;
using System.Runtime.InteropServices;

namespace BeaverBuddies.Autotest
{
    /// <summary>
    /// Timberborn is built with Unity's "force single instance" option: a second
    /// copy of the game exits immediately if a named mutex held by the first
    /// copy exists. For local host+client autotest runs, the host releases that
    /// mutex (in its own process only) so the client instance can start.
    /// Windows-only; only ever called in autotest host mode.
    /// </summary>
    internal static class SingleInstanceReleaser
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct UNICODE_STRING
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        private const int ObjectNameInformation = 1;
        private const int ObjectTypeInformation = 2;

        [DllImport("ntdll.dll")]
        private static extern int NtQueryObject(IntPtr handle, int infoClass, IntPtr info, int infoLength, out int returnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetHandleInformation(IntPtr handle, out uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        public static void Release(Func<string, bool> shouldRelease)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;

            const int bufferSize = 2048;
            IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
            int released = 0;
            try
            {
                for (long h = 4; h < 0x20000; h += 4)
                {
                    IntPtr handle = new IntPtr(h);
                    if (!GetHandleInformation(handle, out _)) continue;

                    // Type queries never block; only query names of mutexes,
                    // since name queries on some handle types (pipes) can hang.
                    if (ReadString(handle, ObjectTypeInformation, buffer, bufferSize) != "Mutant") continue;
                    string name = ReadString(handle, ObjectNameInformation, buffer, bufferSize);
                    if (string.IsNullOrEmpty(name)) continue;

                    if (!shouldRelease(name)) continue;
                    Plugin.Log($"[Autotest] Releasing mutex {name}");
                    if (CloseHandle(handle)) released++;
                }
            }
            catch (Exception e)
            {
                Plugin.LogWarning($"[Autotest] Could not release single-instance mutex: {e.Message}");
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            Plugin.Log($"[Autotest] Released {released} mutex(es)");
        }

        private static string ReadString(IntPtr handle, int infoClass, IntPtr buffer, int bufferSize)
        {
            if (NtQueryObject(handle, infoClass, buffer, bufferSize, out _) != 0) return null;
            var us = Marshal.PtrToStructure<UNICODE_STRING>(buffer);
            if (us.Length == 0 || us.Buffer == IntPtr.Zero) return null;
            return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
        }
    }
}
