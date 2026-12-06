using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

internal static class PrivateDesktop
{
    private static int Main(string[] args)
    {
        var name = "GlassClickerQA-" + Guid.NewGuid().ToString("N");
        var desktop = CreateDesktop(name, null, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var startup = new Startup
            {
                Size = Marshal.SizeOf(typeof(Startup)),
                Desktop = name
            };
            var command = new StringBuilder(String.Join(" ", Array.ConvertAll(args, part => "\"" + part + "\"")));
            ProcessInfo child;
            if (!CreateProcess(args[0], command, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref startup, out child))
                throw new Win32Exception();
            try
            {
                uint timeout;
                if (!UInt32.TryParse(Environment.GetEnvironmentVariable("ARCGLOW_QA_DESKTOP_TIMEOUT"), out timeout) ||
                    timeout < 48000 || timeout > 660000) timeout = 48000;
                if (WaitForSingleObject(child.Process, timeout) != 0)
                {
                    TerminateProcess(child.Process, 3);
                    throw new InvalidOperationException("Timed out on the private QA desktop.");
                }
                int exitCode;
                if (!GetExitCodeProcess(child.Process, out exitCode)) throw new Win32Exception();
                return exitCode;
            }
            finally
            {
                CloseHandle(child.Thread);
                CloseHandle(child.Process);
            }
        }
        finally { CloseDesktop(desktop); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        public short ShowWindow, Bytes;
        public IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public IntPtr Process, Thread; public int Id, ThreadId; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, string device, IntPtr mode, int flags, int rights, IntPtr attributes);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
        bool inherit, uint flags, IntPtr environment, string directory, ref Startup startup, out ProcessInfo process);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint timeout);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr process, out int exitCode);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
