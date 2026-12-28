using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// How many bytes a running program has read so far, from the system's own count. It goes on rising while ffmpeg reads
    /// a video slowly, and stands still when the share or the file hangs.
    /// </summary>
    internal static class ProcessReads
    {
        /// <returns>0 when the system can't say (it isn't Windows or Linux, or the program has just ended).</returns>
        public static long Bytes(Process process)
        {
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    return GetProcessIoCounters(process.Handle, out var io) ? (long)io.ReadTransferCount : 0;
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                    foreach (var line in File.ReadAllLines($"/proc/{process.Id}/io"))
                        if (line.StartsWith("rchar:", StringComparison.Ordinal)) return long.Parse(line.Substring(6).Trim());
            }
            catch (Exception) { }
            return 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);
    }
}
