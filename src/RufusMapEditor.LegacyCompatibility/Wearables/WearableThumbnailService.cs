using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using RufusMapEditor.LegacyCompatibility.VisualLibrary.SwfSprite;

namespace RufusMapEditor.LegacyCompatibility.Wearables;

public sealed record WearableThumbnailResult(byte[]? Png, string Diagnostic, string SourceSha256, string? Pose = null, int FrameIndex = 0)
{
    public bool Success => Png is not null;
}
public sealed record WearableThumbnailStatistics(long BankLoads, long Renders, long ThumbnailHits, long BankBytes, long ThumbnailBytes);

/// <summary>Static GDI catalogue thumbnails, never an AVM/animation substitute. No disk cache.
/// Each request verifies source SHA, including cache hits; callers receive their own PNG buffer.</summary>
public sealed class WearableThumbnailService
{
    private readonly SemaphoreSlim _worker = new(1, 1);
    private readonly long _bankLimit, _thumbnailLimit;
    private readonly int _thumbnailCount;
    private readonly LinkedList<Bank> _banks = new();
    private readonly LinkedList<Thumb> _thumbnails = new();
    private long _bankBytes, _thumbnailBytes, _loads, _renders, _hits;
    private sealed record Bank(string Path, string Sha, byte[] Bytes, WearableSwfDocument Document);
    private sealed record Thumb(string Key, WearableThumbnailResult Result);

    public WearableThumbnailService(long bankCacheBytes = 32 * 1024 * 1024, int thumbnailCount = 256, long thumbnailCacheBytes = 16 * 1024 * 1024)
    {
        if (bankCacheBytes < 0 || bankCacheBytes > 32 * 1024 * 1024 || thumbnailCount < 0 || thumbnailCount > 4096 || thumbnailCacheBytes < 0 || thumbnailCacheBytes > 32 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(bankCacheBytes));
        _bankLimit = bankCacheBytes; _thumbnailCount = thumbnailCount; _thumbnailLimit = thumbnailCacheBytes;
    }
    public WearableThumbnailStatistics Statistics => new(Interlocked.Read(ref _loads), Interlocked.Read(ref _renders), Interlocked.Read(ref _hits), Interlocked.Read(ref _bankBytes), Interlocked.Read(ref _thumbnailBytes));

    public async Task<byte[]?> RenderAsync(string clipsRoot, WearableAsset asset, int size = 96, CancellationToken cancellationToken = default) =>
        (await RenderDetailedAsync(clipsRoot, asset, size, cancellationToken).ConfigureAwait(false)).Png;

    public Task<WearableThumbnailResult> RenderDetailedAsync(string clipsRoot, WearableAsset asset, int size = 96, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (size is not (96 or 128)) throw new ArgumentOutOfRangeException(nameof(size), "Use 96 or 128 pixels.");
        // Disk hashing, SWF parsing and GDI composition must never run on the WPF dispatcher.
        return Task.Run(async () =>
        {
            await _worker.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { return await RenderCore(clipsRoot, asset, size, cancellationToken).ConfigureAwait(false); }
            finally { _worker.Release(); }
        }, cancellationToken);
    }

