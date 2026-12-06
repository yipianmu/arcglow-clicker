using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace GlassClicker
{
    internal enum TaskShortcutMode { Toggle, Once, WhileHeld }

    internal sealed class SavedLayout
    {
        internal Shortcut CompiledShortcut;
        public int Version { get; set; }
        public string Shortcut { get; set; }
        public int? HubLeft { get; set; }
        public int? HubTop { get; set; }
        public int? OutputLeft { get; set; }
        public int? OutputTop { get; set; }
        public string ProfileName { get; set; }
        public bool Portable { get; set; }
        public SavedView View { get; set; }
        public List<SavedJob> Jobs { get; set; }
    }

    internal sealed class SavedView
    {
        public bool Expanded { get; set; }
        public int? EditorColor { get; set; }
        public bool OutputOpen { get; set; }
        public int? OutputAnchorColor { get; set; }
        public int? PanelLeft { get; set; }
        public int? PanelTop { get; set; }
    }

    internal sealed class SavedJob
    {
        internal ActionSequence CompiledAction;
        internal Shortcut CompiledHotkey;
        internal SavedJob Copy() { return (SavedJob)MemberwiseClone(); }
        internal Shortcut ReadHotkey()
        {
            if (String.IsNullOrWhiteSpace(Hotkey)) return null;
            return CompiledHotkey != null && CompiledHotkey.Text == Hotkey ? CompiledHotkey : Shortcut.Parse(Hotkey);
        }
        public string Name { get; set; }
        public string GroupName { get; set; }
        public bool SkipGroupStart { get; set; }
        public string Action { get; set; }
        public decimal Interval { get; set; }
        public int Delay { get; set; }
        public int Hold { get; set; }
        public bool ContinuousHold { get; set; }
        public long Count { get; set; }
        public bool Infinite { get; set; }
        public int Color { get; set; }
        public int Left { get; set; }
        public int Top { get; set; }
        public int? EditorLeft { get; set; }
        public int? EditorTop { get; set; }
        public int IntervalVariation { get; set; }
        public int RunSeconds { get; set; }
        public bool ForegroundOnly { get; set; }
        public int LostWindowSeconds { get; set; }
        public int IdleSeconds { get; set; }
        public string Hotkey { get; set; }
        public TaskShortcutMode HotkeyMode { get; set; }
        public SavedTarget Target { get; set; }
    }

    internal static class JobName
    {
        public const int Maximum = 40;

        public static string Normalize(string value, string field = "任务名称")
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            var name = value.Trim();
            if (name.Length > Maximum) throw new FormatException(field + "最多 40 个字符。");
            foreach (var character in name)
                if (Char.IsControl(character)) throw new FormatException(field + "只能用单行文字。");
            return name;
        }

        public static string Copy(string name)
        {
            if (String.IsNullOrEmpty(name)) return null;
            const string suffix = " 副本";
            var length = Math.Min(name.Length, Maximum - suffix.Length);
            if (Char.IsHighSurrogate(name[length - 1])) length--;
            return name.Substring(0, length).TrimEnd() + suffix;
        }
    }

    internal sealed class AppSettings
    {
        public const string DefaultShortcut = "F10";
        public const string DefaultEmergencyKey = "Ctrl+Shift+F10";
        public const int DefaultInterfaceVolume = 32;
        public bool TutorialSeen { get; set; }
        public string EmergencyKey { get; set; }
        public string GroupPauseHotkey { get; set; }
        public bool PauseOthersWhileEditing { get; set; }
        public bool PauseOnSystemInactivity { get; set; }
        public bool RememberPanelPosition { get; set; }
        public bool RestoreLayoutOnStart { get; set; }
        public bool AlwaysOnTop { get; set; }
        public bool ShowClickCounts { get; set; }
        public bool IntervalAsRate { get; set; }
        public bool InterfaceSounds { get; set; }
        public bool RepeatClickSuggestions { get; set; }
        public bool SlowRepeatCadence { get; set; }
        public bool TrayOnlyRepeatSuggestions { get; set; }
        public string[] PausedRepeatApplications { get; set; }
        public long RepeatPauseUntilUtcTicks { get; set; }
        public long RepeatPauseDurationTicks { get; set; }
        public int? InterfaceSoundVolume { get; set; }
        public int OutlineStrength { get; set; }

        public AppSettings()
        {
            EmergencyKey = DefaultEmergencyKey;
            PauseOthersWhileEditing = true;
            RestoreLayoutOnStart = true;
            AlwaysOnTop = true;
            ShowClickCounts = true;
            RepeatClickSuggestions = true;
            OutlineStrength = 100;
        }
    }

    internal static class RepeatTiming
    {
        public const int Precision = 3, RatePrecision = 6;
        public const int MaximumCount = 9999999, MaximumDelay = 172800000, MaximumHold = 60000;
        public const decimal MinimumInterval = 10, MaximumInterval = 60000;
        public const decimal MinimumRate = 0.016667m, MaximumRate = 100m;

        public static string Format(decimal value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }
        public static string Store(decimal milliseconds) { return milliseconds.ToString("0.######", CultureInfo.InvariantCulture); }

        public static string NormalizeNumber(string text, bool allowDecimal)
        {
            text = text.Trim();
            char[] normalized = null;
            for (var index = 0; index < text.Length; index++)
            {
                var value = text[index];
                var next = value >= '０' && value <= '９' ? (char)('0' + value - '０') :
                    allowDecimal && (value == '．' || value == ',' || value == '，') ? '.' : value;
                if (value == next) continue;
                if (normalized == null) normalized = text.ToCharArray();
                normalized[index] = next;
            }
            return normalized == null ? text : new string(normalized);
        }
    }

    internal static class LayoutFile
    {
        public const int MaxJobs = 12;
        public const int MaxVariation = 60000, MaxRunSeconds = 86400, MaxLostWindowSeconds = 3600, MaxIdleSeconds = 3600;
        private const int MaxLayoutBytes = 1024 * 1024, MaxSettingsBytes = 8192;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly object Writes = new object();
        [ThreadStatic] private static JavaScriptSerializer layoutSerializer;
        [ThreadStatic] private static JavaScriptSerializer settingsSerializer;

        public static SavedLayout Read(string path)
        {
            return ParseLayout(ReadBounded(path, MaxLayoutBytes));
        }

        internal static SavedLayout ParseLayout(string text)
        {
            var layout = Serializer(MaxLayoutBytes).Deserialize<SavedLayout>(text);
            if (layout == null || layout.Version != 1 || layout.Jobs == null || layout.Jobs.Count > MaxJobs)
                throw new FormatException("请选择弧光连点器保存的配置。");
            layout.CompiledShortcut = Shortcut.Parse(layout.Shortcut ?? AppSettings.DefaultShortcut);
            layout.Shortcut = layout.CompiledShortcut.Text;
            var colors = 0;
            Dictionary<string, string> groups = null;
            var parsedActions = layout.Jobs.Count > 1 ? new Dictionary<string, ActionSequence>(StringComparer.Ordinal) : null;
            for (var index = 0; index < layout.Jobs.Count; index++)
            {
                var job = layout.Jobs[index];
                if (job == null || job.Interval < RepeatTiming.MinimumInterval || job.Interval > RepeatTiming.MaximumInterval ||
                    job.Delay < 0 || job.Delay > RepeatTiming.MaximumDelay ||
                    job.Hold < 0 || job.Hold > RepeatTiming.MaximumHold || job.IntervalVariation < 0 || job.IntervalVariation > MaxVariation ||
                    job.RunSeconds < 0 || job.RunSeconds > MaxRunSeconds ||
                    job.LostWindowSeconds < 0 || job.LostWindowSeconds > MaxLostWindowSeconds ||
                    job.IdleSeconds < 0 || job.IdleSeconds > MaxIdleSeconds ||
                    (uint)job.HotkeyMode > (uint)TaskShortcutMode.WhileHeld ||
                    job.Count < 1 || job.Count > RepeatTiming.MaximumCount || (uint)job.Color >= MaxJobs ||
                    (colors & (1 << job.Color)) != 0)
                    throw new FormatException("第 " + (index + 1) + " 枚的时间、次数或任务颜色超出范围。");
                colors |= 1 << job.Color;
                if (!layout.Portable && !SavedTarget.ValidLearnedClicks(job.Target))
                    throw new FormatException("第 " + (index + 1) + " 枚任务的建议点击位置无效。");
                try
                {
                    job.Name = JobName.Normalize(job.Name);
                    job.GroupName = JobName.Normalize(job.GroupName, "分组名");
                    if (job.GroupName != null)
                    {
                        if (groups == null) groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        string canonical;
                        if (groups.TryGetValue(job.GroupName, out canonical)) job.GroupName = canonical;
                        else groups.Add(job.GroupName, job.GroupName);
                    }
                }
                catch (FormatException error)
                {
                    throw new FormatException("第 " + (index + 1) + " 枚的名称有误。" + error.Message);
                }
                try
                {
                    ActionSequence action;
                    if (parsedActions == null || job.Action == null || !parsedActions.TryGetValue(job.Action, out action))
                    {
                        action = ActionSequence.Parse(job.Action);
                        if (parsedActions != null) parsedActions.Add(job.Action, action);
                    }
                    job.CompiledAction = action;
                    if (!action.CanHold) job.ContinuousHold = false;
                }
                catch (FormatException error)
                {
                    throw new FormatException("第 " + (index + 1) + " 枚的动作有误。" + error.Message);
                }
                try
                {
                    job.CompiledHotkey = job.ReadHotkey();
                    job.Hotkey = job.CompiledHotkey == null ? null : job.CompiledHotkey.Text;
                }
                catch (FormatException error)
                {
                    throw new FormatException("第 " + (index + 1) + " 枚的快捷键有误。" + error.Message);
                }
            }
            if (layout.Portable) MakePortable(layout);
            return layout;
        }

        public static void MakePortable(SavedLayout layout)
        {
            layout.Portable = true;
            layout.ProfileName = null;
            layout.View = null;
            layout.HubLeft = layout.HubTop = layout.OutputLeft = layout.OutputTop = null;
            foreach (var job in layout.Jobs)
            {
                job.Target = null;
                job.EditorLeft = job.EditorTop = null;
                job.Left = job.Top = 0;
            }
        }

        public static AppSettings ReadSettings(string path)
        {
            if (!File.Exists(path)) return new AppSettings();
            return ParseSettings(ReadBounded(path, MaxSettingsBytes));
        }

        private static AppSettings ParseSettings(string text)
        {
            var settings = Serializer(MaxSettingsBytes).Deserialize<AppSettings>(text);
            if (settings == null) throw new FormatException("设置文件为空。");
            try { settings.EmergencyKey = Shortcut.Parse(settings.EmergencyKey).Text; }
            catch (FormatException) { settings.EmergencyKey = AppSettings.DefaultEmergencyKey; }
            if (!String.IsNullOrWhiteSpace(settings.GroupPauseHotkey))
            {
                try { settings.GroupPauseHotkey = Shortcut.Parse(settings.GroupPauseHotkey).Text; }
                catch (FormatException) { settings.GroupPauseHotkey = null; }
            }
            settings.OutlineStrength = Math.Max(0, Math.Min(100, settings.OutlineStrength));
            // Earlier releases enabled sounds automatically and did not store a volume.
            if (!settings.InterfaceSoundVolume.HasValue) settings.InterfaceSounds = false;
            settings.InterfaceSoundVolume = Math.Max(0, Math.Min(100,
                settings.InterfaceSoundVolume ?? AppSettings.DefaultInterfaceVolume));
            return settings;
        }

        private static JavaScriptSerializer Serializer(int limit)
        {
            if (limit == MaxSettingsBytes) return settingsSerializer ?? (settingsSerializer = NewSerializer(limit));
            return layoutSerializer ?? (layoutSerializer = NewSerializer(limit));
        }

        private static JavaScriptSerializer NewSerializer(int limit)
        {
            return new JavaScriptSerializer { MaxJsonLength = limit, RecursionLimit = 24 };
        }
        internal static string ProfileJson(SavedLayout value)
        {
            return Serializer(MaxLayoutBytes).Serialize(value);
        }

        internal static bool MatchesProfileJson(string path, string profile)
        {
            var existing = ReadBounded(path, MaxLayoutBytes);
            if (String.Equals(existing, profile, StringComparison.Ordinal)) return true;
            var normalized = ProfileJson(ParseLayout(existing));
            if (String.Equals(normalized, profile, StringComparison.Ordinal)) return true;
            if (normalized.Length != profile.Length) return false;
            var serializer = Serializer(MaxLayoutBytes);
            return SameJsonValue(serializer.DeserializeObject(normalized), serializer.DeserializeObject(profile));
        }

        private static bool SameJsonValue(object left, object right)
        {
            var leftObject = left as IDictionary<string, object>;
            if (leftObject != null)
            {
                var rightObject = right as IDictionary<string, object>;
                if (rightObject == null || leftObject.Count != rightObject.Count) return false;
                foreach (var item in leftObject)
                {
                    object value;
                    if (!rightObject.TryGetValue(item.Key, out value) || !SameJsonValue(item.Value, value)) return false;
                }
                return true;
            }
            var leftList = left as IList;
            if (leftList != null)
            {
                var rightList = right as IList;
                if (rightList == null || leftList.Count != rightList.Count) return false;
                for (var index = 0; index < leftList.Count; index++)
                    if (!SameJsonValue(leftList[index], rightList[index])) return false;
                return true;
            }
            return Object.Equals(left, right);
        }

        internal static void WriteNewProfileJson(string path, string profile)
        {
            if (Utf8.GetByteCount(profile) > MaxLayoutBytes) throw new FormatException("保存内容超出允许的大小。");
            lock (Writes) WriteAtomically(path, temporary => WriteText(temporary, profile), create: true);
        }

        public static string ReadBounded(string path, int limit)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                var bytes = stream.Length;
                if (bytes > limit) throw new FormatException("文件超出允许的大小。");
                var bufferSize = (int)Math.Max(128, Math.Min(bytes, 1024));
                using (var reader = new StreamReader(stream, Utf8, true, bufferSize))
                {
                    var text = reader.ReadToEnd();
                    if (text.Length > limit) throw new FormatException("文件超出允许的大小。");
                    return text;
                }
            }
        }

        public static bool ExistsWithBackup(string path) { return File.Exists(path) || File.Exists(path + ".bak"); }

        public static SavedLayout ReadSession(string path, out bool recovered)
        {
            return ReadWithBackup(path, name => Read(name), out recovered);
        }

        public static AppSettings ReadSessionSettings(string path, out bool recovered)
        {
            recovered = false;
            if (!ExistsWithBackup(path)) return new AppSettings();
            return ReadWithBackup(path, name => ParseSettings(ReadBounded(name, MaxSettingsBytes)), out recovered);
        }

        private static T ReadWithBackup<T>(string path, Func<string, T> read, out bool recovered)
        {
            recovered = false;
            try { return read(path); }
            catch (Exception original)
            {
                if (!IsConfigProblem(original) || !File.Exists(path + ".bak")) throw;
                try
                {
                    var backup = read(path + ".bak");
                    recovered = true;
                    return backup;
                }
                catch (Exception error)
                {
                    if (!IsConfigProblem(error)) throw;
                    throw new FormatException("当前文件和上一份备份均无法读取。" + original.Message, original);
                }
            }
        }

        public static void Write(string path, object value)
        {
            WriteJson(path, value, false, false);
        }

        public static void WriteNew(string path, object value)
        {
            WriteJson(path, value, false, true);
        }

        public static void WriteSession(string path, object value)
        {
            WriteJson(path, value, true, false);
        }

        private static void WriteJson(string path, object value, bool preserve, bool create)
        {
            var settings = value is AppSettings;
            var limit = settings ? MaxSettingsBytes : MaxLayoutBytes;
            var text = Serializer(limit).Serialize(value);
            if (Utf8.GetByteCount(text) > limit) throw new FormatException("保存内容超出允许的大小。");
            lock (Writes)
            {
                string backup = null;
                if (!create && File.Exists(path))
                {
                    try
                    {
                        var previous = ReadBounded(path, limit);
                        if (String.Equals(previous, text, StringComparison.Ordinal)) return;
                        if (preserve)
                        {
                            if (settings) ParseSettings(previous);
                            else ParseLayout(previous);
                            backup = path + ".bak";
                        }
                    }
                    catch (Exception error)
                    {
                        if (!IsConfigProblem(error)) throw;
                    }
                }
                WriteAtomically(path, temporary => WriteText(temporary, text), backup, create);
            }
        }

        public static bool IsConfigProblem(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is FormatException ||
                error is ArgumentException || error is InvalidOperationException || error is NotSupportedException ||
                error is OverflowException ||
                error is System.Security.SecurityException || error is System.Runtime.InteropServices.ExternalException;
        }

        public static void WriteTextAtomically(string path, string text, bool create = false)
        {
            WriteAtomically(path, temporary => WriteText(temporary, text), create: create);
        }

        private static void WriteText(string path, string text)
        {
            var bytes = Utf8.GetBytes(text);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        public static void WriteAtomically(string path, Action<string> write, string backup = null, bool create = false)
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                write(temporary);
                if (!create && File.Exists(path)) File.Replace(temporary, path, backup);
                else File.Move(temporary, path);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal sealed class Shortcut
    {
        public readonly string Text;
        public readonly int Key;
        public readonly uint Modifiers;
        public Shortcut(string text, int key, uint modifiers) { Text = text; Key = key; Modifiers = modifiers; }

        public bool SameKeys(Shortcut other) { return other != null && Key == other.Key && Modifiers == other.Modifiers; }

        public bool PhysicallyHeld()
        {
            return NativeInput.IsHeld(Key) &&
                ((Modifiers & 1) == 0 || NativeInput.IsHeld(0x12)) &&
                ((Modifiers & 2) == 0 || NativeInput.IsHeld(0x11)) &&
                ((Modifiers & 4) == 0 || NativeInput.IsHeld(0x10)) &&
                ((Modifiers & 8) == 0 || NativeInput.IsHeld(0x5B) || NativeInput.IsHeld(0x5C));
        }

        public bool MatchesMessage(IntPtr arguments)
        {
            return MatchesMessage(arguments, Key, Modifiers);
        }

        internal static bool MatchesMessage(IntPtr arguments, int key, uint modifiers)
        {
            var packed = unchecked((uint)arguments.ToInt64());
            return (packed >> 16) == key && (packed & 0x0f) == modifiers;
        }

        public static Shortcut Parse(string text)
        {
            var keys = ActionSequence.Parse(text);
            if (keys.Steps.Length != 1 || keys.Steps[0].Delay != 0 || keys.Steps[0].Hold.HasValue)
                throw new FormatException("快捷键只需要一个无延时的组合键。");
            int trigger = 0;
            uint mods = 0;
            foreach (var key in keys.Steps[0].Inputs)
            {
                switch (ActionSequence.Normalize(key))
                {
                    case 0x10: mods |= 4; break;
                    case 0x11: mods |= 2; break;
                    case 0x12: mods |= 1; break;
                    case 0x5B: mods |= 8; break;
                    default:
                        if (key < 1 || trigger != 0) throw new FormatException("快捷键需要一个键盘主键。");
                        trigger = key;
                        break;
                }
            }
            if (trigger == 0) throw new FormatException("快捷键需要一个键盘主键。");
            var label = String.Join("+", keys.Steps[0].Inputs.Select(ActionSequence.Normalize).Distinct().Select(ActionSequence.Name));
            return new Shortcut(label, trigger, mods);
        }
    }
}
