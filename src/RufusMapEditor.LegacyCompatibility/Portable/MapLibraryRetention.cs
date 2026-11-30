using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace RufusMapEditor.LegacyCompatibility.Portable;

/// <summary>Opt-in retention of complete direct-child folders in Library/Maps. Never follows directory links.</summary>
public static class MapLibraryRetention
{
    public const string ConfigFileName = ".retention.json";
    private const uint WofTag = 0x80000017;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public sealed record Entry(string RelativePath, bool IsDirectory, long Length,
        DateTime LastWriteTimeUtc, DateTime CreationTimeUtc, FileAttributes Attributes, string Sha256);

    public sealed class Candidate
    {
        internal Candidate(string path, Entry[] entries)
        {
            FullPath = path;
            Entries = Array.AsReadOnly(entries);
            LatestModificationUtc = entries.Max(x => x.LastWriteTimeUtc);
            Bytes = entries.Sum(x => x.Length);
        }
        public string FullPath { get; }
        public ReadOnlyCollection<Entry> Entries { get; }
        public DateTime LatestModificationUtc { get; }
        public long Bytes { get; }
    }

    public sealed record Decision(string FullPath, string Reason);

    public sealed class Plan
    {
        internal Plan(string library, string maps, DateTime audited, int days, Entry root,
            Candidate[] candidates, Decision[] kept, Decision[] rejected)
        {
            LibraryRoot = library; MapsRoot = maps; AuditedUtc = audited; Days = days;
            CutoffUtc = audited.AddDays(-days); RootIdentity = root;
            Candidates = Array.AsReadOnly(candidates); Kept = Array.AsReadOnly(kept);
            Rejected = Array.AsReadOnly(rejected);
        }
        public string LibraryRoot { get; }
        public string MapsRoot { get; }
        public DateTime AuditedUtc { get; }
        public DateTime CutoffUtc { get; }
        public int Days { get; }
        public ReadOnlyCollection<Candidate> Candidates { get; }
        public ReadOnlyCollection<Decision> Kept { get; }
        public ReadOnlyCollection<Decision> Rejected { get; }
        public long Bytes => Candidates.Sum(x => x.Bytes);
        internal Entry RootIdentity { get; }
    }

    public sealed class Report
    {
        internal Report(string status, Plan? plan, IEnumerable<Decision>? deleted = null,
            IEnumerable<Decision>? skipped = null, IEnumerable<Decision>? errors = null)
        {
            Status = status; Plan = plan;
            Deleted = Array.AsReadOnly((deleted ?? []).ToArray());
            Skipped = Array.AsReadOnly((skipped ?? []).ToArray());
            Errors = Array.AsReadOnly((errors ?? []).ToArray());
        }
        public string Status { get; }
        public Plan? Plan { get; }
        public ReadOnlyCollection<Decision> Deleted { get; }
        public ReadOnlyCollection<Decision> Skipped { get; }
        public ReadOnlyCollection<Decision> Errors { get; }
        public long DeletedBytes => Plan?.Candidates.Where(c => Deleted.Any(d => d.FullPath == c.FullPath)).Sum(c => c.Bytes) ?? 0;
    }

    public static Plan Audit(string libraryRoot, DateTime utcNow, int days = 14)
    {
        ValidateTime(utcNow, days);
        var library = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
        var maps = Path.Combine(library, "Maps");
        CheckRoots(library, maps);
        var root = DirectoryEntry(maps, "");
        var candidates = new List<Candidate>(); var kept = new List<Decision>(); var rejected = new List<Decision>();
        foreach (var path in Directory.EnumerateFileSystemEntries(maps).Order(StringComparer.Ordinal))
        {
            try
            {
                var attrs = File.GetAttributes(path);
                // Root files, including the opt-in configuration, are never deletion candidates.
                if ((attrs & FileAttributes.Directory) == 0)
                {
                    kept.Add(new(path, "Root file")); continue;
                }
                EnsureDirectChild(maps, path);
                if (HasRecentModification(path, utcNow.AddDays(-days)))
                { kept.Add(new(path, "Modified at or after cutoff")); continue; }
                var candidate = new Candidate(path, Snapshot(path));
                if (candidate.LatestModificationUtc < utcNow.AddDays(-days)) candidates.Add(candidate);
                else kept.Add(new(path, "Modified at or after cutoff"));
            }
            catch (Exception e) when (IsFilesystemFailure(e)) { rejected.Add(new(path, e.Message)); }
        }
        return new(library, maps, utcNow, days, root, candidates.ToArray(), kept.ToArray(), rejected.ToArray());
    }

