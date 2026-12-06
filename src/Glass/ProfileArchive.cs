using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;

namespace GlassClicker
{
    internal static class ProfileArchive
    {
        private const string ManifestFile = "arcglow-profiles.json";
        private const int MaxProfiles = 256, MaxProfileSize = 1024 * 1024, MaxManifestSize = 128 * 1024;
        private const int MaximumPayload = 64 * 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        public sealed class Manifest
        {
            public int Version { get; set; }
            public List<string> Names { get; set; }
        }

        public struct Result
        {
            public int Restored, Existing;
            public string Error;
        }

        public static int Export(ProfileStore source, string path, bool portable)
        {
            var names = source.Names();
            if (names.Length == 0) throw new FormatException("目前没有已保存的配置。");
            if (names.Length > MaxProfiles) throw new FormatException("单份备份最多包含 256 个配置。");
            LayoutFile.WriteAtomically(path, temporary =>
            {
                using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
                {
                    var buffer = new byte[0];
                    var manifest = new Manifest { Version = 1, Names = new List<string>(names) };
                    WriteEntry(archive, ManifestFile, Serializer().Serialize(manifest), MaxManifestSize, ref buffer);
                    var bytes = 0;
                    for (var index = 0; index < names.Length; index++)
                    {
                        var layout = source.Read(names[index]);
                        layout.ProfileName = null;
                        layout.View = null;
                        if (portable) LayoutFile.MakePortable(layout);
                        bytes += WriteEntry(archive, EntryName(index), LayoutFile.ProfileJson(layout), MaxProfileSize, ref buffer);
                        if (bytes > MaximumPayload) throw new FormatException("配置库内容超过 64 MiB。");
                    }
                }
            });
            return names.Length;
        }

        public static Result Restore(ProfileStore target, string path)
        {
            Manifest manifest;
            HashSet<string> incomingNames;
            var layouts = new List<SavedLayout>();
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length > MaximumPayload + MaxManifestSize) throw new FormatException("配置备份文件过大。");
                using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
                {
                    if (archive.Entries.Count == 0 || archive.Entries.Count > MaxProfiles + 1)
                        throw new FormatException("配置备份的条目数量有误。");
                    var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in archive.Entries)
                        if (!unique.Add(entry.FullName)) throw new FormatException("备份中有重复的 ZIP 条目。");
                    var buffer = new byte[0];
                    var manifestEntry = archive.GetEntry(ManifestFile);
                    manifest = Serializer().Deserialize<Manifest>(ReadEntry(manifestEntry, EntrySize(manifestEntry, MaxManifestSize), ref buffer));
                    if (manifest == null || manifest.Version != 1 || manifest.Names == null || manifest.Names.Count == 0 ||
                        manifest.Names.Count != archive.Entries.Count - 1)
                        throw new FormatException("请选择弧光创建的配置备份。");
                    var entries = VerifyEntries(archive, manifest.Names, out incomingNames);
                    for (var index = 0; index < entries.Length; index++)
                    {
                        var name = manifest.Names[index];
                        try
                        {
                            var entry = entries[index];
                            var text = ReadEntry(entry, (int)entry.Length, ref buffer);
                            var layout = LayoutFile.ParseLayout(text);
                            layout.ProfileName = null;
                            layout.View = null;
                            layouts.Add(layout);
                        }
                        catch (Exception error)
                        {
                            if (!LayoutFile.IsConfigProblem(error)) throw;
                            throw new FormatException("备份内的「" + name + "」无效。" + error.Message, error);
                        }
                    }
                }
            }

            var result = new Result();
            for (var index = 0; index < layouts.Count; index++)
            {
                try
                {
                    if (target.RestoreFromArchive(manifest.Names[index], layouts[index], incomingNames)) result.Restored++;
                    else result.Existing++;
                }
                catch (Exception error)
                {
                    if (!LayoutFile.IsConfigProblem(error)) throw;
                    result.Error = "在「" + manifest.Names[index] + "」处停止。" + error.Message;
                    break;
                }
            }
            return result;
        }

        private static ZipArchiveEntry[] VerifyEntries(ZipArchive archive, IList<string> names, out HashSet<string> incomingNames)
        {
            incomingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entries = new ZipArchiveEntry[names.Count];
            var bytes = 0L;
            for (var index = 0; index < names.Count; index++)
            {
                var name = names[index];
                if (!ProfileStore.ValidName(name) || !incomingNames.Add(name)) throw new FormatException("配置备份包含无效或重复名称。");
                var entry = archive.GetEntry(EntryName(index));
                bytes += EntrySize(entry, MaxProfileSize);
                if (bytes > MaximumPayload) throw new FormatException("解压后的配置库内容超过 64 MiB。");
                entries[index] = entry;
            }
            return entries;
        }

        private static string EntryName(int index)
        {
            return "profiles/" + index.ToString("D4", CultureInfo.InvariantCulture) + ProfileStore.Suffix;
        }

        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaxManifestSize, RecursionLimit = 8 };
        }

        private static int WriteEntry(ZipArchive archive, string name, string value, int limit, ref byte[] buffer)
        {
            var size = Utf8.GetByteCount(value);
            if (size > limit) throw new FormatException("配置超出备份所允许的大小。");
            Reserve(ref buffer, size);
            Utf8.GetBytes(value, 0, value.Length, buffer, 0);
            using (var output = archive.CreateEntry(name, CompressionLevel.Optimal).Open())
                output.Write(buffer, 0, size);
            return size;
        }

        private static int EntrySize(ZipArchiveEntry entry, int limit)
        {
            if (entry == null) throw new FormatException("配置备份缺少所需条目。");
            var size = entry.Length;
            if (size < 0 || size > limit) throw new FormatException("备份内的配置过大。");
            return (int)size;
        }

        private static string ReadEntry(ZipArchiveEntry entry, int size, ref byte[] buffer)
        {
            Reserve(ref buffer, size);
            using (var input = entry.Open())
            {
                var read = 0;
                while (read < size)
                {
                    var count = input.Read(buffer, read, size - read);
                    if (count == 0) throw new FormatException("备份内的配置不完整。");
                    read += count;
                }
                if (input.ReadByte() != -1) throw new FormatException("备份内的配置大小不符。");
            }
            return Utf8.GetString(buffer, 0, size);
        }

        private static void Reserve(ref byte[] buffer, int size)
        {
            if (buffer.Length < size) buffer = new byte[Math.Max(size, Math.Min(MaxProfileSize, buffer.Length * 2))];
        }
    }
}
