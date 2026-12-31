using System;
using System.IO;

namespace BarotraumaLegacyRestoration.Core;

internal static class LegacySettingsMigration
{
    internal static void Import(string destination)
    {
        const string oldName = "Barotrauma Legacy Restoration";
        const string currentName = "Barotrauma Classic";
        var folder = new DirectoryInfo(destination);
        if (folder.Name != currentName || folder.Parent == null) { return; }
        string source = Path.Combine(folder.Parent.FullName, oldName, oldName + "Settings.xml");
        string target = Path.Combine(folder.FullName, currentName + "Settings.xml");
        if (File.Exists(target) || !File.Exists(source)) { return; }

        string pending = Path.Combine(folder.FullName, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(source, pending);
            File.Move(pending, target, overwrite: false);
        }
        catch (IOException) when (File.Exists(target)) { /* Concurrent first launch completed the migration. */ }
        catch (Exception ex) { LegacyLogger.Warning("Could not import previous settings: " + ex.Message); }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception ex) { LegacyLogger.Warning("Could not remove temporary settings file: " + ex.Message); }
        }
    }
}
