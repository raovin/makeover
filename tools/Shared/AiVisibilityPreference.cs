namespace MacMakeover.Shell;

internal static class AiVisibilityPreference
{
    private static readonly string DefaultPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MacMakeover", "config", "hide-ai");

    internal static bool IsHidden(string? path = null) => File.Exists(path ?? DefaultPath);

    internal static void SetHidden(bool hidden, string? path = null)
    {
        path ??= DefaultPath;
        if (!hidden)
        {
            try { File.Delete(path); }
            catch (DirectoryNotFoundException) { }
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var marker = File.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
    }
}
