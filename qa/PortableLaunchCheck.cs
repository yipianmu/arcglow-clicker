using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

internal static class PortableLaunchCheck
{
    private static int Main(string[] args)
    {
        var directory = Path.GetDirectoryName(args[0]);
        if (Directory.GetFileSystemEntries(directory).Length != 1)
            throw new InvalidOperationException("The test release directory must contain only the standalone exe.");
        using (var child = Start(args[0], ""))
        {
            try
            {
                WaitForInterface(child);
            }
            finally { Stop(child); }
        }

        var root = Path.GetDirectoryName(args[1]);
        var preset = Path.Combine(root, "合规 配置.clicker.json");
        File.WriteAllText(preset, "{\"Version\":1,\"Shortcut\":\"F10\",\"Jobs\":[{\"Action\":\"K\",\"Interval\":40,\"Count\":1}]}");
        var receipt = Path.Combine(root, "check profile.txt");
        CheckCommand(args[0], "--validate \"" + preset + "\" --report \"" + receipt + "\"", 0);
        var valid = File.ReadAllText(receipt);
        if (!valid.Contains("任务 1")) throw new InvalidOperationException("The report did not validate the real configuration.");
        CheckCommand(args[0], "--validate \"" + preset + "\" --report \"" + receipt + "\"", 3);
        if (File.ReadAllText(receipt) != valid) throw new InvalidOperationException("A repeated report changed an existing file.");
        File.WriteAllText(preset, "{broken");
        var rejected = Path.Combine(root, "bad profile.txt");
        CheckCommand(args[0], "--validate \"" + preset + "\" --report \"" + rejected + "\"", 2);
        if (!File.ReadAllText(rejected).Contains("配置检查失败")) throw new InvalidOperationException("Missing validation failure report.");

        var isolated = "--data-dir \"" + Path.Combine(root, "隔离 配置") + "\"";
        using (var owner = Start(args[0], isolated))
        {
            try
            {
                WaitForInterface(owner);
                CheckCommand(args[0], isolated, 0);
                if (owner.HasExited) throw new InvalidOperationException("A duplicate process stopped the existing interface.");
            }
            finally { Stop(owner); }
        }
        File.WriteAllLines(args[1], new[]
        {
            "The standalone EXE launched normally with no arguments and no sidecar files.",
            "Valid and invalid profile checks ran without the clicker UI and returned separate exit codes.",
            "An existing report file stayed intact after a second validation request.",
            "The Unicode data directory opened its own workspace and declined a duplicate instance."
        });
        return 0;
    }

    private static Process Start(string exe, string options)
    {
        return Process.Start(new ProcessStartInfo(exe, options) { UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe), WindowStyle = ProcessWindowStyle.Hidden });
    }

    private static void CheckCommand(string exe, string options, int status)
    {
        using (var child = Start(exe, options))
        {
            try
            {
                if (!child.WaitForExit(5500) || child.ExitCode != status)
                    throw new InvalidOperationException("The executable returned an unexpected command status.");
            }
            finally { Stop(child); }
        }
    }

    private static void WaitForInterface(Process child)
    {
        var timeout = Stopwatch.StartNew();
        var seen = false;
        while (!child.HasExited && timeout.ElapsedMilliseconds < 7000 && !seen)
        {
            EnumWindows((handle, unused) =>
            {
                uint owner;
                GetWindowThreadProcessId(handle, out owner);
                if (owner != (uint)child.Id || !IsWindowVisible(handle)) return true;
                var title = new StringBuilder(128);
                GetWindowText(handle, title, title.Capacity);
                seen = title.ToString().Contains("悬浮球") || title.ToString().Contains("汇总") || title.ToString().Contains("使用教程");
                return !seen;
            }, IntPtr.Zero);
            if (!seen) Thread.Sleep(35);
        }
        if (!seen) throw new InvalidOperationException("The EXE did not open its normal Windows interface.");
    }

    private static void Stop(Process child)
    {
        if (!child.HasExited) { child.Kill(); child.WaitForExit(1400); }
    }

    private delegate bool WindowVisitor(IntPtr handle, IntPtr unused);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visit, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint owner);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder title, int count);
}
