using System.Drawing;
using System.IO.Compression;
using System.Text;
using RufusMapEditor.LegacyCompatibility.Wearables;
using RufusMapEditor.LegacyCompatibility.VisualLibrary.SwfSprite;

namespace RufusMapEditor.LegacyCompatibility.Tests.Wearables;

public sealed class WearableThumbnailServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rufus-thumb-" + Guid.NewGuid().ToString("N"));
    public WearableThumbnailServiceTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);
    private static byte[] Label(string text) => DraftSwfFixture.Tag(43, Encoding.UTF8.GetBytes(text + "\0"));
    private static byte[] Bank(byte red = 200, byte[]? extra = null, int child = 1)
    {
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, true))
            for (int i = 0; i < 64; i++) z.Write(new byte[] { 255, red, 40, 80 });
        byte[] bitmap = new byte[] { 1, 0, 5, 8, 0, 8, 0 }.Concat(compressed.ToArray()).ToArray();
        return DraftSwfFixture.Movie(DraftSwfFixture.Tag(36, bitmap),
            DraftSwfFixture.Sprite(2, 3, Label("L"), DraftSwfFixture.Tag(1, []), DraftSwfFixture.Tag(1, []), Label("R"),
                DraftSwfFixture.Tag(26, new byte[] { 2, 1, 0, (byte)child, 0 }), extra ?? DraftSwfFixture.Tag(12, [7, 0]), DraftSwfFixture.Tag(1, []), DraftSwfFixture.Tag(0, [])),
            DraftSwfFixture.Export(2, "16_1"), DraftSwfFixture.Tag(0, []));
    }
    private WearableAsset Put(string path, byte[] bytes)
    {
        File.WriteAllBytes(Path.Combine(_root, path), bytes);
        return new(new(path, WearableSwfDocument.Hash(bytes), "16_1"), 2, ["L", "R"]);
    }
    [Fact]
    public async Task Exact_export_and_real_label_frame_render_png_without_changing_source()
    {
        byte[] raw = Bank(); var asset = Put("a.swf", raw); var service = new WearableThumbnailService();
        var result = await service.RenderDetailedAsync(_root, asset, 128);
        Assert.True(result.Success, result.Diagnostic); Assert.Equal("R", result.Pose); Assert.Equal(2, result.FrameIndex);
        using var image = new Bitmap(new MemoryStream(result.Png!)); Assert.Equal(128, image.Width); Assert.Equal(128, image.Height);
        Assert.True(image.GetPixel(64, 64).A > 200); Assert.Equal(raw, File.ReadAllBytes(Path.Combine(_root, "a.swf")));
    }
    [Fact]
    public async Task Concurrent_same_identity_is_single_flight_and_returns_independent_buffers()
    {
        var asset = Put("a.swf", Bank()); var service = new WearableThumbnailService();
        var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => service.RenderAsync(_root, asset)));
        Assert.All(all, png => Assert.NotNull(png)); Assert.Equal(1, service.Statistics.BankLoads); Assert.Equal(1, service.Statistics.Renders); Assert.Equal(19, service.Statistics.ThumbnailHits);
        byte original = all[1]![0]; all[0]![0] = 0; Assert.Equal(original, all[1]![0]);
        Assert.Equal(original, (await service.RenderAsync(_root, asset))![0]);
    }
    [Fact]
    public async Task Same_size_same_timestamp_source_edit_invalidates_old_identity_and_cache()
    {
        var asset = Put("a.swf", Bank()); var service = new WearableThumbnailService();
        Assert.NotNull(await service.RenderAsync(_root, asset));
        string path = Path.Combine(_root, "a.swf"); DateTime stamp = File.GetLastWriteTimeUtc(path);
        byte[] changed = File.ReadAllBytes(path); changed[3] = 9; File.WriteAllBytes(path, changed); File.SetLastWriteTimeUtc(path, stamp);
        var stale = await service.RenderDetailedAsync(_root, asset);
        Assert.Null(stale.Png); Assert.StartsWith("source-changed", stale.Diagnostic); Assert.Equal(0, service.Statistics.BankBytes); Assert.Equal(0, service.Statistics.ThumbnailBytes);
        var current = asset with { Identity = asset.Identity with { BankSha256 = WearableSwfDocument.Hash(changed) } };
        Assert.NotNull(await service.RenderAsync(_root, current)); Assert.Equal(2, service.Statistics.Renders);
    }
    [Fact]
    public async Task Same_export_in_different_banks_never_shares_png()
    {
        var first = Put("a.swf", Bank(200)); var second = Put("b.swf", Bank(25)); var service = new WearableThumbnailService();
        var a = await service.RenderAsync(_root, first); var b = await service.RenderAsync(_root, second);
        Assert.NotEqual(a, b); Assert.Equal(2, service.Statistics.Renders);
    }
    [Fact]
    public async Task Bounded_LRU_evicts_bank_and_thumbnail_and_reloads_on_demand()
    {
        byte[] bytes = Bank(); var a = Put("a.swf", bytes); var b = Put("b.swf", bytes); var service = new WearableThumbnailService(bytes.Length, 1, 1024 * 1024);
        Assert.NotNull(await service.RenderAsync(_root, a)); Assert.NotNull(await service.RenderAsync(_root, b)); Assert.NotNull(await service.RenderAsync(_root, a));
        Assert.Equal(3, service.Statistics.BankLoads); Assert.Equal(3, service.Statistics.Renders); Assert.Equal(bytes.Length, service.Statistics.BankBytes);
    }
    [Fact]
    public async Task Zero_cache_budget_still_renders_without_retaining_buffers()
    {
        var a = Put("a.swf", Bank()); var service = new WearableThumbnailService(0, 0, 0);
        Assert.NotNull(await service.RenderAsync(_root, a)); Assert.Equal(0, service.Statistics.BankBytes); Assert.Equal(0, service.Statistics.ThumbnailBytes);
    }
    [Fact]
    public async Task Canceled_request_does_not_render_or_poison_next_request()
    {
        var a = Put("a.swf", Bank()); var service = new WearableThumbnailService(); using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RenderAsync(_root, a, 96, canceled.Token));
        Assert.Equal(0, service.Statistics.Renders); Assert.NotNull(await service.RenderAsync(_root, a));
    }
    [Fact]
    public async Task Identity_mismatch_never_chooses_another_sprite()
    {
        var a = Put("a.swf", Bank()); var service = new WearableThumbnailService();
        Assert.Equal("export-identity-mismatch", (await service.RenderDetailedAsync(_root, a with { CharacterId = 1 })).Diagnostic);
        Assert.Equal("export-identity-mismatch", (await service.RenderDetailedAsync(_root, a with { Identity = a.Identity with { ExportName = "16_999" } })).Diagnostic);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Unsupported_actions_or_missing_import_return_diagnostic_not_partial_preview(bool action)
    {
        var a = Put("a.swf", action ? Bank(extra: DraftSwfFixture.Tag(12, [0x96, 0, 0, 0])) : Bank(child: 9));
        var result = await new WearableThumbnailService().RenderDetailedAsync(_root, a);
        Assert.Null(result.Png); Assert.Equal(action ? "unsupported-actions" : "unsupported-symbol-or-import", result.Diagnostic);
    }
    [Fact]
    public async Task Explicit_external_import_is_read_only_and_checks_SHA_without_copying_into_clips()
    {
        var asset = Put("a.swf", Bank()); string path = Path.Combine(_root, "a.swf"); byte[] before = File.ReadAllBytes(path);
        var root = Path.Combine(_root, "clips"); Directory.CreateDirectory(root);
        var imported = asset with { Identity = asset.Identity with { SourceFilePath = path } };
        var service = new WearableThumbnailService();
        Assert.NotNull(await service.RenderAsync(root, imported)); Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        Assert.Equal(before, File.ReadAllBytes(path));
        var stale = imported with { Identity = imported.Identity with { BankSha256 = new string('0', 64) } };
        Assert.StartsWith("source-changed", (await service.RenderDetailedAsync(root, stale)).Diagnostic);
        var escaped = asset with { Identity = asset.Identity with { BankRelativePath = "../a.swf" } };
        Assert.Contains("fuera", (await service.RenderDetailedAsync(root, escaped)).Diagnostic);
    }
    [Fact]
    public async Task Explicit_import_rejects_junction_ancestors_and_URI_sources()
    {
        var a = Put("a.swf", Bank()); string target = Path.Combine(_root, "real"), link = Path.Combine(_root, "linked"); Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "a.swf"), Bank());
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!; process.WaitForExit(); Assert.Equal(0, process.ExitCode);
        try
        {
            var service = new WearableThumbnailService();
            var imported = a with { Identity = a.Identity with { SourceFilePath = Path.Combine(link, "a.swf") } };
            Assert.Null((await service.RenderDetailedAsync(_root, imported)).Png);
            var remote = a with { Identity = a.Identity with { SourceFilePath = "https://example.invalid/a.swf" } };
            Assert.Equal("invalid-explicit-source-path", (await service.RenderDetailedAsync(_root, remote)).Diagnostic);
        }
        finally { Directory.Delete(link); }
    }
    [Theory]
    [InlineData(0)] [InlineData(95)] [InlineData(256)]
    public async Task Unsupported_output_sizes_are_rejected(int size) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new WearableThumbnailService().RenderAsync(_root, Put("a.swf", Bank()), size));
}
