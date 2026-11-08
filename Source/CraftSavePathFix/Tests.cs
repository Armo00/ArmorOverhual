using System;
using System.IO;
using ArmorOverhaul.CraftPaths;

internal static class Tests
{
    private static int count;
    private static string root, other, vab, sph, nested;

    private static void Check(bool condition, string name)
    {
        count++;
        if (!condition) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS " + name);
    }

    private static void Throws(Action action, string name)
    {
        bool thrown = false;
        try { action(); }
        catch (IOException) { thrown = true; }
        Check(thrown, name);
    }

    private static string Craft(string dir, string name)
    {
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, name + ".craft");
        // Test fixture files only, all under a new GUID-scoped BuildArtifacts directory.
        File.WriteAllText(file, "ship = " + name + "\nversion = 1.12.5\n");
        return file;
    }

    private static int Main()
    {
        try
        {
            root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"), "saves", "NASA-Sol-migration");
            other = Path.Combine(Path.GetDirectoryName(root), "AnotherSave");
            vab = Path.Combine(root, "Ships", "VAB");
            sph = Path.Combine(root, "Ships", "SPH");
            nested = Path.Combine(vab, "Alt_History");
            Directory.CreateDirectory(sph);
            string source = Craft(nested, "A");
            string rootCopy = Craft(vab, "A");
            var doc = new Document(root, 1, source, "A", true);

            Check(PathPolicy.Same(doc.Resolve("A", "A", vab), source), "Save writes to loaded subfolder");
            Check(!PathPolicy.Same(doc.Resolve("A", "A", vab), rootCopy), "same-name root copy untouched");
            Check(PathPolicy.Same(doc.Resolve("A", "A", sph), source), "browsing elsewhere does not move source");
            doc.Validate(source, false);
            Check(!doc.NeedsConfirmation(source), "Save may overwrite its own loaded source");
            string renamed = doc.Resolve("B", "B", vab);
            Check(PathPolicy.Same(renamed, Path.Combine(nested, "B.craft")), "rename stays in loaded directory");
            Check(File.Exists(source), "rename does not delete original");
            Craft(nested, "B");
            Check(doc.NeedsConfirmation(renamed), "rename collision requires confirmation");
            Check(PathPolicy.Same(doc.Source, source), "planning a rename does not commit it");
            doc.Commit(renamed, "B");
            Check(PathPolicy.Same(doc.Resolve("B", "B", vab), renamed), "successful Save As becomes new source");

            string differentFilename = Craft(nested, "DiskFilename");
            doc = new Document(root, 1, differentFilename, "Display Name", true);
            Check(PathPolicy.Same(doc.Resolve("Display Name", "Display Name", vab), differentFilename), "unchanged internal title preserves exact filename");
            Check(PathPolicy.Same(doc.Resolve("Display Name 2", "Display Name 2", vab), Path.Combine(nested, "Display Name 2.craft")), "actual title change creates new filename");
            string chinese = Craft(Path.Combine(nested, "火箭", "月球"), "嫦娥 A");
            doc = new Document(root, 1, chinese, "嫦娥 A", true);
            Check(PathPolicy.Same(doc.Resolve("嫦娥 A", "嫦娥 A", vab), chinese), "Unicode and multilevel folder");
            Check(PathPolicy.Same(chinese.ToUpperInvariant(), chinese), "Windows path case normalization");
            Check(PathPolicy.Same(chinese.Replace('\\', '/'), chinese), "slash normalization");
            Check(!PathPolicy.PlayerCraft(Path.Combine(root, "Ships", "VAB-Other", "A.craft"), root), "directory boundary, not string prefix");
            Check(!PathPolicy.PlayerCraft(Path.Combine(vab, "..", "..", "..", "escape.craft"), root), "path traversal rejected");
            Check(!PathPolicy.PlayerCraft(Path.Combine(other, "Ships", "VAB", "A.craft"), root), "another save is not an owned working file");
            Check(PathPolicy.PlayerCraft(Path.Combine(sph, "Aircraft", "A.craft"), root), "SPH subfolders supported");
            Check(!PathPolicy.PlayerCraft(Path.Combine(nested, "persistent.sfs"), root), "game saves never treated as craft");
            Check(!PathPolicy.PlayerCraft(null, root), "unknown ConfigNode source is not a working file");

            string history = Path.Combine(nested, "A_Backup", "26.11.08_12.00.00.000.craft");
            Check(PathPolicy.Historical(history), "timestamp backup classified as history");
            Check(!PathPolicy.Historical(source), "normal craft not history");
            Check(PathPolicy.Same(PathPolicy.HistoryDirectory(source), Path.Combine(nested, "A_Backup")), "history directory preserves separator and source parent");
            Throws(delegate { PathPolicy.ValidateDestination(history, root); }, "cannot overwrite history as working craft");
            var import = new Document(root, 1, Path.Combine(other, "Ships", "VAB", "A.craft"), "A", false);
            Check(PathPolicy.Same(import.Resolve("A", "A", vab), rootCopy), "cross-save import targets current save");
            Check(import.NeedsConfirmation(rootCopy), "import cannot silently overwrite a root collision");
            Check(!import.Working, "failed/cancelled save does not make imported document writable");
            import.Commit(rootCopy, "A");
            Check(import.Working && PathPolicy.Same(import.Source, rootCopy), "successful import becomes local working document");

            doc = new Document(root, 1, source, "A", true);
            doc.ExplicitDirectory = sph;
            Check(PathPolicy.Same(doc.Resolve("A", "A", vab), Path.Combine(sph, "A.craft")), "explicit default selection overrides source parent");
            doc.Commit(Path.Combine(sph, "A.craft"), "A");
            Check(doc.ExplicitDirectory == null, "successful explicit save clears temporary override");
            Check(PathPolicy.Same(doc.Resolve("A", "A", vab), Path.Combine(sph, "A.craft")), "later Save follows explicit destination");

            string missing = Path.Combine(nested, "Missing.craft");
            doc = new Document(root, 1, missing, "Missing", true);
            Throws(delegate { doc.Validate(missing, false); }, "externally moved source blocks ordinary save");
            doc.Validate(Path.Combine(nested, "Recovered.craft"), true);
            Check(true, "explicit Save As may recover a moved source");
            Throws(delegate { doc.Validate(Path.Combine(vab, "DeletedFolder", "A.craft"), true); }, "missing directory does not fall back to root");
            Throws(delegate { doc.Validate(Path.Combine(other, "Ships", "VAB", "A.craft"), true); }, "destination cannot escape current save");
            File.SetAttributes(source, FileAttributes.ReadOnly);
            Throws(delegate { PathPolicy.ValidateDestination(source, root); }, "read-only target rejected");
            File.SetAttributes(source, FileAttributes.Normal);
            Throws(delegate { PathPolicy.NamedFile(nested, "../escape"); }, "raw filename traversal rejected");
            Throws(delegate { PathPolicy.NamedFile(nested, ""); }, "empty filename rejected");
            Throws(delegate { PathPolicy.NamedFile(nested, "A:B"); }, "invalid Windows filename rejected");
            var directories = new SaveDirectories();
            Check(PathPolicy.Same(directories.Get(root, 1), vab), "new session starts at VAB root");
            Check(directories.Remember(root, 1, nested), "remember selected VAB subfolder independently of craft");
            Check(PathPolicy.Same(directories.Get(root, 1), nested), "new craft inherits selected VAB subfolder");
            Check(PathPolicy.Same(directories.Get(root, 2), sph), "SPH does not inherit VAB subfolder");
            Check(!directories.Remember(root, 2, nested), "reject cross-facility remembered folder");
            Check(PathPolicy.Same(directories.Get(other, 1), Path.Combine(other, "Ships", "VAB")), "another save does not inherit selected directory");
            Check(!directories.Remember(other, 1, nested), "cannot remember another save's directory");
            Check(!directories.Remember(root, 1, Path.Combine(nested, "A_Backup")), "historical backup is not a new-craft working directory");
            Check(directories.Remember(root, 1, vab) && PathPolicy.Same(directories.Get(root, 1), vab), "explicit root selection replaces remembered subfolder");
            Console.WriteLine("PASS: " + count + " policy checks; fixtures retained at " + root);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
