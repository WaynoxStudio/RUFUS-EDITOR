using System.Diagnostics;
using System.Text.Json;
using RufusMapEditor.LegacyCompatibility.Portable;

namespace RufusMapEditor.LegacyCompatibility.Tests.Portable;

public sealed class MapLibraryRetentionTests : IDisposable
{
    private readonly string _workspace = Path.Combine(Path.GetTempPath(), "RufusRetentionTests-" + Guid.NewGuid().ToString("N"));
    private readonly DateTime _now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private string Library => Path.Combine(_workspace, "Library");
    private string Maps => Path.Combine(Library, "Maps");
    public MapLibraryRetentionTests() => Directory.CreateDirectory(Maps);
    private string Folder(string name, int age = 15)
    {
        var dir = Path.Combine(Maps, name); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "map.rufmap"), "original");
        StampTree(dir, _now.AddDays(-age)); return dir;
    }
    private static void StampTree(string dir, DateTime date)
    {
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(f, date);
        foreach (var d in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories)) Directory.SetLastWriteTimeUtc(d, date);
        Directory.SetLastWriteTimeUtc(dir, date);
    }
    private void Config(string json) => File.WriteAllText(Path.Combine(Maps, MapLibraryRetention.ConfigFileName), json);
    private MapLibraryRetention.Plan Audit() => MapLibraryRetention.Audit(Library, _now);

    [Fact]
    public void Older_folder_has_immutable_full_content_snapshot_and_exact_bytes()
    {
        var folder = Folder("123");
        var plan = Audit(); var candidate = Assert.Single(plan.Candidates);
        Assert.Equal(folder, candidate.FullPath); Assert.Equal(8, candidate.Bytes); Assert.Equal(8, plan.Bytes);
        Assert.Equal(_now.AddDays(-14), plan.CutoffUtc);
        Assert.Collection(candidate.Entries, e => Assert.True(e.IsDirectory),
            e => { Assert.False(e.IsDirectory); Assert.Equal("map.rufmap", e.RelativePath); Assert.Equal(64, e.Sha256.Length); });
        Assert.Throws<NotSupportedException>(() => ((IList<MapLibraryRetention.Candidate>)plan.Candidates).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<MapLibraryRetention.Entry>)candidate.Entries).Clear());
        Assert.True(Directory.Exists(folder));
    }

    [Theory]
    [InlineData(14)] [InlineData(13)] [InlineData(0)] [InlineData(-1)]
    public void Cutoff_is_strict_and_recent_or_future_folders_are_kept(int age)
    {
        var folder = Folder("keep", age); Assert.Empty(Audit().Candidates);
        var report = MapLibraryRetention.Apply(Audit()); Assert.Empty(report.Deleted); Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void New_child_file_protects_whole_old_folder_even_if_parent_time_is_old()
    {
        var folder = Folder("old"); File.WriteAllText(Path.Combine(folder, "new.txt"), "recent");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "new.txt"), _now);
        Directory.SetLastWriteTimeUtc(folder, _now.AddDays(-30)); Assert.Empty(Audit().Candidates);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Recent_tree_keeps_locked_file_without_opening_its_content(bool recentParent)
    {
        var folder = Folder("locked", recentParent ? 1 : 20);
        var file = Path.Combine(folder, "map.rufmap");
        if (!recentParent) File.SetLastWriteTimeUtc(file, _now);
        using var locked = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var plan = Audit(); Assert.Empty(plan.Candidates); Assert.Empty(plan.Rejected); Assert.Single(plan.Kept);
    }

    [Fact]
    public void Recent_nested_directory_also_protects_whole_folder()
    {
        var folder = Folder("old"); var nested = Path.Combine(folder, "Autosave"); Directory.CreateDirectory(nested);
        Directory.SetLastWriteTimeUtc(nested, _now); Directory.SetLastWriteTimeUtc(folder, _now.AddDays(-30));
        Assert.Empty(Audit().Candidates);
    }

    [Fact]
    public void Whole_old_folder_is_deleted_but_root_files_and_other_roots_are_preserved()
    {
        var old = Folder("AutoSave"); Directory.CreateDirectory(Path.Combine(old, "nested"));
        File.WriteAllText(Path.Combine(old, "nested", "state.bin"), "state"); StampTree(old, _now.AddDays(-20));
        var recent = Folder("new", 1); var rootFile = Path.Combine(Maps, "readme.txt"); File.WriteAllText(rootFile, "keep");
        Config("{\"version\":1,\"enabled\":true,\"days\":14}");
        var outside = Path.Combine(Library, "Images"); Directory.CreateDirectory(outside); File.WriteAllText(Path.Combine(outside, "x"), "keep");
        var plan = Audit(); var report = MapLibraryRetention.Apply(plan);
        Assert.Single(report.Deleted); Assert.Equal(13, report.DeletedBytes); Assert.Empty(report.Errors);
        Assert.False(Directory.Exists(old)); Assert.True(Directory.Exists(recent)); Assert.True(Directory.Exists(Maps));
        Assert.True(File.Exists(rootFile)); Assert.True(File.Exists(Path.Combine(Maps, MapLibraryRetention.ConfigFileName)));
        Assert.True(File.Exists(Path.Combine(outside, "x")));
    }

    [Fact]
    public void Multiple_folders_delete_despite_parent_modification_after_each_delete()
    {
        Folder("one"); Folder("two"); Folder("three");
        var report = MapLibraryRetention.Apply(Audit()); Assert.Equal(3, report.Deleted.Count); Assert.Empty(report.Errors);
    }

    [Fact]
    public void Late_edit_skips_changed_folder_and_keeps_other_candidates_eligible()
    {
        var changed = Folder("changed"); var unchanged = Folder("unchanged"); var plan = Audit();
        File.WriteAllText(Path.Combine(changed, "map.rufmap"), "new content");
        var report = MapLibraryRetention.Apply(plan);
        Assert.Single(report.Skipped); Assert.Single(report.Deleted); Assert.True(Directory.Exists(changed));
        Assert.False(Directory.Exists(unchanged));
    }

    [Fact]
    public void Same_length_content_edit_with_restored_times_is_still_detected()
    {
        var folder = Folder("changed"); var plan = Audit(); var file = Path.Combine(folder, "map.rufmap");
        var modified = File.GetLastWriteTimeUtc(file); var created = File.GetCreationTimeUtc(file);
        File.WriteAllText(file, "MODIFIED"); File.SetLastWriteTimeUtc(file, modified); File.SetCreationTimeUtc(file, created);
        Directory.SetLastWriteTimeUtc(folder, plan.Candidates[0].LatestModificationUtc);
        var report = MapLibraryRetention.Apply(plan); Assert.Single(report.Skipped); Assert.Empty(report.Deleted);
        Assert.Equal("MODIFIED", File.ReadAllText(file));
    }

    [Fact]
    public void New_descendant_added_after_audit_causes_skip()
    {
        var folder = Folder("old"); var plan = Audit(); Directory.CreateDirectory(Path.Combine(folder, "new"));
        StampTree(folder, _now.AddDays(-20));
        var report = MapLibraryRetention.Apply(plan); Assert.Single(report.Skipped); Assert.Empty(report.Deleted);
    }

    [Fact]
    public void Missing_candidate_is_skipped_and_never_recreated()
    {
        var folder = Folder("old"); var plan = Audit(); Directory.Delete(folder, true);
        var report = MapLibraryRetention.Apply(plan);
        Assert.Equal("Rejected", report.Status); Assert.Empty(report.Deleted); Assert.False(Directory.Exists(folder));
    }

    private void LinkDirectory(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            var p = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            p.ArgumentList.Add("/c"); p.ArgumentList.Add("mklink"); p.ArgumentList.Add("/J"); p.ArgumentList.Add(link); p.ArgumentList.Add(target);
            using var process = Process.Start(p)!; var text = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd(); process.WaitForExit();
            Assert.True(process.ExitCode == 0, text);
        }
        else Directory.CreateSymbolicLink(link, target);
    }

    [Fact]
    public void Direct_child_junction_is_rejected_without_following_outside_target()
    {
        var outside = Path.Combine(_workspace, "Outside"); Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "safe.txt"), "safe"); var link = Path.Combine(Maps, "link");
        LinkDirectory(link, outside);
        try
        {
            var plan = Audit(); Assert.Empty(plan.Candidates); Assert.Single(plan.Rejected);
            Assert.Empty(MapLibraryRetention.Apply(plan).Deleted); Assert.Equal("safe", File.ReadAllText(Path.Combine(outside, "safe.txt")));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Nested_junction_rejects_entire_candidate_and_preserves_outside_target()
    {
        var folder = Folder("old"); var outside = Path.Combine(_workspace, "Outside"); Directory.CreateDirectory(outside);
        var link = Path.Combine(folder, "nested"); LinkDirectory(link, outside);
        Directory.SetLastWriteTimeUtc(folder, _now.AddDays(-20));
        try { var plan = Audit(); Assert.Empty(plan.Candidates); Assert.Single(plan.Rejected); Assert.True(Directory.Exists(outside)); }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Link_substitution_after_audit_aborts_before_any_deletion()
    {
        var first = Folder("a"); var second = Folder("b"); var plan = Audit();
        var outside = Path.Combine(_workspace, "Outside"); Directory.Move(second, outside); LinkDirectory(second, outside);
        try
        {
            var report = MapLibraryRetention.Apply(plan); Assert.Equal("Rejected", report.Status);
            Assert.Empty(report.Deleted); Assert.True(Directory.Exists(first)); Assert.True(File.Exists(Path.Combine(outside, "map.rufmap")));
        }
        finally { Directory.Delete(second); }
    }

    [Fact]
    public void Maps_root_junction_is_rejected()
    {
        var outside = Path.Combine(_workspace, "Outside"); Directory.Move(Maps, outside); LinkDirectory(Maps, outside);
        try { Assert.Throws<IOException>(() => Audit()); }
        finally { Directory.Delete(Maps); Directory.CreateDirectory(Maps); }
    }

    [Fact]
    public void Root_replacement_after_audit_is_rejected()
    {
        Folder("old"); var plan = Audit(); Directory.Move(Maps, Path.Combine(Library, "PreviousMaps")); Directory.CreateDirectory(Maps);
        Directory.SetCreationTimeUtc(Maps, _now.AddDays(1));
        var report = MapLibraryRetention.Apply(plan); Assert.Equal("Rejected", report.Status); Assert.Empty(report.Deleted);
        Assert.True(Directory.Exists(Path.Combine(Library, "PreviousMaps", "old")));
    }

    [Fact]
    public void No_configuration_is_noop_and_does_not_create_it()
    {
        var folder = Folder("old"); var report = MapLibraryRetention.RunConfigured(Library, _now);
        Assert.Equal("NotConfigured", report.Status); Assert.Null(report.Plan); Assert.True(Directory.Exists(folder));
        Assert.False(File.Exists(Path.Combine(Maps, MapLibraryRetention.ConfigFileName)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("{\"version\":2,\"enabled\":true,\"days\":14}")]
    [InlineData("{\"version\":1,\"enabled\":true,\"days\":0}")]
    [InlineData("{\"version\":1,\"enabled\":true,\"days\":-1}")]
    [InlineData("{\"version\":1,\"enabled\":true,\"days\":1.5}")]
    [InlineData("{\"version\":1,\"enabled\":\"true\",\"days\":14}")]
    [InlineData("{\"version\":1,\"enabled\":true,\"days\":14,\"extra\":true}")]
    [InlineData("{\"version\":1,\"enabled\":true,\"enabled\":true}")]
    public void Invalid_configuration_fails_closed(string json)
    {
        var folder = Folder("old"); Config(json); var report = MapLibraryRetention.RunConfigured(Library, _now);
        Assert.Equal("InvalidConfiguration", report.Status); Assert.NotEmpty(report.Errors); Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void Disabled_configuration_is_noop()
    {
        var folder = Folder("old"); Config("{\"version\":1,\"enabled\":false,\"days\":14}");
        Assert.Equal("Disabled", MapLibraryRetention.RunConfigured(Library, _now).Status); Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void Configured_run_deletes_only_eligible_folders()
    {
        var old = Folder("old"); var recent = Folder("new", 1); Config("{\"version\":1,\"enabled\":true,\"days\":14}");
        var report = MapLibraryRetention.RunConfigured(Library, _now);
        Assert.Equal("Completed", report.Status); Assert.Single(report.Deleted); Assert.False(Directory.Exists(old)); Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public void Invalid_time_or_days_does_not_audit()
    {
        Assert.Throws<ArgumentException>(() => MapLibraryRetention.Audit(Library, DateTime.SpecifyKind(_now, DateTimeKind.Local)));
        Assert.Throws<ArgumentOutOfRangeException>(() => MapLibraryRetention.Audit(Library, _now, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => MapLibraryRetention.Audit(Library, _now, int.MaxValue));
    }

    [Fact]
    public void Only_WOF_file_reparse_tag_is_accepted()
    {
        Assert.True(MapLibraryRetention.IsAllowedFileReparseTag(0x80000017));
        Assert.False(MapLibraryRetention.IsAllowedFileReparseTag(0xA000000C)); // symlink
        Assert.False(MapLibraryRetention.IsAllowedFileReparseTag(0xA0000003)); // mount point
        Assert.False(MapLibraryRetention.IsAllowedFileReparseTag(0));
    }

    [Fact]
    public void Native_compact_compressed_file_can_be_audited_and_deleted_as_regular_content()
    {
        // Non-Windows has no WOF filesystem; its policy still rejects unsupported reparse tags.
        if (!OperatingSystem.IsWindows())
        { Assert.True(MapLibraryRetention.IsAllowedFileReparseTag(0x80000017)); return; }
        var folder = Folder("compressed"); var file = Path.Combine(folder, "map.rufmap");
        var content = new string('x', 131072); File.WriteAllText(file, content);
        var processInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "compact.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "/c", "/i", "/f", "/exe:lzx", file }) processInfo.ArgumentList.Add(arg);
        using var process = Process.Start(processInfo)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd(); process.WaitForExit();
        Assert.True(process.ExitCode == 0, output);
        // compact can use transparent NTFS compression without exposing FILE_ATTRIBUTE_REPARSE_POINT.
        // This integration check covers compressed bytes; WOF tag allowlisting is tested separately.
        Assert.Equal(content, File.ReadAllText(file));
        StampTree(folder, _now.AddDays(-20));
        var plan = Audit(); Assert.Empty(plan.Rejected); Assert.Single(plan.Candidates);
        Assert.Equal(131072, plan.Bytes); Assert.Equal(content, File.ReadAllText(file));
        var report = MapLibraryRetention.Apply(plan); Assert.Single(report.Deleted); Assert.Empty(report.Errors);
        Assert.False(Directory.Exists(folder));
    }

    public void Dispose()
    {
        var resolved = Path.GetFullPath(_workspace);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), resolved);
        Assert.StartsWith("RufusRetentionTests-", Path.GetFileName(resolved));
        if (Directory.Exists(resolved)) Directory.Delete(resolved, recursive: true);
    }
}
