using System.IO;
using System.Windows;
using CNCStudio.Core;

namespace CNCStudio.Desktop;

/// <summary>
/// Where projects and shared settings live: locally, or in a sync folder (Google Drive for desktop)
/// so the same projects, tool library and machine profile are available on every computer.
/// </summary>
public partial class MainWindow
{
    private void SyncFolder_Click(object sender, RoutedEventArgs e)
    {
        var w = new SyncFolderWindow(AppStorage.Current) { Owner = this };
        w.ShowDialog();
        if (!w.Changed) return;
        _tools = LoadTools();
        _materials = LoadMaterials();
        RefreshMaterialPicker();
        var current = SelectedTool?.Name;
        RefreshToolPicker();
        SelectTool(current);
        ShowStorageStatus();
    }

    private void ShowStorageStatus()
    {
        var s = AppStorage.Current;
        try { s.EnsureFolders(); } catch (Exception) { /* shown below if the sync folder is missing */ }
        if (s.SyncFolderMissing)
        {
            s.MarkOfflineSession();
            StatusText.Text = $"Synkmappen {s.Settings.SyncFolder} hittas inte (är Google Drive igång?) – sparar bara på den här datorn tills den syns.";
            AppDialog.Show(this, $"Synkmappen hittas inte:\n{s.Settings.SyncFolder}\n\nÄr Google Drive för datorn igång och inloggat? " +
                $"Tills mappen syns igen läser och sparar CNC Studio i datorns egen kopia ({s.LocalDataFolder}).\n\n" +
                "Starta om CNC Studio när Google Drive är igång. Då får du välja om det du ändrat under tiden ska kopieras till synkmappen.",
                "Synkmapp", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else if (s.ActiveSyncFolder is string f)
        {
            StatusText.Text = "Projekt och inställningar synkas via " + f + ".";
            OfferOfflineChanges(s);
            // The computer's own copy is brought up to date in the background (used if Drive is missing next time).
            _ = Task.Run(() => { try { s.MirrorToLocal(); } catch (Exception ex) { App.LogError(ex); } });
        }
    }

    /// <summary>
    /// The last session ran without the sync folder: what it changed in the computer's folder is offered to the sync folder
    /// (Ja) or let go (Nej – the sync folder's versions stay, and the computer's copy follows them again).
    /// </summary>
    private void OfferOfflineChanges(AppStorage s)
    {
        if (!s.WasOffline) return;
        var changed = s.OfflineChanges();
        if (changed.Count > 0)
        {
            var list = string.Join("\n", changed.Take(12).Select(c => "• " + c)) + (changed.Count > 12 ? $"\n… och {changed.Count - 12} till" : "");
            var answer = AppDialog.Show(this,
                "Förra gången kördes CNC Studio utan synkmappen, och de här filerna ändrades då bara på den här datorn:\n\n" + list +
                "\n\nKopiera dem till synkmappen? De ersätter synkmappens versioner.\n\nNej = synkmappens versioner gäller, och datorns kopia uppdateras efter dem.",
                "Ändringar gjorda utan synkmappen", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                try
                {
                    int n = s.CopyToSync(changed);
                    StatusText.Text = $"{n} filer från datorn kopierade till synkmappen.";
                    RefreshLibrariesAfterSync();
                }
                catch (Exception ex) { Error("Kunde inte kopiera till synkmappen: " + ex.Message); return; }   // the mark stays: asked again next time
            }
        }
        s.ClearOfflineMark();
    }

    /// <summary>The tool and material libraries read again (the files changed under the program).</summary>
    private void RefreshLibrariesAfterSync()
    {
        _tools = LoadTools();
        _materials = LoadMaterials();
        RefreshMaterialPicker();
        var current = SelectedTool?.Name;
        RefreshToolPicker();
        SelectTool(current);
    }

    /// <summary>When the program closes: the small shared files (tools, material, settings, macros) to the computer's copy.</summary>
    private static void MirrorOnClose()
    {
        try { AppStorage.Current.MirrorToLocal(includeProjects: false); }
        catch (Exception ex) { App.LogError(ex); }   // never stop the program from closing
    }

    /// <summary>Projects folder for Open/Save – created if needed; empty string lets Windows choose.</summary>
    private static string ProjectsFolder()
    {
        try { Directory.CreateDirectory(AppStorage.Current.ProjectsFolder); return AppStorage.Current.ProjectsFolder; }
        catch (Exception) { return ""; }
    }

    /// <summary>A new project starts without material, with the saved default machine profile (shared via the sync folder).</summary>
    private static CncDocument NewDocument()
    {
        var doc = new CncDocument { HasMaterial = false };
        if (AppStorage.Current.LoadMachineProfile() is MachineProfile profile) doc.Machine = profile;
        return doc;
    }

    /// <summary>The machine profile also becomes the default for new projects (on every computer when synced).</summary>
    private void SaveDefaultMachineProfile(MachineProfile profile)
    {
        try { AppStorage.Current.SaveMachineProfile(profile); }
        catch (Exception ex) { StatusText.Text = "Maskinprofilen kunde inte sparas som standard: " + ex.Message; }
    }
}
