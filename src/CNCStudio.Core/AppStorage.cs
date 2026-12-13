using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CNCStudio.Core;

/// <summary>Per-computer settings. Always stored locally: it says where everything else lives.</summary>
public sealed class AppSettings
{
    /// <summary>A folder that a sync client (Google Drive for desktop, OneDrive, Dropbox) keeps in step
    /// between computers. Null = everything stays on this computer.</summary>
    public string? SyncFolder { get; set; }

    /// <summary>The main window's size and place when it was last closed (null = default size, centred).</summary>
    public WindowPlacement? MainWindow { get; set; }

    /// <summary>The flat, dark look (Theme.xaml). Null = on; false = Windows' own controls, as before 0.9.19.</summary>
    public bool? ModernLook { get; set; }

    /// <summary>The material's rulers (Design's 2D rulers, the material ruler in 3D). Null = on.</summary>
    public bool? ShowStockRuler { get; set; }

    /// <summary>The table's (work area's) rulers (Maskin's 2D rulers, the table ruler in 3D). Null = on.</summary>
    public bool? ShowTableRuler { get; set; }

    /// <summary>Sound when a program is done, waits at M0, is stopped or the machine raises an alarm. Null = on.</summary>
    public bool? NotifySound { get; set; }

    /// <summary>The jog presets Precis, Normal and Snabb as saved with the save button in Maskinstyrning. Null = the defaults.</summary>
    public List<Grbl.JogPreset?>? JogPresets { get; set; }

    /// <summary>The jog preset chosen when it was last saved (0 Precis, 1 Normal, 2 Snabb). Null = Normal.</summary>
    public int? JogPresetIndex { get; set; }
}

/// <summary>A window's size and place on the screen, in WPF units (1/96 inch).</summary>
public sealed class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }

    /// <summary>
    /// The placement to use on a screen area (the virtual screen, all monitors together), or null if the
    /// window would end up out of sight (e.g. it was closed on a monitor that is no longer connected).
    /// The size is kept within the minimum size and the screen; the title bar must be on the screen.
    /// </summary>
    public WindowPlacement? FitTo(double screenLeft, double screenTop, double screenWidth, double screenHeight, double minWidth, double minHeight)
    {
        if (!(Width > 0 && Height > 0) || !double.IsFinite(Left) || !double.IsFinite(Top) || screenWidth <= 0 || screenHeight <= 0) return null;
        double w = Math.Min(Math.Max(Width, minWidth), screenWidth), h = Math.Min(Math.Max(Height, minHeight), screenHeight);
        // At least 120 units of the title bar (its top 30 units) must be on the screen to grab the window.
        double visibleX = Math.Min(Left + w, screenLeft + screenWidth) - Math.Max(Left, screenLeft);
        bool titleOnScreen = Top >= screenTop - 1 && Top + 30 <= screenTop + screenHeight;
        if (visibleX < 120 || !titleOnScreen) return null;
        return new WindowPlacement { Left = Left, Top = Top, Width = w, Height = h, Maximized = Maximized };
    }

    /// <summary>
    /// Where a window's top-left corner should be so the whole window is on the screen area; a window larger
    /// than the area keeps its top-left corner (and so its title bar) on it. Unchanged when it already fits.
    /// </summary>
    public static (double Left, double Top) KeepOnScreen(double left, double top, double width, double height,
        double screenLeft, double screenTop, double screenWidth, double screenHeight)
    {
        static double Clamp(double v, double start, double size, double length) =>
            !double.IsFinite(v) ? start : Math.Max(start, Math.Min(v, start + Math.Max(0, length - size)));
        return (Clamp(left, screenLeft, width, screenWidth), Clamp(top, screenTop, height, screenHeight));
    }
}

