using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;

namespace GlassClicker
{
    internal sealed class LaunchOptions
    {
        public const string HelpText = "ArcGlow.exe [配置.clicker.json]\n" +
            "ArcGlow.exe --config 配置.clicker.json\n" +
            "ArcGlow.exe --data-dir 设置目录\n" +
            "ArcGlow.exe --portable\n" +
            "ArcGlow.exe --validate 配置.clicker.json [--report 报告.txt]";

        public string Preset { get; private set; }
        public string Directory { get; private set; }
        public string Validation { get; private set; }
        public string Report { get; private set; }
        public bool Help { get; private set; }

        public static LaunchOptions Parse(string[] args)
        {
            var result = new LaunchOptions();
            for (var index = 0; index < args.Length; index++)
            {
                var argument = args[index];
                switch (argument)
                {
                    case "--help":
                    case "/?":
                        result.Help = true;
                        break;
                    case "--data-dir":
                        if (result.Directory != null) throw new FormatException("只能指定一个设置目录。");
                        result.Directory = Value(args, ref index);
                        break;
                    case "--portable":
                        if (result.Directory != null) throw new FormatException("便携模式和自定义设置目录只能选一个。");
                        var location = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                        result.Directory = Path.Combine(location, "ArcGlow-Data");
                        break;
                    case "--config":
                        if (result.Preset != null) throw new FormatException("只能指定一份启动配置。");
                        result.Preset = Value(args, ref index);
                        break;
                    case "--validate":
                        if (result.Validation != null) throw new FormatException("只能检查一份配置。");
                        result.Validation = Value(args, ref index);
                        break;
                    case "--report":
                        if (result.Report != null) throw new FormatException("只能指定一个检查报告。");
                        result.Report = Value(args, ref index);
                        break;
                    default:
                        if (argument.StartsWith("-", StringComparison.Ordinal) || result.Preset != null)
                            throw new FormatException("无法识别启动参数 " + argument);
                        result.Preset = Path.GetFullPath(argument);
                        break;
                }
            }
            if (result.Validation != null && (result.Preset != null || result.Directory != null))
                throw new FormatException("配置检查独立运行，请移除启动配置或设置目录参数。");
            if (result.Report != null && result.Validation == null)
                throw new FormatException("请配合 --validate 使用 --report。");
            return result;
        }

        private static string Value(string[] args, ref int index)
        {
            var option = args[index];
            if (++index == args.Length || String.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--", StringComparison.Ordinal))
                throw new FormatException(option + " 缺少路径。");
            return Path.GetFullPath(args[index]);
        }

        public int Validate()
        {
            var success = false;
            string text;
            try
            {
                var layout = LayoutFile.Read(Validation);
                text = "配置通过检查" + Environment.NewLine + "任务 " + layout.Jobs.Count +
                    Environment.NewLine + "全局快捷键 " + layout.Shortcut;
                if (layout.Portable) text += Environment.NewLine + "便携配置";
                success = true;
            }
            catch (Exception error)
            {
                if (!LayoutFile.IsConfigProblem(error)) throw;
                text = "配置检查失败" + Environment.NewLine + error.Message;
            }
            if (Report != null)
            {
                try { LayoutFile.WriteTextAtomically(Report, text + Environment.NewLine, true); }
                catch (Exception error)
                {
                    if (!LayoutFile.IsConfigProblem(error)) throw;
                    Console.Error.WriteLine("无法写入检查报告。" + error.Message);
                    return 3;
                }
            }
            else MessageBox.Show(text, "弧光配置检查", MessageBoxButton.OK, success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            return success ? 0 : 2;
        }
    }

    internal sealed class WorkspaceInstance : IDisposable
    {
        private readonly Mutex mutex;
        public readonly EventWaitHandle Activate;
        public readonly bool IsOwner;

        public WorkspaceInstance(string directory)
        {
            var path = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
            string key;
            using (var sha = SHA256.Create())
                key = "Local\\ArcGlow." + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(path))).Replace("-", "");
            mutex = new Mutex(false, key);
            try
            {
                Activate = new EventWaitHandle(false, EventResetMode.AutoReset, key + ".Activate");
                try { IsOwner = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { IsOwner = true; }
                if (!IsOwner) Activate.Set();
            }
            catch
            {
                if (Activate != null) Activate.Dispose();
                mutex.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Activate.Dispose();
            if (IsOwner) mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
