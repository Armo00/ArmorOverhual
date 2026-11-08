using System;
using System.IO;
using System.Linq;

namespace ArmorOverhaul.CraftPaths
{
    // Pure path/state policy. No Unity or KSP dependencies; exercised by Tests.cs.
    internal static class PathPolicy
    {
        internal static string Full(string path)
        {
            return Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        internal static bool Same(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return false;
            try { return string.Equals(Full(left), Full(right), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }

        internal static bool Inside(string path, string directory)
        {
            try
            {
                return Full(path).StartsWith(Full(directory) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        internal static bool PlayerCraft(string path, string saveRoot)
        {
            return !string.IsNullOrEmpty(path) &&
                string.Equals(Path.GetExtension(path), ".craft", StringComparison.OrdinalIgnoreCase) &&
                (Inside(path, Path.Combine(saveRoot, "Ships", "VAB")) ||
                 Inside(path, Path.Combine(saveRoot, "Ships", "SPH")));
        }

        internal static bool Historical(string path)
        {
            return Full(path).Split(Path.DirectorySeparatorChar).Any(p =>
                p.EndsWith("_Backup", StringComparison.OrdinalIgnoreCase));
        }

        internal static void ValidateDestination(string path, string saveRoot)
        {
            if (!PlayerCraft(path, saveRoot) || Historical(path))
                throw new IOException("Target must be a working .craft inside this save's Ships/VAB or Ships/SPH: " + path);
            string root = Inside(path, Path.Combine(saveRoot, "Ships", "VAB"))
                ? Path.Combine(saveRoot, "Ships", "VAB") : Path.Combine(saveRoot, "Ships", "SPH");
            // GetFullPath alone does not stop directory junctions escaping the current save.
            for (DirectoryInfo dir = new DirectoryInfo(Path.GetDirectoryName(Full(path)));
                dir != null; dir = dir.Parent)
            {
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked/junction save directories require an explicit supported path: " + dir.FullName);
                if (Same(dir.FullName, saveRoot)) break;
            }
            if (!Directory.Exists(root) || !Directory.Exists(Path.GetDirectoryName(path)))
                throw new DirectoryNotFoundException("Craft directory no longer exists: " + Path.GetDirectoryName(path));
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                throw new IOException("Craft is read-only: " + path);
        }

        internal static string NamedFile(string directory, string sanitizedName)
        {
            if (string.IsNullOrWhiteSpace(sanitizedName) ||
                sanitizedName != Path.GetFileName(sanitizedName) ||
                sanitizedName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new IOException("Invalid craft filename: " + sanitizedName);
            return Full(Path.Combine(directory, sanitizedName + ".craft"));
        }

        internal static string HistoryDirectory(string craftPath)
        {
            return Path.Combine(Path.GetDirectoryName(Full(craftPath)),
                Path.GetFileNameWithoutExtension(craftPath) + "_Backup");
        }
    }

    // Session-only UI location, independent of the currently loaded .craft.
    // Each save and editor facility has its own directory; no settings files are written.
    internal sealed class SaveDirectories
    {
        private readonly System.Collections.Generic.Dictionary<string, string> directories =
            new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static string Key(string saveRoot, int facility) { return PathPolicy.Full(saveRoot) + "|" + facility; }
        private static string Root(string saveRoot, int facility)
        { return Path.Combine(PathPolicy.Full(saveRoot), "Ships", facility == 2 ? "SPH" : "VAB"); }

        internal bool Remember(string saveRoot, int facility, string directory)
        {
            if (string.IsNullOrEmpty(directory)) return false;
            string root = Root(saveRoot, facility);
            if ((!PathPolicy.Same(directory, root) && !PathPolicy.Inside(directory, root)) ||
                PathPolicy.Historical(directory) || !Directory.Exists(directory)) return false;
            directories[Key(saveRoot, facility)] = PathPolicy.Full(directory);
            return true;
        }

        internal string Get(string saveRoot, int facility)
        {
            string directory;
            return directories.TryGetValue(Key(saveRoot, facility), out directory) ? directory : Root(saveRoot, facility);
        }
    }

    internal sealed class Document
    {
        internal readonly string SaveRoot;
        internal readonly int Facility;
        internal string Source;
        internal string SavedTitle;
        internal string ExplicitDirectory;
        internal bool Working;

        internal Document(string saveRoot, int facility, string source, string title, bool working)
        {
            SaveRoot = PathPolicy.Full(saveRoot);
            Facility = facility;
            Source = string.IsNullOrEmpty(source) ? null : PathPolicy.Full(source);
            SavedTitle = title;
            Working = working;
        }

        internal string Resolve(string title, string sanitizedName, string defaultDirectory)
        {
            if (!string.IsNullOrEmpty(ExplicitDirectory))
                return PathPolicy.NamedFile(ExplicitDirectory, sanitizedName);
            if (Working)
            {
                if (string.Equals(title, SavedTitle, StringComparison.Ordinal)) return Source;
                return PathPolicy.NamedFile(Path.GetDirectoryName(Source), sanitizedName);
            }
            return PathPolicy.NamedFile(defaultDirectory, sanitizedName);
        }

        internal void Validate(string target, bool explicitSave)
        {
            PathPolicy.ValidateDestination(target, SaveRoot);
            if (Working && !explicitSave && string.IsNullOrEmpty(ExplicitDirectory) && !File.Exists(Source))
                throw new FileNotFoundException("Source was moved/deleted; choose a save location explicitly.", Source);
        }

        internal bool NeedsConfirmation(string target)
        {
            return File.Exists(target) && !(Working && PathPolicy.Same(target, Source));
        }

        internal void Commit(string target, string title)
        {
            Source = PathPolicy.Full(target);
            SavedTitle = title;
            Working = true;
            ExplicitDirectory = null;
        }
    }
}
