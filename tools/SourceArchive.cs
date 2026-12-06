using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

internal static class SourceArchive
{
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 4 && args[0] == "snapshot")
                Snapshot(args[1], args[2], args[3]);
            else if ((args.Length == 4 || args.Length == 5) && args[0] == "install")
                Install(args[1], args[2], args[3], args.Length == 5 ? args[4] : null);
            else throw new ArgumentException("Expected snapshot or install arguments.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void Snapshot(string repository, string directory, string destination)
    {
        var include = new List<string> { ".gitignore", "Build.ps1", "README.md", "LICENSE", "tools/SourceArchive.cs" };
        if (File.Exists(Path.Combine(repository, "CHANGELOG.md"))) include.Add("CHANGELOG.md");
        if (File.Exists(Path.Combine(repository, "DESIGN.md"))) include.Add("DESIGN.md");
        include.AddRange(Files(repository, "src", SearchOption.AllDirectories,
            ".cs", ".ico", ".png", ".wav", ".manifest"));
        include.AddRange(Files(repository, "qa", SearchOption.TopDirectoryOnly, ".cs", ".ps1"));
        var names = include.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        foreach (var name in names)
        {
            var target = Path.Combine(directory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(Path.Combine(repository, name), target);
        }

        using (var archive = ZipFile.Open(destination, ZipArchiveMode.Create))
            foreach (var name in names)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using (var source = File.OpenRead(Path.Combine(directory, name)))
                using (var output = entry.Open()) source.CopyTo(output);
            }
    }

    private static IEnumerable<string> Files(string root, string folder, SearchOption search, params string[] extensions)
    {
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1;
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, folder), "*", search))
            if (extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                yield return path.Substring(prefix).Replace('\\', '/');
    }

    private static void Install(string executable, string sourceZip, string destination, string package)
    {
        var assembly = Assembly.Load(File.ReadAllBytes(executable));
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;
        if (!Regex.IsMatch(version, @"^[0-9]+\.[0-9]+\.[0-9]+(?:-[a-zA-Z0-9.]+)?$"))
            throw new InvalidDataException("The version cannot be used in package filenames.");

        using (var expected = File.OpenRead(sourceZip))
        using (var embedded = assembly.GetManifestResourceStream("ArcGlow.Source.zip"))
        using (var sha = SHA256.Create())
        {
            if (embedded == null || !sha.ComputeHash(expected).SequenceEqual(sha.ComputeHash(embedded)))
                throw new InvalidDataException("The executable does not contain its matching source archive.");
        }

        CopyAtomically(executable, destination);
        if (package == null)
        {
            Console.WriteLine(version);
            return;
        }
        var portable = Path.Combine(package, "ArcGlow-v" + version + "-Portable.exe");
        var source = Path.Combine(package, "ArcGlow-v" + version + "-Source.zip");
        CopyAtomically(executable, portable);
        CopyAtomically(sourceZip, source);
        Console.WriteLine(version);
    }

    private static void CopyAtomically(string from, string to)
    {
        var temporary = to + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(from, temporary);
            if (File.Exists(to)) File.Replace(temporary, to, null);
            else File.Move(temporary, to);
        }
        finally { File.Delete(temporary); }
    }
}
