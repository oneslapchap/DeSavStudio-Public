using GameFactory.Storage;

namespace GameFactory.Web;

public static class LibraryWorkspace
{
    // Do not write new game data into a Git-tracked legacy checkpoint.
    // The existing queues stay in place, including their approvals and receipts.
    public static async Task<string> OpenAsync(string projectRoot, string dataDirectory, bool restoring = false)
    {
        var legacy = Path.Combine(projectRoot, "studio-data");
        if (Path.TrimEndingDirectorySeparator(dataDirectory) != legacy) return dataDirectory;
        var local = Path.Combine(legacy, "local");
        Directory.CreateDirectory(local);
        var source = Path.Combine(legacy, "library.sqlite3");
        var target = Path.Combine(local, "library.sqlite3");
        if (!restoring && File.Exists(source) && !File.Exists(target))
            await SqliteGameLibrary.RestoreAsync(source, target);
        var journal = Path.Combine(legacy, "learning", "learning.json");
        var copy = Path.Combine(local, "learning", "learning.json");
        if (File.Exists(journal) && !File.Exists(copy))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            var temp = copy + "." + Guid.NewGuid().ToString("N") + ".partial";
            File.Copy(journal, temp);
            File.Move(temp, copy);
        }
        return local;
    }
}
