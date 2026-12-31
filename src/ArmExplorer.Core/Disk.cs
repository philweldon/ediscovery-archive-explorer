using System.Diagnostics;
using System.Runtime.InteropServices;
namespace ArmExplorer.Core;

public static partial class Disk
{
    [LibraryImport("kernel32", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FreeEx(string dir, out ulong free, out ulong total, out ulong totalFree);
    /// Free space where this folder lives. Handles network paths and drives mounted in folders. Null when it cannot be determined.
    public static long? Free(string dir) { try { var d = Path.GetFullPath(dir); while (!Directory.Exists(d)) { var p = Path.GetDirectoryName(d); if (p == null) return null; d = p; } if (OperatingSystem.IsWindows()) return FreeEx(d.EndsWith('\\') ? d : d + "\\", out var f, out _, out _) ? (long)Math.Min(f, long.MaxValue) : null; return new DriveInfo(d).AvailableFreeSpace; } catch { return null; } }
    public static string Format(string dir) { try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))).DriveFormat; } catch { return null; } }
    public static string FreeText(string dir) => Free(dir) is { } f ? Fmt.Bytes(f) + " free" + (Format(dir) is { } k ? $" ({k})" : "") : "free space unknown";
    /// Lets the SQL Server service write to a folder this application has just created for one database.
    public static void Grant(string dir, string account) { if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(account)) return; try { var si = new ProcessStartInfo("icacls.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var a in new[] { dir, "/grant", account + ":(OI)(CI)F" }) si.ArgumentList.Add(a); using var p = Process.Start(si); p.WaitForExit(15000); } catch { } }
}