    private async Task<WearableThumbnailResult> RenderCore(string root, WearableAsset asset, int size, CancellationToken ct)
    {
        string expected = asset.Identity.BankSha256;
        WearableThumbnailResult Fail(string message, string sha = "") => new(null, message, sha);
        try
        {
            bool imported = !string.IsNullOrWhiteSpace(asset.Identity.SourceFilePath);
            if (imported && (!Path.IsPathFullyQualified(asset.Identity.SourceFilePath!) ||
                (Uri.TryCreate(asset.Identity.SourceFilePath, UriKind.Absolute, out var uri) && !uri.IsFile)))
                return Fail("invalid-explicit-source-path");
            string path = Path.GetFullPath(imported ? asset.Identity.SourceFilePath! : Path.Combine(root, asset.Identity.BankRelativePath));
            // Explicit imports are user-selected read-only sources, not copies in clips.
            WearableAssetCatalog.ValidateReadPath(imported ? Path.GetDirectoryName(path)! : root, path);
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > WearableSwfDocument.MaxBytes) return Fail("source-too-large");
            string sha = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
            if (!StringComparer.OrdinalIgnoreCase.Equals(sha, expected))
            {
                InvalidatePath(path);
                return Fail("source-changed: rescan the catalogue", sha);
            }
            ct.ThrowIfCancellationRequested();
            string key = path + "|" + sha + "|" + asset.Identity.ExportName + "|" + asset.CharacterId + "|" + size;
            for (var node = _thumbnails.First; node is not null; node = node.Next)
                if (node.Value.Key == key)
                {
                    var result = Copy(node.Value.Result); _thumbnails.Remove(node); _thumbnails.AddFirst(node); Interlocked.Increment(ref _hits); return result;
                }
            Bank? bank = null;
            for (var node = _banks.First; node is not null; node = node.Next)
                if (StringComparer.OrdinalIgnoreCase.Equals(node.Value.Path, path) && node.Value.Sha == sha)
                { bank = node.Value; _banks.Remove(node); _banks.AddFirst(node); break; }
            if (bank is null)
            {
                var bytes = new byte[checked((int)stream.Length)]; stream.Position = 0;
                await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
                // Same locked handle, plus a second hash guards against non-Windows writers.
                if (WearableSwfDocument.Hash(bytes) != sha) return Fail("source-changed-during-read");
                bank = new(path, sha, bytes, WearableSwfDocument.Read(bytes)); Interlocked.Increment(ref _loads);
                if (bytes.LongLength <= _bankLimit)
                {
                    while (_bankBytes + bytes.LongLength > _bankLimit) RemoveLastBank();
                    _banks.AddFirst(bank); Interlocked.Add(ref _bankBytes, bytes.LongLength);
                }
            }
            if (!bank.Document.Exports.TryGetValue(asset.Identity.ExportName, out ushort id) || id != asset.CharacterId)
                return Fail("export-identity-mismatch", sha);
            ct.ThrowIfCancellationRequested();
            var body = SwfStream.Decompress(bank.Bytes);
            var sourceTags = SwfStream.EnumerateTags(body, SwfStream.SkipMovieHeader(body), body.Length).ToArray();
            if (sourceTags.Any(t => t.Code is 72 or 82 || (t.Code == 69 && t.Data.Length >= 4 && (BitConverter.ToUInt32(t.Data) & 8) != 0)))
                return Fail("unsupported-as3", sha);
            var sourceDefinitions = sourceTags.Where(t => t.Code is 2 or 22 or 32 or 33 or 83 or 20 or 21 or 35 or 36 or 39 or 46 or 84 or 10 or 11 or 37)
                .Where(t => t.Data.Length >= 2).GroupBy(t => (int)BitConverter.ToUInt16(t.Data)).ToDictionary(g => g.Key, g => g.First().Code);
            var movie = SwfMovieParser.Parse(bank.Bytes);
            try
            {
                if (!movie.Sprites.TryGetValue(id, out var sprite)) return Fail("unsupported-export: not a sprite", sha);
                var (frame, pose) = ChooseFrame(sprite);
                string? unsupported = CheckTimeline(movie, sourceDefinitions, id, frame, new HashSet<int>(), 0);
                if (unsupported is not null) return Fail(unsupported, sha);
                // Do not publish a partial silhouette if the GDI compositor ignored a dependency.
                var analysis = new SwfTimelineComposer(movie).Analyze(id, frame);
                if (analysis.IgnoredSymbols != 0) return Fail("unsupported-symbol-or-import", sha);
                ct.ThrowIfCancellationRequested();
                using var bitmap = SwfSpriteThumbnailRenderer.RasterizeToBitmap(bank.Bytes, id, frame, size, null, out var diagnostic);
                if (diagnostic?.Success != true) return Fail("render-empty", sha);
                using var output = new MemoryStream(); bitmap.Save(output, ImageFormat.Png);
                ct.ThrowIfCancellationRequested();
                var result = new WearableThumbnailResult(output.ToArray(), "static-gdi; nested timelines use frame 0; no AVM execution", sha, pose, frame);
                Interlocked.Increment(ref _renders);
                if (_thumbnailCount > 0 && result.Png!.LongLength <= _thumbnailLimit)
                {
                    while (_thumbnails.Count >= _thumbnailCount || _thumbnailBytes + result.Png.LongLength > _thumbnailLimit) RemoveLastThumb();
                    _thumbnails.AddFirst(new Thumb(key, result)); Interlocked.Add(ref _thumbnailBytes, result.Png.LongLength);
                }
                return Copy(result);
            }
            finally { foreach (var bitmap in movie.Bitmaps.Values) bitmap.Bitmap.Dispose(); }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or OverflowException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        { return Fail("preview-unavailable: " + ex.Message); }
    }
    private static WearableThumbnailResult Copy(WearableThumbnailResult value) => value with { Png = value.Png?.ToArray() };
    private void RemoveLastBank() { var node = _banks.Last!; _banks.RemoveLast(); Interlocked.Add(ref _bankBytes, -node.Value.Bytes.LongLength); }
    private void RemoveLastThumb() { var node = _thumbnails.Last!; _thumbnails.RemoveLast(); Interlocked.Add(ref _thumbnailBytes, -node.Value.Result.Png!.LongLength); }
    private void InvalidatePath(string path)
    {
        for (var node = _banks.First; node is not null;) { var next = node.Next; if (StringComparer.OrdinalIgnoreCase.Equals(node.Value.Path, path)) { Interlocked.Add(ref _bankBytes, -node.Value.Bytes.LongLength); _banks.Remove(node); } node = next; }
        for (var node = _thumbnails.First; node is not null;) { var next = node.Next; if (node.Value.Key.StartsWith(path + "|", StringComparison.OrdinalIgnoreCase)) { Interlocked.Add(ref _thumbnailBytes, -node.Value.Result.Png!.LongLength); _thumbnails.Remove(node); } node = next; }
    }
    internal static (int Frame, string? Pose) ChooseFrame(SwfSpriteDefinition sprite)
    {
        var labels = new Dictionary<string, int>(StringComparer.Ordinal); int frame = 0;
        foreach (var tag in SwfStream.EnumerateTags(sprite.TagBuffer, sprite.TagStart, sprite.TagEnd))
        {
            if (tag.Code == 1) frame++;
            if (tag.Code == 43) { int end = Array.IndexOf(tag.Data, (byte)0); if (end >= 0) labels.TryAdd(Encoding.UTF8.GetString(tag.Data, 0, end), frame); }
        }
        foreach (string pose in new[] { "R", "L", "F", "B", "S" })
            if (labels.TryGetValue(pose, out int selected) && selected < sprite.FrameCount) return (selected, pose);
        return (0, null);
    }
    private static string? CheckTimeline(SwfMovie movie, IReadOnlyDictionary<int, int> definitions, int id, int frame, HashSet<int> seen, int depth)
    {
        if (depth > 48 || !seen.Add(id)) return "unsupported-recursive-timeline";
        try
        {
            if (!movie.Sprites.TryGetValue(id, out var sprite)) return null;
            int current = 0;
            foreach (var tag in SwfStream.EnumerateTags(sprite.TagBuffer, sprite.TagStart, sprite.TagEnd))
            {
                if (current > frame) break;
                if (tag.Code == 1) current++;
                // Static stop/play/end are harmless. Other actions require the native runtime.
                if (tag.Code == 12 && tag.Data.Any(b => b is not (0 or 6 or 7))) return "unsupported-actions";
                if (tag.Code is 4 or 5 or 28 or 70) return "unsupported-placement";
                if (tag.Code == 26 && tag.Data.Length >= 5)
                {
                    if ((tag.Data[0] & 0xC0) != 0) return "unsupported-mask-or-clip-actions";
                    if ((tag.Data[0] & 2) != 0)
                    {
                        int child = BitConverter.ToUInt16(tag.Data, 3);
                        if (!movie.Sprites.ContainsKey(child) && !movie.Shapes.ContainsKey(child) && !movie.Bitmaps.ContainsKey(child))
                            return definitions.TryGetValue(child, out int code) ? $"unsupported-definition: tag {code}, character {child}" : "unsupported-symbol-or-import";
                        if (movie.Shapes.TryGetValue(child, out var shape) && shape.Paths.Any(p => p.Fills.Any(f => f.Kind == SwfFillKind.Other)))
                            return "unsupported-gradient-or-bitmap-fill";
                        if (movie.Sprites.ContainsKey(child)) { string? issue = CheckTimeline(movie, definitions, child, 0, seen, depth + 1); if (issue is not null) return issue; }
                    }
                }
            }
            return null;
        }
        finally { seen.Remove(id); }
    }
}
