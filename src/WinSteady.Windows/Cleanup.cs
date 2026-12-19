using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using WinSteady.Core;

namespace WinSteady.Windows;

public enum Category { UserTemp, WindowsTemp, Logs, Thumbnails, Shader, Delivery, ErrorReports, RecycleBin }
public record CleanupSummary(Category Category, long Candidates, long Estimated, long Removed, long? Reclaimed, int Skipped, string Detail, bool Checked = true);
public static partial class Cleanup
{
    internal static string MachineData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinSteady");
    public static bool Eligible(Category category, string file, FileAttributes attributes, uint links, DateTime last, DateTime now, Settings cfg)
    {
        const FileAttributes banned = FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.System |
            FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Offline | FileAttributes.Encrypted;
        if ((attributes & banned) != 0 || links != 1 || file.Length > 240 || file.Contains("..") || file != file.Trim() ||
           Regex.IsMatch(file, @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
           file.IndexOfAny(Path.GetInvalidFileNameChars()) != -1) return false;
        return category switch
        {
            Category.WindowsTemp or Category.UserTemp => Regex.IsMatch(file, @"\A[\p{L}\d _.-]+\.tmp\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                && (now - last).TotalDays >= Math.Max(7, cfg.TempDays),
            Category.Logs => Regex.IsMatch(file, @"\AWinSteady-[0-9]{8}\.jsonl\z") && (now - last).TotalDays >= cfg.LogDays,
            Category.ErrorReports => Regex.IsMatch(file, @"\.(dmp|mdmp|hdmp|wer|xml|txt)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                && (now - last).TotalDays >= cfg.ErrorDays,
            _ => false
        };
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        internal uint Attributes;
        internal uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        internal uint Serial, High, Low, Links, IndexHigh, IndexLow;
    }
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle Open(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll")]
    private static partial int GetFileInformationByHandle(SafeFileHandle h, out Info info);
    [LibraryImport("kernel32.dll")]
    private static partial int GetFileInformationByHandleEx(SafeFileHandle h, int kind, [Out] byte[] bytes, uint size);
    internal static bool SingleStream(ReadOnlySpan<byte> info) =>
        info.Length >= 38 && BitConverter.ToUInt32(info) == 0 && BitConverter.ToUInt32(info[4..]) == 14 &&
        Encoding.Unicode.GetString(info.Slice(24, 14)) == "::$DATA";
    static bool Plain(SafeFileHandle h, byte[] buffer)
    {
        Array.Clear(buffer);
        return GetFileInformationByHandleEx(h, 7, buffer, (uint)buffer.Length) != 0 && SingleStream(buffer);
    }
    // Pin ancestors top down without delete sharing. Never descend into a substituted reparse point.
    sealed class Parents : IDisposable
    {
        readonly Stack<SafeFileHandle> handles = [];
        internal Parents(string root)
        {
            Stack<string> parts = [];
            for (string? p = Path.GetDirectoryName(root); p != null && p != Path.GetPathRoot(p); p = Path.GetDirectoryName(p))
                parts.Push(p);
            try
            {
                foreach (string path in parts)
                {
                    var handle = Open(path, 0x80, 3, 0, 3, 0x02200000, 0);
                    handles.Push(handle);
                    if (handle.IsInvalid || !Exact(handle, path) || GetFileInformationByHandle(handle, out var meta) == 0 ||
                        ((FileAttributes)meta.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                        throw new IOException("Unverified cleanup ancestor.");
                }
            }
            catch { Dispose(); throw; }
        }
        public void Dispose() { while (handles.TryPop(out var handle)) handle.Dispose(); }
    }
    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint Final(SafeFileHandle h, [Out] char[] path, uint size, uint flags);
    [LibraryImport("kernel32.dll")]
    private static partial int SetFileInformationByHandle(SafeFileHandle h, int type, ref int value, uint size);
    static string? FinalPath(SafeFileHandle h, int expectedLength)
    {
        var buffer = new char[Math.Min(32768, expectedLength + 6)];
        var length = Final(h, buffer, (uint)buffer.Length, 0);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : null;
    }
    static bool Exact(SafeFileHandle h, string path) => FinalPath(h, path.Length) == @"\\?\" + path;

    // Windows can return an upper-case known-folder path for a differently cased
    // directory entry. Resolve only the trusted Windows folder, with its handle pinned.
    static string ActualWindowsFolder(SafeFileHandle handle, string requested)
    {
        string? actual = FinalPath(handle, requested.Length);
        if (handle.IsInvalid || actual == null ||
            !actual.Equals(@"\\?\" + requested, StringComparison.OrdinalIgnoreCase) ||
            GetFileInformationByHandle(handle, out var info) == 0 ||
            ((FileAttributes)info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("Unverified Windows cleanup ancestor.");
        return actual[4..];
    }

    public static CleanupSummary Preview(Category category, Settings cfg) => Inspect(category, cfg, false);

    // A folder that cannot be verified is left alone, and the other folders and the update cache are still cleaned.
    // It is no problem with the PC, so the weekly cleanup ends without a failure.
    internal static CleanupSummary Part(Category category, Settings cfg)
    {
        try { return Inspect(category, cfg, true); }
        catch (IOException) { return new(category, 0, 0, 0, 0, 0, "", Checked: false); }
    }

    internal const string ReceiptFile = "user-cleanup.json";
    internal static Result Summarize(Request r, int cacheExit, params CleanupSummary[] categories)
    {
        long removed = categories.Sum(c => c.Removed), bytes = categories.Sum(c => c.Reclaimed ?? 0);
        string freed = bytes >= 1L << 30 ? $" ({bytes / (double)(1L << 30):0.0} GB)" : bytes >= 1L << 20 ? $" ({bytes >> 20} MB)" : "";
        string said = removed == 0 ? "Nothing old to remove." : $"Removed {removed} old {(removed == 1 ? "file" : "files")}{freed}.";
        // A partial sweep must not produce a success stamp or authorize another deletion.
        bool incomplete = categories.Any(c => c.Candidates != c.Removed), unverified = categories.Any(c => !c.Checked);
        if (incomplete || unverified || cacheExit != 0)
        {
            string detail = removed == 0 ? "No files were removed." : said;
            if (incomplete) detail += " Some eligible files could not be removed.";
            if (unverified) detail += " Some folders could not be checked, so nothing in them was removed.";
            if (cacheExit != 0) detail += " The update sharing cache could not be cleared.";
            // A file still in use is skipped, not a problem with the PC, so only a failed cache command is a warning.
            return new(r, Outcome.Inconclusive, cacheExit != 0 ? Health.Warning : Health.NotApplicable, detail, cacheExit == 0 ? null : cacheExit);
        }
        return new(r, Outcome.Completed, Health.NotApplicable, said);
    }

    internal record Receipt(Guid Operation, Guid? Request, DateTimeOffset Verified, Settings Settings);

    // Only the protected worker can authorize a sweep. A manual receipt is usable only by
    // the window that received the corresponding request ID. Never authorize a queued job.
    internal static Receipt? Authorize(Result result, Guid? request, Settings cfg, Inventory inventory, History history, DateTimeOffset now)
    {
        if (result.Action.Job != Job.Cleanup || !result.Success || result.Ended is not { } end || end > inventory.Captured ||
            result.Action.Manual != request.HasValue || history.Offline.Count != 0 || history.Outstanding().Any() || inventory.Servicing != false ||
            Policy.Decide(result.Action, inventory.For(result.Action, cfg, now)).Permit != Permit.Allow) return null;
        return new(result.Id, request, inventory.Captured, cfg);
    }

    internal static bool MaySweep(Receipt receipt, Settings? current, Guid? request, DateTimeOffset? previous,
        DateTimeOffset now, TimeZoneInfo zone, bool ac)
    {
        if (current == null || current != receipt.Settings || !ac || receipt.Operation == Guid.Empty ||
            receipt.Verified > now || now - receipt.Verified > TimeSpan.FromMinutes(5) || previous >= receipt.Verified) return false;
        if (receipt.Request.HasValue) return receipt.Request != Guid.Empty && receipt.Request == request;
        int interval = current.CleanupDays ?? current.WeeklyDays;
        return interval > 0 && Gate.Reason(current, now, zone, !ac) == null &&
            (previous == null || now - previous >= TimeSpan.FromDays(interval));
    }

    public static CleanupSummary? UserTemp(Guid? request, DateTimeOffset? previous)
    {
#if WINSTEADY_VALIDATED_CLEANUP && WINSTEADY_VALIDATED_AUTOMATION
        Gates.RequireTarget();
        string path = Path.Combine(Install.Public, ReceiptFile);
        if (!Install.Installed || Install.Admin || !File.Exists(path)) return null;
        Install.Trusted(Install.Data);
        Install.Trusted(Install.Public);
        Install.Trusted(path);
        var store = new SecureStore(Install.Public);
        var receipt = store.Read<Receipt>(ReceiptFile);
        bool Allowed() => MaySweep(receipt, Shared.Read(), request, previous, DateTimeOffset.UtcNow, TimeZoneInfo.Local,
            Power.GetSystemPowerStatus(out var power) != 0 && Power.OnMains(power) == true) && Running.Read() == null;
        if (!Allowed() || ServicingActivity.Busy() || store.Read<Receipt>(ReceiptFile) != receipt || !Allowed()) return null;
        return Inspect(Category.UserTemp, receipt.Settings, true);
#else
        return null;
#endif
    }

    internal static CleanupSummary Inspect(Category category, Settings cfg, bool delete)
    {
        cfg.Validate();
        if (delete)
        {
#if WINSTEADY_VALIDATED_CLEANUP
            Gates.RequireTarget();
            if(category is Category.WindowsTemp or Category.Logs or Category.ErrorReports)Install.Check();
#else
            throw new UnauthorizedAccessException("Deletion is disabled in this build.");
#endif
        }
        if (category == Category.ErrorReports) return ErrorReports(cfg, delete);
        using var id = WindowsIdentity.GetCurrent();
        if (category == Category.UserTemp && (id.IsSystem || new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)))
            throw new UnauthorizedAccessException("User cleanup requires an unelevated session.");
        string? windows = category == Category.WindowsTemp ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : null;
        if (windows != null)
        {
            if (!Path.IsPathFullyQualified(windows) || windows.StartsWith(@"\\", StringComparison.Ordinal))
                throw new IOException("Windows directory is not local.");
            SecureStore.CheckPath(windows);
        }
        using var windowsHandle = windows == null ? null : Open(windows, 0x80, 3, 0, 3, 0x02200000, 0);
        var root = category switch
        {
            Category.UserTemp => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp"),
            Category.WindowsTemp => Path.Combine(ActualWindowsFolder(windowsHandle!, windows!), "Temp"),
            Category.Logs => Install.Private,
            _ => null
        };
        if (root == null) return new(category, 0, 0, 0, null, 0, category switch
        {
            Category.RecycleBin => "Separate approval required. Use Storage Sense retention instead of emptying the whole bin.",
            Category.Shader => "Optional. Rebuilding shaders can cause stutter. Use Windows Temporary files.",
            _ => "Use Settings → Storage → Temporary files. No safe per-item provider verified."
        });
        return Sweep(category, root, cfg, delete);
    }

    // Crash dumps and archived error reports past the retention time. Reports still queued for sending are left alone.
    static CleanupSummary ErrorReports(Settings cfg, bool delete)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string archive = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "WER", "ReportArchive");
        using var windowsHandle = Open(windows, 0x80, 3, 0, 3, 0x02200000, 0);
        var roots = new List<string> { Path.Combine(ActualWindowsFolder(windowsHandle, windows), "Minidump") };
        if (Directory.Exists(archive)) roots.AddRange(Directory.EnumerateDirectories(archive).Take(2000));
        var total = new CleanupSummary(Category.ErrorReports, 0, 0, 0, delete ? 0 : null, 0, "Crash dumps and archived error reports past the retention time.");
        foreach (string root in roots.Where(Directory.Exists))
        {
            try
            {
                var one = Sweep(Category.ErrorReports, root, cfg, delete);
                total = total with
                {
                    Candidates = total.Candidates + one.Candidates, Estimated = total.Estimated + one.Estimated, Removed = total.Removed + one.Removed,
                    Reclaimed = total.Reclaimed + one.Reclaimed, Skipped = total.Skipped + one.Skipped
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { total = total with { Skipped = total.Skipped + 1 }; }
        }
        return total;
    }

    static CleanupSummary Sweep(Category category, string root, Settings cfg, bool delete)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException();
        SecureStore.CheckPath(root);
        using var parents = new Parents(root);
        using var parent = Open(root, 0x80, 3, 0, 3, 0x02200000, 0);
        if (parent.IsInvalid || !Exact(parent, root)) throw new IOException("Cannot verify cleanup root");
        var drive = new DriveInfo(Path.GetPathRoot(root)!);
        if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS") throw new IOException("NTFS required");
        if (GetFileInformationByHandle(parent, out var rootInfo) == 0 ||
            ((FileAttributes)rootInfo.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("Unverified cleanup root");
        long before = drive.AvailableFreeSpace, estimated = 0, candidates = 0, removed = 0;
        int skipped = 0;
        byte[] streams = new byte[512];
        foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly).Take(10000))
        {
            if (Path.GetDirectoryName(path) != root || !Exact(parent, root)) throw new IOException("Cleanup root changed.");
            using var h = Open(path, delete ? 0x10080u : 0x80u, delete ? 0u : 7u, 0, 3, 0x00200000, 0);
            if (h.IsInvalid || !Exact(h, path) || GetFileInformationByHandle(h, out var n) == 0 || n.Serial != rootInfo.Serial) { skipped++; continue; }
            long write = ((long)n.WriteHigh << 32) | (uint)n.WriteLow;
            long created = ((long)n.CreatedHigh << 32) | (uint)n.CreatedLow;
            if (created <= 0 || write <= 0 || Math.Max(created, write) > DateTime.UtcNow.ToFileTimeUtc() ||
                !Eligible(category, Path.GetFileName(path), (FileAttributes)n.Attributes, n.Links,
               DateTime.FromFileTimeUtc(Math.Max(write, created)), DateTime.UtcNow, cfg) || !Plain(h, streams)) { skipped++; continue; }
            candidates++; estimated += ((long)n.High << 32) | n.Low;
            if (!delete) continue;
            if (!Exact(parent, root) || !Exact(h, path) || !Plain(h, streams) ||
                GetFileInformationByHandle(parent, out var currentRoot) == 0 ||
                !Same(rootInfo.Serial, rootInfo.IndexHigh, rootInfo.IndexLow, currentRoot.Serial, currentRoot.IndexHigh, currentRoot.IndexLow) ||
                currentRoot.Attributes != rootInfo.Attributes || GetFileInformationByHandle(h, out var again) == 0 ||
                !Same(n.Serial, n.IndexHigh, n.IndexLow, again.Serial, again.IndexHigh, again.IndexLow) ||
                again.High != n.High || again.Low != n.Low || again.CreatedHigh != n.CreatedHigh || again.CreatedLow != n.CreatedLow ||
                again.Links != 1 || again.Attributes != n.Attributes || again.WriteHigh != n.WriteHigh || again.WriteLow != n.WriteLow)
            { skipped++; continue; }
            int disposition = 1;
            if (SetFileInformationByHandle(h, 4, ref disposition, 4) != 0) removed++; else skipped++;
        }
        return new(category, candidates, estimated, removed, delete ? Math.Max(0, drive.AvailableFreeSpace - before) : null, skipped,
            "Top-level files only, maximum 10,000 inspected. Free-space delta includes concurrent activity.");
    }
    internal static bool Same(uint volume, uint high, uint low, uint current, uint newHigh, uint newLow) =>
        volume == current && (low != 0 || high != 0) && high == newHigh && low == newLow;
}
