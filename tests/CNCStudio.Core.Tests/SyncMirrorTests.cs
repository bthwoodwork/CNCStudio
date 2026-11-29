namespace CNCStudio.Core.Tests;

/// <summary>The computer's own copy of the sync folder: kept up to date, and changes made without Drive are not lost.</summary>
public class SyncMirrorTests
{
    private static string Temp() => Path.Combine(Path.GetTempPath(), "cncstudio-mirror-" + Guid.NewGuid().ToString("N"));

    private static void Write(string path, string text, DateTime? time = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        if (time is DateTime t) File.SetLastWriteTimeUtc(path, t);
    }

    [Fact]
    public void The_computers_copy_follows_the_sync_folder_and_nothing_is_deleted()
    {
        string local = Temp(), docs = Temp(), drive = Temp();
        new AppStorage(local, docs).SetSyncFolder(drive);
        // The computer's copy: an old test macro, newer on disk than the sync folder's (as on the workshop computer).
        Write(Path.Combine(docs, "Inställningar", "makron.json"), "gamla provmakron med X-650", DateTime.UtcNow);
        Write(Path.Combine(docs, "Projekt", "Bara här.cncstudio.json"), "lokalt");
        Write(Path.Combine(drive, "Inställningar", "makron.json"), "synkmappens makron", DateTime.UtcNow.AddDays(-1));
        Write(Path.Combine(drive, "Verktyg", "verktyg.json"), "15 fräsar");
        Write(Path.Combine(drive, "Projekt", "Kortlekslåda", "3D Emboss i ek.cncstudio.json"), "relief");
        Write(Path.Combine(drive, "Loggar", "ANNAN-DATOR", "maskin.txt"), "inte kopierad");
        Write(Path.Combine(drive, "Programversioner", "CNC Studio 9.9.9", "CNC Studio.exe"), "inte kopierad");

        var s = new AppStorage(local, docs);
        Assert.Equal(3, s.MirrorToLocal());
        Assert.Equal("synkmappens makron", File.ReadAllText(Path.Combine(docs, "Inställningar", "makron.json")));
        Assert.Equal("15 fräsar", File.ReadAllText(Path.Combine(docs, "Verktyg", "verktyg.json")));
        Assert.Equal("relief", File.ReadAllText(Path.Combine(docs, "Projekt", "Kortlekslåda", "3D Emboss i ek.cncstudio.json")));
        Assert.True(File.Exists(Path.Combine(docs, "Projekt", "Bara här.cncstudio.json")));              // never deleted
        Assert.False(Directory.Exists(Path.Combine(docs, "Loggar", "ANNAN-DATOR")));
        Assert.False(Directory.Exists(Path.Combine(docs, "Programversioner")));
        Assert.Equal(0, s.MirrorToLocal());                                                               // up to date: nothing more
        Assert.Equal(0, s.MirrorToLocal(includeProjects: false));
    }

    [Fact]
    public void Without_the_sync_folder_nothing_is_mirrored()
    {
        string local = Temp(), docs = Temp();
        var s = new AppStorage(local, docs);
        Assert.Equal(0, s.MirrorToLocal());
    }

    [Fact]
    public void Changes_made_without_Drive_are_offered_and_not_overwritten()
    {
        string local = Temp(), docs = Temp(), drive = Temp();
        new AppStorage(local, docs).SetSyncFolder(drive);
        Write(Path.Combine(drive, "Verktyg", "verktyg.json"), "synkmappens lista");
        Write(Path.Combine(drive, "Material", "material.json"), "material");
        new AppStorage(local, docs).MirrorToLocal();

        // A session where Drive was missing: it marks itself and changes the tool list on the computer.
        var drivePath = Path.GetFullPath(drive);
        Directory.Move(drive, drive + "-borta");
        var offline = new AppStorage(local, docs);
        Assert.True(offline.SyncFolderMissing);
        offline.MarkOfflineSession();
        Write(offline.ToolLibraryPath, "ny fräs tillagd utan Drive");
        Directory.Move(drive + "-borta", drive);

        // Next start with Drive: the change is offered, and mirroring waits so it is not overwritten.
        var back = new AppStorage(local, docs);
        Assert.Equal(drivePath, back.ActiveSyncFolder);
        Assert.True(back.WasOffline);
        Assert.Equal(new[] { Path.Combine("Verktyg", "verktyg.json") }, back.OfflineChanges());
        Assert.Equal(0, back.MirrorToLocal());
        Assert.Equal("ny fräs tillagd utan Drive", File.ReadAllText(Path.Combine(docs, "Verktyg", "verktyg.json")));

        // Ja: copied to the sync folder; then the mark goes and both agree.
        Assert.Equal(1, back.CopyToSync(back.OfflineChanges()));
        back.ClearOfflineMark();
        Assert.Equal("ny fräs tillagd utan Drive", File.ReadAllText(Path.Combine(drive, "Verktyg", "verktyg.json")));
        Assert.False(back.WasOffline);
        Assert.Equal(0, back.MirrorToLocal());
    }

    [Fact]
    public void Letting_the_offline_changes_go_brings_the_sync_folders_versions_back()
    {
        string local = Temp(), docs = Temp(), drive = Temp();
        new AppStorage(local, docs).SetSyncFolder(drive);
        Write(Path.Combine(drive, "Inställningar", "makron.json"), "synkmappens makron");
        var s = new AppStorage(local, docs);
        s.MarkOfflineSession();
        Write(Path.Combine(docs, "Inställningar", "makron.json"), "ändrat utan Drive");
        Assert.Single(s.OfflineChanges());                        // same size and second as the sync folder's: found by content
        s.ClearOfflineMark();                                     // Nej
        Assert.Equal(1, s.MirrorToLocal());
        Assert.Equal("synkmappens makron", File.ReadAllText(Path.Combine(docs, "Inställningar", "makron.json")));
    }
}
