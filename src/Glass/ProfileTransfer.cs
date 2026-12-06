using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GlassClicker
{
    internal sealed class ProfileSelection
    {
        public readonly SavedLayout Source;
        public readonly SavedJob[] Jobs;
        public readonly bool KeepTargets;
        public readonly bool KeepHotkeys;

        public ProfileSelection(SavedLayout source, IEnumerable<int> indices, bool keepTargets, bool keepHotkeys)
        {
            Source = source;
            KeepTargets = keepTargets && !source.Portable;
            KeepHotkeys = keepHotkeys;
            var selected = new HashSet<int>(indices);
            if (selected.Count == 0 || selected.Any(index => (uint)index >= source.Jobs.Count))
                throw new FormatException("请选择要处理的任务。");
            Jobs = source.Jobs.Where((job, index) => selected.Contains(index)).ToArray();
        }

        public SavedJob Copy(SavedJob original)
        {
            var job = original.Copy();
            if (!KeepTargets) job.Target = null;
            if (!KeepHotkeys)
            {
                job.Hotkey = null;
                job.CompiledHotkey = null;
            }
            return job;
        }

        public SavedLayout CreateProfile()
        {
            var layout = new SavedLayout { Version = 1, Shortcut = Source.Shortcut, CompiledShortcut = Source.CompiledShortcut,
                Jobs = Jobs.Select(Copy).ToList() };
            if (!KeepTargets) LayoutFile.MakePortable(layout);
            return layout;
        }
    }

    internal sealed class ProfileMergePlan
    {
        public readonly SavedJob[] Jobs;
        public readonly int Available, Renamed, HotkeyConflicts, GroupsRenamed;
        public bool Fits { get { return Jobs.Length <= Available; } }

        public ProfileMergePlan(ProfileSelection selection, int[] colors, IEnumerable<string> existingNames,
            Func<Shortcut, bool> isReserved, IEnumerable<string> existingGroups = null)
        {
            var names = new HashSet<string>(existingNames.Where(name => name != null), StringComparer.OrdinalIgnoreCase);
            var importedKeys = new List<Shortcut>();
            var groupNames = selection.Jobs.Select(job => job.GroupName).Where(group => group != null)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var mappedGroups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (groupNames.Length != 0)
            {
                var usedGroups = new HashSet<string>(existingGroups ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
                foreach (var group in groupNames)
                    if (usedGroups.Add(group)) mappedGroups.Add(group, group);
                foreach (var group in groupNames)
                {
                    if (mappedGroups.ContainsKey(group)) continue;
                    mappedGroups.Add(group, UniqueName(group, usedGroups));
                    GroupsRenamed++;
                }
            }
            Available = colors.Length;
            Jobs = new SavedJob[selection.Jobs.Length];
            for (var index = 0; index < Jobs.Length; index++)
            {
                var job = selection.Copy(selection.Jobs[index]);
                if (job.GroupName != null) job.GroupName = mappedGroups[job.GroupName];
                job.Name = UniqueName(job.Name, names);
                if (job.Name != selection.Jobs[index].Name) Renamed++;
                if (index < colors.Length) job.Color = colors[index];
                var key = job.ReadHotkey();
                if (key != null && (isReserved(key) || importedKeys.Any(key.SameKeys)))
                {
                    job.Hotkey = null;
                    job.CompiledHotkey = null;
                    HotkeyConflicts++;
                }
                else if (key != null) importedKeys.Add(key);
                Jobs[index] = job;
            }
        }

        private static string UniqueName(string name, HashSet<string> names)
        {
            if (name == null || names.Add(name)) return name;
            for (var number = 2; ; number++)
            {
                var suffix = " (" + number.ToString(CultureInfo.InvariantCulture) + ")";
                var length = Math.Min(name.Length, JobName.Maximum - suffix.Length);
                if (Char.IsHighSurrogate(name[length - 1])) length--;
                var candidate = name.Substring(0, length).TrimEnd() + suffix;
                if (names.Add(candidate)) return candidate;
            }
        }
    }
}
