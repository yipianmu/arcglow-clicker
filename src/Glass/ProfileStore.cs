using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;

namespace GlassClicker
{
    internal sealed class ProfileStore
    {
        public const string Suffix = ".clicker.json";
        private const int MaxName = 48;
        private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();
        private readonly string directory;
        private readonly string removedDirectory;
        private string removedFile, removedName;

        public ProfileStore(string directory)
        {
            this.directory = directory;
            removedDirectory = Path.Combine(directory, "已删除");
        }

        public static bool ValidName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > MaxName || name != name.Trim() ||
                name.EndsWith(".", StringComparison.Ordinal) || name.IndexOfAny(InvalidChars) >= 0) return false;
            var dot = name.IndexOf('.');
            var stem = (dot < 0 ? name : name.Substring(0, dot)).TrimEnd().ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL") return false;
            return stem.Length != 4 || !(stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) || "123456789¹²³".IndexOf(stem[3]) < 0;
        }

        public string FilePath(string name)
        {
            if (!ValidName(name)) throw new FormatException("配置名称无效。");
            return Path.Combine(directory, name + Suffix);
        }

        public SavedLayout Read(string name) { return LayoutFile.Read(FilePath(name)); }

        public string SaveSelection(string title, ProfileSelection selection)
        {
            var label = WithSuffix(ValidName(title) ? title : "配置", " · 所选任务");
            var layout = selection.CreateProfile();
            Directory.CreateDirectory(directory);
            for (;;)
            {
                var name = UniqueName(label);
                var path = FilePath(name);
                try { LayoutFile.WriteNew(path, layout); return name; }
                catch (IOException) { if (!File.Exists(path)) throw; }
            }
        }

        public bool RestoreFromArchive(string title, SavedLayout layout, ISet<string> incomingNames)
        {
            var json = LayoutFile.ProfileJson(layout);
            Directory.CreateDirectory(directory);
            for (var index = 1; ; index++)
            {
                var name = index == 1 ? title : WithSuffix(title, " (" + index + ")");
                if (index != 1 && incomingNames.Contains(name)) continue;
                var path = FilePath(name);
                if (!File.Exists(path))
                {
                    try { LayoutFile.WriteNewProfileJson(path, json); return true; }
                    catch (IOException) { if (!File.Exists(path)) throw; }
                }
                try
                {
                    if (LayoutFile.MatchesProfileJson(path, json)) return false;
                }
                catch (Exception error) { if (!LayoutFile.IsConfigProblem(error)) throw; }
            }
        }

        public string[] Names()
        {
            return Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*" + Suffix)
                .Select(Path.GetFileName).Where(file => file.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
                .Select(file => file.Substring(0, file.Length - Suffix.Length)).Where(ValidName)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray() : new string[0];
        }

        public string Import(string path, SavedLayout layout)
        {
            var file = Path.GetFileName(path);
            var title = file.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)
                ? file.Substring(0, file.Length - Suffix.Length) : Path.GetFileNameWithoutExtension(file);
            if (!ValidName(title)) title = "导入配置";
            if (String.Equals(Path.GetFullPath(path), Path.GetFullPath(FilePath(title)), StringComparison.OrdinalIgnoreCase))
                return title;
            Directory.CreateDirectory(directory);
            var name = UniqueName(title);
            layout.ProfileName = null;
            layout.View = null;
            LayoutFile.WriteNew(FilePath(name), layout);
            return name;
        }

        public string Duplicate(string name)
        {
            var layout = LayoutFile.Read(FilePath(name));
            var copy = UniqueName(WithSuffix(name, " 副本"));
            layout.ProfileName = null;
            layout.View = null;
            LayoutFile.WriteNew(FilePath(copy), layout);
            return copy;
        }

        public string Rename(string name, string value)
        {
            var from = FilePath(name);
            var to = FilePath(value);
            if (String.Equals(from, to, StringComparison.Ordinal)) return name;
            if (String.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            {
                var stage = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".rename");
                File.Move(from, stage);
                try { File.Move(stage, to); }
                catch (IOException error)
                {
                    var recovered = File.Exists(from) ? UniqueName(name) : name;
                    File.Move(stage, FilePath(recovered));
                    if (recovered != name) throw new IOException("原配置保存在「" + recovered + "」。", error);
                    throw;
                }
            }
            else
            {
                if (File.Exists(to)) throw new IOException("已经有同名配置。");
                File.Move(from, to);
            }
            return value;
        }

        public void Export(string name, string path, bool portable)
        {
            var source = FilePath(name);
            if (String.Equals(Path.GetFullPath(path), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择一个不同的导出位置。");
            var layout = LayoutFile.Read(source);
            layout.ProfileName = null;
            layout.View = null;
            if (portable) LayoutFile.MakePortable(layout);
            LayoutFile.Write(path, layout);
        }

        public void Remove(string name)
        {
            var original = FilePath(name);
            Directory.CreateDirectory(removedDirectory);
            var token = DateTime.UtcNow.Ticks.ToString("D19", CultureInfo.InvariantCulture) + "-" +
                Guid.NewGuid().ToString("N").Substring(0, 8);
            var backup = Path.Combine(removedDirectory, token + "--" + name + Suffix);
            File.Move(original, backup);
            removedFile = backup;
            removedName = name;
        }

        public bool CanRestore { get { return FindRemoved(); } }

        private bool FindRemoved()
        {
            if (removedFile != null && File.Exists(removedFile)) return true;
            if (!Directory.Exists(removedDirectory)) return false;
            foreach (var path in Directory.EnumerateFiles(removedDirectory, "*" + Suffix).OrderByDescending(
                value => value, StringComparer.OrdinalIgnoreCase))
            {
                var file = Path.GetFileName(path);
                const int prefix = 30;
                long time;
                if (file.Length <= prefix + Suffix.Length || file.Substring(prefix - 2, 2) != "--" ||
                    !Int64.TryParse(file.Substring(0, 19), NumberStyles.None, CultureInfo.InvariantCulture, out time) ||
                    !file.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)) continue;
                var name = file.Substring(prefix, file.Length - prefix - Suffix.Length);
                if (!ValidName(name)) continue;
                removedFile = path;
                removedName = name;
                return true;
            }
            return false;
        }

        public string RestoreRemoved()
        {
            if (!CanRestore) return null;
            var name = UniqueName(removedName);
            File.Move(removedFile, FilePath(name));
            removedFile = removedName = null;
            return name;
        }

        private string UniqueName(string title)
        {
            var name = title;
            for (var index = 2; File.Exists(FilePath(name)); index++)
                name = WithSuffix(title, " (" + index + ")");
            return name;
        }

        private static string WithSuffix(string name, string suffix)
        {
            var end = Math.Min(name.Length, MaxName - suffix.Length);
            if (end > 0 && Char.IsHighSurrogate(name[end - 1])) end--;
            return name.Substring(0, end).TrimEnd() + suffix;
        }
    }
}
