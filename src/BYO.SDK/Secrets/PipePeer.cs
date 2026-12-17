using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace SoftwareWorker.BYO.SDK.Secrets
{
    /// <summary>
    /// Checks which program is at the other end of a named pipe. The secrets broker answers, and is believed, only
    /// when the other end runs the same executable as this process, so a program that merely runs as the same user
    /// cannot ask the broker for secrets, nor pose as the broker.
    /// </summary>
    /// <remarks>
    /// This does not stop a program that runs code inside a real <c>byo</c> process, or that replaces the executable.
    /// When BYO is hosted by <c>dotnet</c> (a development build started with <c>dotnet byo.dll</c>), both ends are
    /// <c>dotnet</c>, so the check cannot tell BYO from another .NET program; <see cref="IsReliable"/> is then false.
    /// </remarks>
    internal static class PipePeer
    {
        /// <summary>Test seam: answers <see cref="Verify"/> when set.</summary>
        internal static Func<PipeStream, string?>? Override { get; set; }

        /// <summary>False when this process is the shared <c>dotnet</c> host, which every .NET program runs as.</summary>
        public static bool IsReliable =>
            !Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? string.Empty).Equals("dotnet", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Returns null when the process at the other end of <paramref name="pipe"/> runs the same executable as this
        /// one, and otherwise the reason it is not trusted.
        /// </summary>
        public static string? Verify(PipeStream pipe)
        {
            if (Override != null)
            {
                return Override(pipe);
            }

            try
            {
                var own = Environment.ProcessPath ?? throw new InvalidOperationException("this process has no executable path");
                var peerId = GetPeerProcessId(pipe);
                if (peerId == Environment.ProcessId)
                {
                    return null;
                }

                var peer = GetProcessPath(peerId);
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                return string.Equals(Path.GetFullPath(own), Path.GetFullPath(peer), comparison)
                    ? null
                    : $"process {peerId} runs '{peer}', not '{own}'";
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or ArgumentException
                or System.ComponentModel.Win32Exception or UnauthorizedAccessException or PlatformNotSupportedException
                or DllNotFoundException or EntryPointNotFoundException)
            {
                return $"the other program could not be identified ({exception.Message})";
            }
        }

        private static int GetPeerProcessId(PipeStream pipe)
        {
            var handle = pipe.SafePipeHandle;
            if (OperatingSystem.IsWindows())
            {
                uint processId;
                var found = pipe is NamedPipeServerStream
                    ? GetNamedPipeClientProcessId(handle, out processId)
                    : GetNamedPipeServerProcessId(handle, out processId);
                return found ? (int)processId : throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            // On Unix a named pipe is a Unix domain socket, whose kernel knows the process that connected or listens.
            var added = false;
            try
            {
                handle.DangerousAddRef(ref added);
                var socket = (int)handle.DangerousGetHandle();
                if (OperatingSystem.IsLinux())
                {
                    var length = (uint)Marshal.SizeOf<LinuxCredentials>();
                    return getsockopt(socket, LinuxSocketLevel, LinuxPeerCredentials, out LinuxCredentials credentials, ref length) == 0
                        ? credentials.ProcessId
                        : throw new IOException($"getsockopt failed with error {Marshal.GetLastPInvokeError()}");
                }

                if (OperatingSystem.IsMacOS())
                {
                    uint length = sizeof(int);
                    return getsockopt(socket, MacLocalLevel, MacPeerProcessId, out int processId, ref length) == 0
                        ? processId
                        : throw new IOException($"getsockopt failed with error {Marshal.GetLastPInvokeError()}");
                }

                throw new PlatformNotSupportedException("this operating system does not say which process is at the other end of a pipe");
            }
            finally
            {
                if (added)
                {
                    handle.DangerousRelease();
                }
            }
        }

        private static string GetProcessPath(int processId)
        {
            if (OperatingSystem.IsWindows())
            {
                using var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
                if (process.IsInvalid)
                {
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }

                var buffer = new StringBuilder(32768);
                var size = (uint)buffer.Capacity;
                return QueryFullProcessImageName(process, 0, buffer, ref size)
                    ? buffer.ToString(0, (int)size)
                    : throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            if (OperatingSystem.IsLinux())
            {
                return File.ResolveLinkTarget($"/proc/{processId}/exe", returnFinalTarget: false)?.FullName
                    ?? throw new IOException($"/proc/{processId}/exe could not be read");
            }

            using var other = Process.GetProcessById(processId);
            return other.MainModule?.FileName ?? throw new InvalidOperationException($"process {processId} has no executable path");
        }

        private const uint ProcessQueryLimitedInformation = 0x1000;

        // SOL_SOCKET and SO_PEERCRED on Linux; SOL_LOCAL and LOCAL_PEERPID on macOS.
        private const int LinuxSocketLevel = 1;
        private const int LinuxPeerCredentials = 17;
        private const int MacLocalLevel = 0;
        private const int MacPeerProcessId = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct LinuxCredentials
        {
            public int ProcessId;
            public uint UserId;
            public uint GroupId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);

        [DllImport("libc", SetLastError = true)]
        private static extern int getsockopt(int socket, int level, int option, out LinuxCredentials value, ref uint length);

        [DllImport("libc", SetLastError = true)]
        private static extern int getsockopt(int socket, int level, int option, out int value, ref uint length);
    }
}