/// <summary>
/// Where CNC Studio keeps its files. One data folder ("CNC Studio") – the sync folder when one is chosen
/// (e.g. "G:\Min enhet\CNC Studio"), otherwise Dokument\CNC Studio – with these subfolders:
/// <list type="bullet">
/// <item>Projekt – the projects</item>
/// <item>Verktyg – the tool library (cutters in categories, with cutting data per material)</item>
/// <item>Material – the material library</item>
/// <item>Inställningar – the default machine profile for new projects</item>
/// <item>Loggar\&lt;dator&gt; – each computer's logs (error log, machine sessions, first test, $$ backups)</item>
/// </list>
/// Interrupted jobs stay local on purpose: they belong to the computer connected to the machine.
/// </summary>
public sealed class AppStorage
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public const string ProjectsFolderName = "Projekt";
    public const string ToolsFolderName = "Verktyg";
    public const string MaterialsFolderName = "Material";
    public const string SettingsFolderName = "Inställningar";
    public const string LogsFolderName = "Loggar";

    private static readonly string[] SharedFiles =
    {
        Path.Combine(ToolsFolderName, "verktyg.json"),
        Path.Combine(MaterialsFolderName, "material.json"),
        Path.Combine(SettingsFolderName, "maskinprofil.json"),
        Path.Combine(SettingsFolderName, "probplatta.json"),
        Path.Combine(SettingsFolderName, "makron.json"),
        Path.Combine(SettingsFolderName, "cam-mallar.json"),
    };

    private readonly string _local;
    private readonly string _defaultData;

    public AppStorage(string localFolder, string defaultDataFolder)
    {
        _local = localFolder;
        _defaultData = defaultDataFolder;
        Settings = LoadSettings();
        MigrateOldFiles();
    }

    /// <summary>The storage the app uses: settings in %APPDATA%\CNCStudio, data in Dokument\CNC Studio or the sync folder.</summary>
    public static AppStorage Current { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CNCStudio"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CNC Studio"));

    public AppSettings Settings { get; private set; }
    public string LocalFolder => _local;
    public string SettingsFile => Path.Combine(_local, "settings.json");
    /// <summary>Where the panels are docked, floating or hidden on this computer (the screens differ between computers).</summary>
    /// <summary>The saved panel layout; the number changes when the default layout does (0.9.43: tool rail, Design + Fräsning + Jobb, new Maskin layout).</summary>
    public string DockLayoutPath => Path.Combine(_local, "fönsterlayout-5.xml");
    /// <summary>Autospara: the copy of a project with unsaved changes, on this computer only.</summary>
    public string AutosaveFolder => Path.Combine(_local, "Autospar");

    /// <summary>
    /// The sync folder if one is chosen and was reachable when the program started (Drive may not be running). Decided
    /// once per session: asking on every file access let a moment when Google Drive did not answer switch the program
    /// to Dokument\CNC Studio without a word – the tool library, machines, macros and logs were then read and written
    /// there. Now the program stays with the folder it started with (a failed save shows an error instead).
    /// </summary>
    public string? ActiveSyncFolder
    {
        get
        {
            if (!_syncResolved) { _activeSync = ResolveSyncFolder(Settings.SyncFolder); _syncResolved = true; }
            return _activeSync;
        }
    }

    private string? _activeSync;
    private bool _syncResolved;

    /// <summary>Tries a few times (Google Drive can be slow to answer just after it starts or while it uploads).</summary>
    private static string? ResolveSyncFolder(string? folder, int attempts = 6)
    {
        if (folder is null) return null;
        for (int i = 0; i < attempts; i++)
        {
            try { if (Directory.Exists(folder)) return folder; } catch (Exception) { }
            if (i < attempts - 1) Thread.Sleep(250);
        }
        return null;
    }
    public bool SyncFolderMissing => Settings.SyncFolder is not null && ActiveSyncFolder is null;

    /// <summary>The "CNC Studio" folder that holds Projekt, Verktyg, Material and Inställningar.</summary>
    public string DataFolder => ActiveSyncFolder ?? _defaultData;
    public string ProjectsFolder => Path.Combine(DataFolder, ProjectsFolderName);
    public string ToolsFolder => Path.Combine(DataFolder, ToolsFolderName);
    public string MaterialsFolder => Path.Combine(DataFolder, MaterialsFolderName);
    public string ToolLibraryPath => Path.Combine(ToolsFolder, "verktyg.json");
    public string MaterialLibraryPath => Path.Combine(MaterialsFolder, "material.json");
    public string MachineProfilePath => Path.Combine(DataFolder, SettingsFolderName, "maskinprofil.json");

    /// <summary>This computer's name; each computer writes its logs in its own folder, so no two write the same file.</summary>
    public static string ComputerName => Environment.MachineName;
    /// <summary>Loggar – one subfolder per computer, readable from every computer when synced.</summary>
    public string LogsRoot => Path.Combine(DataFolder, LogsFolderName);
    public string LogsFolder => Path.Combine(LogsRoot, ComputerName);

    /// <summary>
    /// Uses <paramref name="folder"/> as the sync folder (null = stop syncing). Creates its subfolders and
    /// copies this computer's tool library, material library and machine profile there if the folder has
    /// none yet – files already in the sync folder (from another computer) are never overwritten.
    /// </summary>
    public IReadOnlyList<string> SetSyncFolder(string? folder)
    {
        var copied = new List<string>();
        if (folder is not null)
        {
            folder = Path.GetFullPath(folder);
            foreach (var sub in new[] { ProjectsFolderName, ToolsFolderName, MaterialsFolderName, SettingsFolderName })
                Directory.CreateDirectory(Path.Combine(folder, sub));
            foreach (var rel in SharedFiles)
            {
                var from = Path.Combine(DataFolder, rel);
                var to = Path.Combine(folder, rel);
                if (File.Exists(from) && !File.Exists(to)) { File.Copy(from, to); copied.Add(rel); }
            }
            if (CopyFolderContents(Path.Combine(DataFolder, SettingsFolderName, MachineLibrary.FolderName),
                    Path.Combine(folder, SettingsFolderName, MachineLibrary.FolderName)) > 0)
                copied.Add(Path.Combine(SettingsFolderName, MachineLibrary.FolderName));
            // This computer's logs follow along (files already there are kept).
            if (CopyFolderContents(LogsFolder, Path.Combine(folder, LogsFolderName, ComputerName)) > 0) copied.Add(Path.Combine(LogsFolderName, ComputerName));
        }
        Settings.SyncFolder = folder;
        _syncResolved = false;                       // the new choice is looked up again
        SaveSettings();
        MigrateOldFiles();
        return copied;
    }

    /// <summary>
    /// When <paramref name="folder"/> is one of the folders inside a CNC Studio folder (Inställningar, Projekt, Verktyg,
    /// Material, Loggar or Programversioner, next to a Projekt or Inställningar folder): that CNC Studio folder. Else null.
    /// Choosing CNCStudio\Inställningar as the sync folder gave one computer its own Projekt, Verktyg and machines inside it.
    /// </summary>
    public static string? EnclosingDataFolder(string folder)
    {
        try
        {
            var full = Path.GetFullPath(folder).TrimEnd('\\', '/');
            var name = Path.GetFileName(full);
            var parent = Path.GetDirectoryName(full);
            if (parent is null || !Array.Exists(InnerFolderNames, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) return null;
            bool looksLikeData = Array.Exists(new[] { ProjectsFolderName, SettingsFolderName }, n =>
                !string.Equals(n, name, StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(parent, n)));
            return looksLikeData ? parent : null;
        }
        catch (Exception) { return null; }
    }

    private static readonly string[] InnerFolderNames =
        { ProjectsFolderName, ToolsFolderName, MaterialsFolderName, SettingsFolderName, LogsFolderName, "Programversioner" };

    /// <summary>The CNC Studio folder that the chosen sync folder sits inside, when it was chosen one level too deep; else null.</summary>
    public string? SyncFolderTooDeep => ActiveSyncFolder is { } sync ? EnclosingDataFolder(sync) : null;

    /// <summary>Creates Projekt, Verktyg, Material and Inställningar in the data folder.</summary>
    public void EnsureFolders()
    {
        foreach (var sub in new[] { ProjectsFolderName, ToolsFolderName, MaterialsFolderName, SettingsFolderName })
            Directory.CreateDirectory(Path.Combine(DataFolder, sub));
        Directory.CreateDirectory(LogsFolder);
    }

    /// <summary>The machines (one profile each, the demo machine included) in Inställningar\Maskiner.</summary>
    public MachineLibrary Machines => new(Path.Combine(DataFolder, SettingsFolderName));

    /// <summary>The active machine's profile (what new projects get).</summary>
    public MachineProfile? LoadMachineProfile()
    {
        try { return Machines.Active; }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Saves the profile to its machine. A profile without a known machine (e.g. from an old project) is
    /// saved to the active machine.
    /// </summary>
    public void SaveMachineProfile(MachineProfile profile)
    {
        var machines = Machines;
        if (machines.Find(profile.Id) is null)
        {
            var active = machines.Active;
            profile.Id = active.Id; profile.Port = active.Port;
        }
        machines.Save(profile);
    }

    /// <summary>The touch plate and probing speeds (Inställningar\probplatta.json) – shared like the machine profile.</summary>
    public string ProbeSettingsPath => Path.Combine(DataFolder, SettingsFolderName, "probplatta.json");

    public Grbl.ProbeSettings LoadProbeSettings()
    {
        try { return File.Exists(ProbeSettingsPath) ? JsonSerializer.Deserialize<Grbl.ProbeSettings>(File.ReadAllText(ProbeSettingsPath), Json) ?? new() : new(); }
        catch (Exception) { return new(); }
    }

    public void SaveProbeSettings(Grbl.ProbeSettings settings) => WriteAtomic(ProbeSettingsPath, JsonSerializer.Serialize(settings, Json));

    /// <summary>Copies of the machine's GRBL settings ($$): Inställningar\GRBL-kopior.</summary>
    public string GrblBackupFolder => Path.Combine(DataFolder, SettingsFolderName, Grbl.GrblBackup.FolderName);

    /// <summary>The macros (Inställningar\makron.json) – shared like the libraries.</summary>
    public string MacroLibraryPath => Path.Combine(DataFolder, SettingsFolderName, "makron.json");
    public string CamTemplatesPath => Path.Combine(DataFolder, SettingsFolderName, "cam-mallar.json");

    /// <summary>The gamepad setup (Inställningar\gamepad.json) – shared like the other settings.</summary>
    public string GamepadProfilePath => Path.Combine(DataFolder, SettingsFolderName, "gamepad.json");

    public GamepadProfile LoadGamepadProfile()
    {
        try { return File.Exists(GamepadProfilePath) ? JsonSerializer.Deserialize<GamepadProfile>(File.ReadAllText(GamepadProfilePath), Json) ?? new() : new(); }
        catch (Exception) { return new(); }
    }

    public void SaveGamepadProfile(GamepadProfile profile) => WriteAtomic(GamepadProfilePath, JsonSerializer.Serialize(profile, Json));

    /// <summary>The keyboard shortcuts for the machine (Inställningar\tangentbord.json) – shared like the other settings.</summary>
    public string KeyboardShortcutsPath => Path.Combine(DataFolder, SettingsFolderName, "tangentbord.json");

    public KeyboardShortcuts LoadKeyboardShortcuts()
    {
        try { return File.Exists(KeyboardShortcutsPath) ? (JsonSerializer.Deserialize<KeyboardShortcuts>(File.ReadAllText(KeyboardShortcutsPath), Json) ?? KeyboardShortcuts.Defaults()).Normalized() : KeyboardShortcuts.Defaults(); }
        catch (Exception) { return KeyboardShortcuts.Defaults(); }
    }

    public void SaveKeyboardShortcuts(KeyboardShortcuts keys) => WriteAtomic(KeyboardShortcutsPath, JsonSerializer.Serialize(keys, Json));

    /// <summary>
    /// Earlier versions kept tools.json and maskinprofil.json directly in %APPDATA%\CNCStudio or in the
    /// sync folder's Inställningar. They are copied to the new places once (the originals are left alone).
    /// </summary>
    private void MigrateOldFiles()
    {
        try
        {
            CopyIfMissing(new[] { Path.Combine(DataFolder, SettingsFolderName, "tools.json"), Path.Combine(_local, "tools.json") }, ToolLibraryPath);
            CopyIfMissing(new[] { Path.Combine(_local, "maskinprofil.json") }, MachineProfilePath);
            // Logs used to live in %APPDATA%\CNCStudio\logs on each computer.
            CopyFolderContents(Path.Combine(_local, "logs"), LogsFolder);
        }
        catch (Exception) { /* a missing or read-only folder must never stop the program */ }
    }

    /// <summary>Copies files that the target does not have yet; returns how many were copied.</summary>
    private static int CopyFolderContents(string from, string to)
    {
        if (!Directory.Exists(from) || Path.GetFullPath(from).TrimEnd('\\') == Path.GetFullPath(to).TrimEnd('\\')) return 0;
        int n = 0;
        foreach (var file in Directory.GetFiles(from))
        {
            var target = Path.Combine(to, Path.GetFileName(file));
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(to);
            File.Copy(file, target);
            n++;
        }
        return n;
    }

    private static void CopyIfMissing(IEnumerable<string> oldPaths, string target)
    {
        if (File.Exists(target)) return;
        var source = oldPaths.FirstOrDefault(File.Exists);
        if (source is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target);
    }

    /// <summary>
    /// Folders where Google Drive for desktop usually puts "My Drive": a drive letter with "Min enhet" /
    /// "My Drive" (the default streaming mode) or a "Google Drive" folder in the user profile (mirror mode).
    /// </summary>
    public static IReadOnlyList<string> FindGoogleDriveFolders()
    {
        var found = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                foreach (var name in new[] { "Min enhet", "My Drive" })
                {
                    var p = Path.Combine(d.RootDirectory.FullName, name);
                    if (Directory.Exists(p)) found.Add(p);
                }
            }
            catch (Exception) { /* drive not accessible */ }
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var name in new[] { "Google Drive", Path.Combine("Google Drive", "Min enhet"), Path.Combine("Google Drive", "My Drive"), "My Drive" })
        {
            var p = Path.Combine(home, name);
            if (Directory.Exists(p)) found.Add(p);
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Writes to a temporary file and then replaces the target, so a sync client never picks up half a file.</summary>
    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    // ---- The computer's own copy of the sync folder ----

    /// <summary>The folders kept as a copy on the computer (not Loggar – each computer writes its own – nor Programversioner).</summary>
    private static readonly string[] MirroredFolders = { ToolsFolderName, MaterialsFolderName, SettingsFolderName, ProjectsFolderName };

    /// <summary>The computer's own data folder (Dokument\CNC Studio): used when the sync folder cannot be reached.</summary>
    public string LocalDataFolder => _defaultData;

    /// <summary>Written when a session had to use the computer's folder: its changes are offered to the sync folder later.</summary>
    private string OfflineMarkPath => Path.Combine(_local, "utan-synkmapp.txt");

    /// <summary>
    /// Keeps the computer's folder up to date with the sync folder, so that a session without Google Drive starts from
    /// the latest tools, machines, macros and projects: every file that differs (size or time) is copied from the sync
    /// folder; nothing is deleted. Not done while changes made without the sync folder are waiting (they would be
    /// overwritten) – see <see cref="OfflineChanges"/>. Returns how many files were copied.
    /// </summary>
    public int MirrorToLocal(bool includeProjects = true, CancellationToken cancel = default)
    {
        if (ActiveSyncFolder is not string sync || File.Exists(OfflineMarkPath) || SameFolder(sync, _defaultData)) return 0;
        int copied = 0;
        foreach (var sub in MirroredFolders)
        {
            if (sub == ProjectsFolderName && !includeProjects) continue;
            var from = Path.Combine(sync, sub);
            if (!Directory.Exists(from)) continue;
            foreach (var file in SafeFiles(from))
            {
                if (cancel.IsCancellationRequested) return copied;
                if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                var target = Path.Combine(_defaultData, sub, Path.GetRelativePath(from, file));
                try
                {
                    if (!Differs(file, target)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, overwrite: true);       // keeps the sync copy's time, so it is not copied again
                    copied++;
                }
                catch (Exception) { /* a file Drive cannot give right now is copied next time */ }
            }
        }
        return copied;
    }

    /// <summary>This session uses the computer's folder because the sync folder is missing: remember it (once).</summary>
    public void MarkOfflineSession()
    {
        try { if (!File.Exists(OfflineMarkPath)) { Directory.CreateDirectory(_local); WriteAtomic(OfflineMarkPath, DateTime.UtcNow.ToString("O")); } }
        catch (Exception) { }
    }

    public bool WasOffline => File.Exists(OfflineMarkPath);

    /// <summary>
    /// The files (relative paths) changed in the computer's folder while the sync folder was missing and different from
    /// the sync folder's copy – what a session without Google Drive did. Empty when the sync folder is not active.
    /// </summary>
    public IReadOnlyList<string> OfflineChanges()
    {
        if (ActiveSyncFolder is not string sync || !File.Exists(OfflineMarkPath)) return Array.Empty<string>();
        DateTime since;
        try { since = DateTime.Parse(File.ReadAllText(OfflineMarkPath).Trim(), null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime().AddSeconds(-2); }
        catch (Exception) { since = DateTime.MinValue; }
        var changed = new List<string>();
        foreach (var sub in MirroredFolders)
        {
            var from = Path.Combine(_defaultData, sub);
            if (!Directory.Exists(from)) continue;
            foreach (var file in SafeFiles(from))
            {
                if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < since) continue;
                    var rel = Path.Combine(sub, Path.GetRelativePath(from, file));
                    if (ContentDiffers(file, Path.Combine(sync, rel))) changed.Add(rel);   // by content: an edit can keep size and second
                }
                catch (Exception) { }
            }
        }
        return changed;
    }

    /// <summary>Copies these files (from <see cref="OfflineChanges"/>) from the computer's folder to the sync folder, replacing what is there.</summary>
    public int CopyToSync(IEnumerable<string> relativePaths)
    {
        if (ActiveSyncFolder is not string sync) return 0;
        int n = 0;
        foreach (var rel in relativePaths)
        {
            var target = Path.Combine(sync, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(_defaultData, rel), target, overwrite: true);
            n++;
        }
        return n;
    }

    /// <summary>The changes made without the sync folder are dealt with (copied or let go): mirroring may run again.</summary>
    public void ClearOfflineMark()
    {
        try { File.Delete(OfflineMarkPath); } catch (Exception) { }
    }

    private static bool Differs(string a, string b)
    {
        if (!File.Exists(b)) return true;
        var fa = new FileInfo(a); var fb = new FileInfo(b);
        if (fa.Length != fb.Length || Math.Abs((fa.LastWriteTimeUtc - fb.LastWriteTimeUtc).TotalSeconds) > 2) return true;
        // Same size and (almost) the same time: small files (settings, libraries) are compared by content.
        return fa.Length < 2_000_000 && ContentDiffers(a, b);
    }

    private static bool ContentDiffers(string a, string b)
    {
        if (!File.Exists(b)) return true;
        if (new FileInfo(a).Length != new FileInfo(b).Length) return true;
        return !File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }

    private static IEnumerable<string> SafeFiles(string folder)
    {
        try { return Directory.GetFiles(folder, "*", SearchOption.AllDirectories); }
        catch (Exception) { return Array.Empty<string>(); }
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes this computer's settings (settings.json in %APPDATA%\CNCStudio).</summary>
    public void SaveSettings()
    {
        Directory.CreateDirectory(_local);
        WriteAtomic(SettingsFile, JsonSerializer.Serialize(Settings, Json));
    }

    private AppSettings LoadSettings()
    {
        try { return File.Exists(SettingsFile) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), Json) ?? new() : new(); }
        catch (Exception) { return new(); }
    }
}