    /// <summary>
    /// Revalidates the complete plan before any deletion, then again immediately before each deletion.
    /// Concurrent edits cause a skip. This is not a filesystem transaction: callers must keep editors closed.
    /// </summary>
    public static Report Apply(Plan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var deleted = new List<Decision>(); var skipped = new List<Decision>(); var errors = new List<Decision>();
        try
        {
            CheckRoots(plan.LibraryRoot, plan.MapsRoot);
            if (!SameRoot(plan.RootIdentity, DirectoryEntry(plan.MapsRoot, "")))
                throw new IOException("Maps root identity changed since audit.");
            // Validate every candidate path before the first destructive operation.
            foreach (var c in plan.Candidates) EnsureDirectChild(plan.MapsRoot, c.FullPath);
        }
        catch (Exception e) when (IsFilesystemFailure(e))
        { return new("Rejected", plan, errors: [new(plan.MapsRoot, e.Message)]); }

        var ready = new List<Candidate>();
        foreach (var c in plan.Candidates)
        {
            try
            {
                if (!SameSnapshot(c.Entries, Snapshot(c.FullPath))) skipped.Add(new(c.FullPath, "Changed since audit"));
                else ready.Add(c);
            }
            catch (Exception e) when (IsFilesystemFailure(e)) { skipped.Add(new(c.FullPath, e.Message)); }
        }
        foreach (var c in ready)
        {
            try
            {
                CheckRoots(plan.LibraryRoot, plan.MapsRoot);
                if (!SameRoot(plan.RootIdentity, DirectoryEntry(plan.MapsRoot, "")))
                    throw new IOException("Maps root identity changed since audit.");
                EnsureDirectChild(plan.MapsRoot, c.FullPath);
                if (!SameSnapshot(c.Entries, Snapshot(c.FullPath)))
                { skipped.Add(new(c.FullPath, "Changed during apply")); continue; }
                Directory.Delete(c.FullPath, recursive: true);
                deleted.Add(new(c.FullPath, "Deleted complete old folder"));
            }
            catch (Exception e) when (IsFilesystemFailure(e)) { errors.Add(new(c.FullPath, e.Message)); }
        }
        return new("Completed", plan, deleted, skipped, errors);
    }

