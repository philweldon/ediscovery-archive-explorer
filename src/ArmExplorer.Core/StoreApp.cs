using System.Runtime.InteropServices;
using System.Text;
namespace ArmExplorer.Core;

/// <summary>
/// The Microsoft Store version runs with a package identity. Windows then hides what the app writes to AppData from other programs,
/// SQL Server included. The package's own LocalState folder is not hidden, so that version keeps its files there.
/// </summary>
public static class StoreApp
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int GetCurrentPackageFamilyName(ref uint length, StringBuilder name);
    public static string Family { get; } = Find(); public static bool Packaged => Family != null;
    static string Find()
    {
        if (!OperatingSystem.IsWindows()) return null; try { uint n = 0; if (GetCurrentPackageFamilyName(ref n, null) != 122 || n == 0) return null; var s = new StringBuilder((int)n); return GetCurrentPackageFamilyName(ref n, s) == 0 && s.Length > 0 ? s.ToString() : null; } catch (EntryPointNotFoundException) { return null; }
    }
    /// Where the app keeps its files. Folders of earlier versions are used only by the version from the setup file.
    public static string DataRoot(string local, string family)
    {
        if (family != null) return Path.Combine(local, "Packages", family, "LocalState", "data"); var now = Path.Combine(local, "eDiscoveryArchiveExplorer"); if (Directory.Exists(now)) return now;
        return new[] { "ArmExplorer", "RelativityArmExplorer" }.Select(n => Path.Combine(local, n)).FirstOrDefault(d => File.Exists(Path.Combine(d, "settings.json")) || Directory.Exists(Path.Combine(d, "archives"))) ?? now;
    }
}