    /// <summary>No configuration, disabled configuration or invalid configuration never deletes anything.</summary>
    public static Report RunConfigured(string libraryRoot, DateTime utcNow)
    {
        string config = Path.Combine(Path.GetFullPath(libraryRoot), "Maps", ConfigFileName);
        try
        {
            if (!File.Exists(config)) return new("NotConfigured", null);
            CheckRoots(Path.GetFullPath(libraryRoot), Path.GetDirectoryName(config)!);
            CheckFile(config);
            using var json = JsonDocument.Parse(File.ReadAllBytes(config));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3 ||
                !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1 ||
                !root.TryGetProperty("enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !root.TryGetProperty("days", out var daysElement) || daysElement.ValueKind != JsonValueKind.Number || !daysElement.TryGetInt32(out var days))
                throw new InvalidDataException("Invalid retention configuration (requires version, enabled and days).");
            ValidateTime(utcNow, days);
            if (!enabled.GetBoolean()) return new("Disabled", null);
            return Apply(Audit(libraryRoot, utcNow, days));
        }
        catch (Exception e) when (IsFilesystemFailure(e) || e is JsonException or InvalidOperationException or FormatException or OverflowException)
        { return new("InvalidConfiguration", null, errors: [new(config, e.Message)]); }
    }

    private static void ValidateTime(DateTime utcNow, int days)
    {
        if (utcNow.Kind != DateTimeKind.Utc) throw new ArgumentException("utcNow must have UTC kind.", nameof(utcNow));
        if (days <= 0 || days > 36500 || utcNow.Ticks < TimeSpan.FromDays(days).Ticks)
            throw new ArgumentOutOfRangeException(nameof(days));
    }

    // Metadata-only first pass: recent trees never need their contents opened or hashed.
    private static bool HasRecentModification(string path, DateTime cutoff)
    {
        var directory = DirectoryEntry(path, "");
        if (directory.LastWriteTimeUtc >= cutoff) return true;
        foreach (var child in Directory.EnumerateFileSystemEntries(path))
        {
            var attrs = File.GetAttributes(child);
            if ((attrs & FileAttributes.Directory) != 0)
            { if (HasRecentModification(child, cutoff)) return true; }
            else
            {
                if (File.GetLastWriteTimeUtc(child) >= cutoff) return true;
                CheckFile(child);
            }
        }
        return false;
    }

    private static Entry[] Snapshot(string root)
    {
        var entries = new List<Entry>();
        Walk(root, "");
        return entries.OrderBy(e => e.RelativePath, StringComparer.Ordinal).ToArray();
        void Walk(string path, string relative)
        {
            var directory = DirectoryEntry(path, relative); entries.Add(directory);
            foreach (var child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
            {
                var attrs = File.GetAttributes(child);
                var rel = Path.GetRelativePath(root, child);
                if ((attrs & FileAttributes.Directory) != 0) Walk(child, rel);
                else
                {
                    CheckFile(child);
                    var before = new FileInfo(child); var length = before.Length; var modified = before.LastWriteTimeUtc;
                    var created = before.CreationTimeUtc; var originalAttrs = before.Attributes;
                    using var file = new FileStream(child, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var sha = Convert.ToHexString(SHA256.HashData(file));
                    before.Refresh();
                    if (before.Length != length || before.LastWriteTimeUtc != modified || before.CreationTimeUtc != created || before.Attributes != originalAttrs)
                        throw new IOException("File changed during snapshot: " + child);
                    entries.Add(new(rel, false, length, modified, created, originalAttrs, sha));
                }
            }
            if (DirectoryEntry(path, relative) != directory) throw new IOException("Directory changed during snapshot: " + path);
        }
    }

    private static bool SameSnapshot(IEnumerable<Entry> before, Entry[] after) => before.SequenceEqual(after);
    private static bool SameRoot(Entry a, Entry b) => a.IsDirectory && b.IsDirectory &&
        a.CreationTimeUtc == b.CreationTimeUtc && a.Attributes == b.Attributes;

    private static Entry DirectoryEntry(string path, string relative)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists) throw new DirectoryNotFoundException(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null)
            throw new IOException("Directory links/junctions are forbidden: " + path);
        return new(relative, true, 0, info.LastWriteTimeUtc, info.CreationTimeUtc, info.Attributes, "");
    }
    private static void CheckRoots(string library, string maps)
    {
        if (!string.Equals(Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(library)), "Maps"),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(maps)), PathComparison))
            throw new IOException("Invalid Maps root.");
        // Reject links anywhere in the resolved directory chain, including Library and Maps themselves.
        for (var d = new DirectoryInfo(maps); d is not null; d = d.Parent) _ = DirectoryEntry(d.FullName, "");
    }
    private static void EnsureDirectChild(string maps, string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!string.Equals(Path.GetDirectoryName(full), maps, PathComparison) ||
            string.Equals(full, maps, PathComparison)) throw new IOException("Candidate is not a direct Maps child: " + path);
        _ = DirectoryEntry(full, "");
    }
    private static void CheckFile(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget is not null) throw new IOException("File link is forbidden: " + path);
        if ((file.Attributes & FileAttributes.ReparsePoint) == 0) return;
        // NTFS WOF-backed compressed files are legitimate files, not links. Deny every other reparse tag.
        if (!OperatingSystem.IsWindows() || !IsAllowedFileReparseTag(ReadReparseTag(path)))
            throw new IOException("Non-WOF file reparse point is forbidden: " + path);
    }
    internal static bool IsAllowedFileReparseTag(uint tag) => tag == WofTag;
    private static uint ReadReparseTag(string path)
    {
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException("Cannot inspect reparse point: " + path);
        var buffer = new byte[16384];
        if (!DeviceIoControl(handle, 0x000900A8, IntPtr.Zero, 0, buffer, buffer.Length, out var count, IntPtr.Zero) || count < 8)
            throw new IOException("Cannot read reparse point: " + path);
        return BitConverter.ToUInt32(buffer, 0);
    }
    private static bool IsFilesystemFailure(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint access, FileShare share,
        IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, int inputSize,
        byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
