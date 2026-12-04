using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace RufusMapEditor.LegacyCompatibility.Wearables;

/// <summary>One lazy private projector for visible catalogue cards. Reads original sources,
/// equips one exact draft on a real body and returns only RAM PNGs. Stop never touches another projector.</summary>
public sealed class NativeWearableThumbnailService : IDisposable
{
    private readonly string _root, _player;
    private WearableBody? _body;
    private readonly SemaphoreSlim _worker = new(1);
    private readonly object _lifecycle = new(), _events = new(), _cacheGate = new();
    private CancellationTokenSource _life = new();
    private NativeWearablePreviewSession? _session;
    private bool _initialized, _disposed;
    private long _sequence, _generation;
    private WearablePreviewFrame? _frame;
    private Capture? _capture;
    private string? _nativeError;
    private bool _runtimeReady, _bodyReady;
    private (string Action, TaskCompletionSource<bool> Completion)? _command;
    private readonly LinkedList<(string Key, byte[] Png)> _cache = new();
    private long _cacheBytes;
    private readonly Dictionary<string, int> _eventCounts = new(StringComparer.Ordinal);
    private readonly List<string> _trace = new();
    private string _stage = "not-started", _phase = "preflight";
    private int _expectedSlot;
    private string? _expectedUrl;
    private readonly long _startedAt = Environment.TickCount64;
    public int LastOwnedProjectorId { get; private set; }
    public bool NativeStarted => LastOwnedProjectorId != 0;
    public string LastStage { get { lock (_events) return _stage; } }
    public IReadOnlyDictionary<string, object?> GetDiagnostics()
    {
        lock (_events)
        {
            var fields = _capture?.Fields;
            string prefix = "anchor" + _expectedSlot + "_";
            return new Dictionary<string, object?>
            {
                ["stage"] = _stage, ["nativeStarted"] = NativeStarted, ["ownedProjectorId"] = LastOwnedProjectorId,
                ["sessionPresent"] = _session is not null,
                ["eventCounts"] = new Dictionary<string, int>(_eventCounts), ["trace"] = _trace.ToArray(),
                ["runtimeReady"] = _runtimeReady, ["bodyReady"] = _bodyReady, ["generation"] = _generation,
                ["nativeError"] = _nativeError, ["captureSequence"] = _capture?.Sequence, ["sequence"] = _sequence,
                ["expectedBody"] = _body?.RelativePath, ["expectedSlot"] = _expectedSlot,
                ["captureBody"] = fields?.GetValueOrDefault("body"), ["captureAnimation"] = fields?.GetValueOrDefault("animation"),
                ["captureDirection"] = fields?.GetValueOrDefault("direction"), ["captureGeneration"] = fields?.GetValueOrDefault("generation"),
                ["rootA"] = fields?.GetValueOrDefault("rootA"), ["rootD"] = fields?.GetValueOrDefault("rootD"),
                ["rootTx"] = fields?.GetValueOrDefault("rootTx"), ["rootTy"] = fields?.GetValueOrDefault("rootTy"),
                ["alphaPixels"] = _capture is null ? null : AlphaCount(_capture.Frame),
                ["loaded"] = fields?.GetValueOrDefault(prefix + "loaded"),
                ["artWidth"] = fields?.GetValueOrDefault(prefix + "artWidth"), ["artHeight"] = fields?.GetValueOrDefault(prefix + "artHeight"),
                ["expectedUrlMatched"] = _expectedUrl is not null && fields?.GetValueOrDefault(prefix + "draftUrl") == _expectedUrl,
                ["otherSlotsHaveDrafts"] = Enumerable.Range(1, 3).Where(i => i != _expectedSlot).Any(i => fields?.GetValueOrDefault("anchor" + i + "_draftUrl") is { Length: > 0 } value && value != "undefined")
            };
        }
    }
    private void Stage(string stage)
    {
        lock (_events) { _stage = stage; if (_trace.Count >= 96) _trace.RemoveAt(0); _trace.Add((Environment.TickCount64 - _startedAt) + "ms " + stage); }
    }
    private sealed record Capture(long Sequence, WearablePreviewFrame Frame, IReadOnlyDictionary<string, string> Fields);
    public string? LastDiagnostic { get; private set; }

    public NativeWearableThumbnailService(string clipsRoot, string playerExe, WearableBody? body = null)
    { _root = Path.GetFullPath(clipsRoot); _player = string.IsNullOrWhiteSpace(playerExe) ? "" : Path.GetFullPath(playerExe); _body = body; }

    public async Task<byte[]?> RenderAsync(WearableAsset asset, int size = 96, CancellationToken cancellationToken = default, WearableAnchorRule? rule = null) =>
        (await RenderDetailedAsync(asset, size, cancellationToken, rule).ConfigureAwait(false)).Png;

    public Task<WearableThumbnailResult> RenderDetailedAsync(WearableAsset asset, int size = 96, CancellationToken cancellationToken = default, WearableAnchorRule? rule = null)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (size is not (96 or 128)) throw new ArgumentOutOfRangeException(nameof(size));
        rule = rule is null ? null : rule with { AdjustmentMatrix = rule.AdjustmentMatrix.ToArray() };
        CancellationToken life;
        lock (_lifecycle) { ObjectDisposedException.ThrowIf(_disposed, this); life = _life.Token; }
        return Task.Run(async () =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(life, cancellationToken);
            await _worker.WaitAsync(linked.Token).ConfigureAwait(false);
            try { return await RenderCore(asset, size, linked.Token, rule).ConfigureAwait(false); }
            finally { _worker.Release(); }
        }, cancellationToken);
    }

    private async Task<WearableThumbnailResult> RenderCore(WearableAsset asset, int size, CancellationToken token, WearableAnchorRule? rule)
    {
        WearableThumbnailResult Fail(string message) { LastDiagnostic = message; return new(null, message, asset.Identity.BankSha256); }
        try
        {
            Stage("read-source");
            // Missing projector is a truthful unavailable state, never a made-up icon.
            if (_player.Length == 0 || !File.Exists(_player)) return Fail("native-player-unavailable");
            var (path, bytes) = await ReadAsset(asset, token).ConfigureAwait(false);
            if (_body is null)
            {
                string bodyPath = Path.Combine(_root, "sprites", "10.swf"); WearableAssetCatalog.ValidateReadPath(_root, bodyPath);
                byte[] bodyBytes = await File.ReadAllBytesAsync(bodyPath, token).ConfigureAwait(false);
                _body = new(10, "sprites/10.swf", WearableSwfDocument.Hash(bodyBytes), []);
            }
            string bodySource = NativeWearablePreviewSession.ResolveAsset(_root, _body.RelativePath);
            byte[] currentBody = await File.ReadAllBytesAsync(bodySource, token).ConfigureAwait(false);
            if (!StringComparer.OrdinalIgnoreCase.Equals(WearableSwfDocument.Hash(currentBody), _body.Sha256)) return Fail("body-source-changed: rescan catalogue");
            var transform = ResolveTransform(_body, rule);
            string adjustment = string.Join(",", transform.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
            string key = path + "|" + asset.Identity.BankSha256 + "|" + asset.Identity.ExportName + "|" + asset.CharacterId + "|" + _body.Sha256 + "|" + size + "|" + adjustment;
            token.ThrowIfCancellationRequested();
            lock (_cacheGate)
                for (var node = _cache.First; node is not null; node = node.Next)
                    if (node.Value.Key == key) { _cache.Remove(node); _cache.AddFirst(node); LastDiagnostic = "native-equipped-cache"; return new(node.Value.Png.ToArray(), LastDiagnostic, asset.Identity.BankSha256, "staticF", 0); }
            var doc = WearableSwfDocument.Read(bytes);
            if (!doc.Exports.TryGetValue(asset.Identity.ExportName, out ushort cid) || cid != asset.CharacterId) return Fail("export-identity-mismatch");
            string[] split = asset.Identity.ExportName.Split('_');
            if (split.Length != 2 || !int.TryParse(split[0], out int type) || type is not (16 or 134 or 17 or 18 or 131)) return Fail("unsupported-wearable-type");
            int slot = type is 16 or 134 ? 1 : type == 17 ? 2 : 3;
            byte[] draft = WearableDraftMovie.Build(bytes, cid);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            var ct = deadline.Token;
            var session = EnsureSession(ct);
            if (!_initialized)
            {
                _phase = "initialize"; Stage("await-runtime-ready");
                await Wait(() => _runtimeReady, ct).ConfigureAwait(false);
                await Command(session, "view", ct, ("x", "256"), ("y", "360"), ("zoom", "500")).ConfigureAwait(false);
                await Command(session, "body", ct, ("body", _body.RelativePath)).ConfigureAwait(false);
                Stage("await-body-ready");
                await Wait(() => _bodyReady, ct).ConfigureAwait(false);
                await Command(session, "pose", ct, ("name", "static"), ("direction", "2")).ConfigureAwait(false);
                long warmupAfter, warmupGeneration;
                lock (_events) { warmupAfter = _sequence; warmupGeneration = _generation; }
                _phase = "warmup-await-native-body-anchors"; Stage(_phase);
                while (true)
                {
                    lock (_events)
                    {
                        if (_nativeError is not null) throw new InvalidDataException(_nativeError);
                        if (_capture is { } baseline && baseline.Sequence > warmupAfter &&
                            BodyCaptureMatches(baseline.Fields, _body.RelativePath, warmupGeneration) && AlphaCount(baseline.Frame) >= 100) break;
                    }
                    await Task.Delay(160, ct).ConfigureAwait(false);
                    await Command(session, "capture", ct).ConfigureAwait(false);
                }
                Stage("warmup-native-body-and-anchors-ready");
                _initialized = true;
            }
            // A newly attached body pose must execute its own first-frame GAC
            // callbacks before it can be frozen. Each card loads while playing.
            _phase = "card-unpause";
            await Command(session, "play", ct, ("play", "1")).ConfigureAwait(false);
            for (int i = 1; i <= 3; i++)
            {
                _phase = "clear-slot-" + i;
                await Command(session, "accessory", ct, ("slot", i.ToString(CultureInfo.InvariantCulture)), ("gfx", "")).ConfigureAwait(false);
                session.SetDraft(i, []); // Release obsolete draft RAM; no file is created or loaded.
            }
            string url = session.SetDraft(slot, draft);
            lock (_events) { _expectedSlot = slot; _expectedUrl = url; }
            _phase = "load-draft";
            await Command(session, "draft", ct, ("slot", slot.ToString(CultureInfo.InvariantCulture)), ("url", url)).ConfigureAwait(false);
            long after, generation;
            lock (_events) { after = _sequence; generation = _generation; }
            Capture? selected = null;
            bool Ready()
            {
                var capture = _capture;
                if (capture is null || capture.Sequence <= after || !CaptureMatches(capture.Fields, _body.RelativePath, slot, url, generation)) return false;
                if (AlphaCount(capture.Frame) < 100) return false;
                selected = capture; return true;
            }
            // Automatic captures can arrive before the command ACK; subsequent ones are
            // also requested while paused, retaining the original native busy contract.
            async Task AwaitFrame()
            {
                while (true)
                {
                    lock (_events) { if (_nativeError is not null) throw new InvalidDataException(_nativeError); if (Ready()) return; }
                    await Task.Delay(160, ct).ConfigureAwait(false);
                    await Command(session, "capture", ct).ConfigureAwait(false);
                }
            }
            _phase = "await-draft-unpaused"; Stage(_phase);
            await AwaitFrame().ConfigureAwait(false);
            _phase = "pause-loaded-draft";
            await Command(session, "play", ct, ("play", "0")).ConfigureAwait(false);
            lock (_events) after = _sequence;
            selected = null; _phase = "paused-ready"; Stage(_phase); await AwaitFrame().ConfigureAwait(false);
            // The loader must exist before applying its local transform. Explicit
            // identity also removes the previous card's saved adjustment.
            _phase = "apply-local-transform";
            await Command(session, "transform", ct, ("slot", slot.ToString(CultureInfo.InvariantCulture)),
                ("x", transform[0].ToString("R", CultureInfo.InvariantCulture)), ("y", transform[1].ToString("R", CultureInfo.InvariantCulture)),
                ("scaleX", transform[2].ToString("R", CultureInfo.InvariantCulture)), ("scaleY", transform[3].ToString("R", CultureInfo.InvariantCulture)),
                ("rotation", transform[4].ToString("R", CultureInfo.InvariantCulture))).ConfigureAwait(false);
            lock (_events) after = _sequence;
            selected = null; _phase = "await-transformed-frame"; Stage(_phase); await AwaitFrame().ConfigureAwait(false);
            byte[] stablePixels = selected!.Frame.Bgra;
            lock (_events) after = _sequence;
            selected = null; _phase = "verify-paused-stability"; Stage(_phase); await AwaitFrame().ConfigureAwait(false);
            if (!stablePixels.AsSpan().SequenceEqual(selected!.Frame.Bgra)) throw new InvalidDataException("Paused native raster changed.");
            Stage("paused-native-frames-identical");
            Stage("crop-native-frame");
            byte[] png = CropPng(selected!.Frame, size);
            ct.ThrowIfCancellationRequested();
            lock (_cacheGate)
            {
                token.ThrowIfCancellationRequested();
                while (_cache.Count >= 256 || _cacheBytes + png.LongLength > 16 * 1024 * 1024)
                { var last = _cache.Last!; _cacheBytes -= last.Value.Png.LongLength; _cache.RemoveLast(); }
                _cache.AddFirst((key, png)); _cacheBytes += png.LongLength;
            }
            LastDiagnostic = "native-equipped; original timeline/body; alpha crop only in catalogue PNG";
            Stage("complete");
            return new(png.ToArray(), LastDiagnostic, asset.Identity.BankSha256, "staticF", 0);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { ResetSession(); throw; }
        catch (OperationCanceledException) { ResetSession(); return Fail("native-preview-timeout"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { ResetSession(); return Fail("native-preview-unavailable: " + ex.GetType().Name + ": " + ex.Message); }
    }

    private async Task<(string, byte[])> ReadAsset(WearableAsset asset, CancellationToken ct)
    {
        bool imported = !string.IsNullOrWhiteSpace(asset.Identity.SourceFilePath);
        if (imported && (!Path.IsPathFullyQualified(asset.Identity.SourceFilePath!) || (Uri.TryCreate(asset.Identity.SourceFilePath, UriKind.Absolute, out var uri) && !uri.IsFile))) throw new IOException("Invalid explicit source path.");
        string path = Path.GetFullPath(imported ? asset.Identity.SourceFilePath! : Path.Combine(_root, asset.Identity.BankRelativePath));
        WearableAssetCatalog.ValidateReadPath(imported ? Path.GetDirectoryName(path)! : _root, path);
        if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new IOException("Source exceeds 32 MiB thumbnail budget.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        var bytes = new byte[checked((int)stream.Length)]; await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (!StringComparer.OrdinalIgnoreCase.Equals(WearableSwfDocument.Hash(bytes), asset.Identity.BankSha256)) throw new IOException("Source changed: rescan catalogue.");
        return (path, bytes);
    }

    private NativeWearablePreviewSession EnsureSession(CancellationToken ct)
    {
        lock (_lifecycle)
        {
            ct.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is not null) return _session;
            lock (_events) { _runtimeReady = false; _bodyReady = false; _nativeError = null; _capture = null; _frame = null; _generation = 0; }
            var session = new NativeWearablePreviewSession(_root, _player);
            session.FrameReceived += frame => { lock (_events) _frame = frame; };
            session.EventReceived += (kind, fields) =>
            {
                lock (_events)
                {
                    if (!ReferenceEquals(_session, session)) return;
                    _sequence++;
                    _eventCounts[kind] = _eventCounts.GetValueOrDefault(kind) + 1;
                    if (kind == "runtimeReady") _runtimeReady = true;
                    if (kind == "bodyReady") _bodyReady = true;
                    if (kind == "pose" && long.TryParse(fields.GetValueOrDefault("generation"), out long gen)) _generation = gen;
                    if (kind is "error" or "bodyError" or "draftError" or "missingPose")
                    { _nativeError = kind; _command?.Completion.TrySetException(new InvalidDataException(kind)); }
                    if (kind == "capture" && _frame is not null) _capture = new(_sequence, _frame, new Dictionary<string, string>(fields));
                    if (kind == "command" && _command is { } pending && pending.Action == fields.GetValueOrDefault("action"))
                        pending.Completion.TrySetResult(fields.GetValueOrDefault("ok") == "true");
                }
            };
            _session = session;
            try { Stage("start-private-projector"); session.PinBody(_body!); session.StartAsync().GetAwaiter().GetResult(); LastOwnedProjectorId = session.OwnedProjectorId; Stage("private-projector-started"); return session; }
            catch { _session = null; session.Dispose(); throw; }
        }
    }
    private async Task<bool> Command(NativeWearablePreviewSession session, string action, CancellationToken ct, params (string Key, string Value)[] fields)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Stage(_phase + "/await-command-" + action);
        lock (_events) _command = (action, tcs);
        try
        {
            var command = fields.ToDictionary(p => p.Key, p => p.Value); command["action"] = action; session.SendCommand(command);
            bool accepted = await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
            Stage(_phase + "/command-" + action + "-" + accepted);
            if (!accepted && action != "capture") throw new InvalidDataException("Native command rejected: " + action);
            return accepted;
        }
        finally { lock (_events) _command = null; }
    }
    private async Task Wait(Func<bool> condition, CancellationToken ct)
    {
        while (true) { lock (_events) { if (_nativeError is not null) throw new InvalidDataException(_nativeError); if (condition()) return; } await Task.Delay(20, ct).ConfigureAwait(false); }
    }
    internal static bool CaptureMatches(IReadOnlyDictionary<string, string> fields, string body, int slot, string url, long generation)
    {
        string prefix = "anchor" + slot + "_";
        if (fields.GetValueOrDefault("body") != body || fields.GetValueOrDefault("animation") != "static" || fields.GetValueOrDefault("direction") != "2" ||
            !long.TryParse(fields.GetValueOrDefault("generation"), out long gen) || gen < generation || fields.GetValueOrDefault(prefix + "draftUrl") != url || fields.GetValueOrDefault(prefix + "loaded") is not ("true" or "1")) return false;
        if (string.IsNullOrWhiteSpace(fields.GetValueOrDefault(prefix + "sourcePath"))) return false;
        foreach (string axis in new[] { "artWidth", "artHeight" })
            if (!double.TryParse(fields.GetValueOrDefault(prefix + axis), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value) || value <= 0) return false;
        for (int i = 1; i <= 3; i++) if (i != slot && !string.IsNullOrEmpty(fields.GetValueOrDefault("anchor" + i + "_draftUrl")) && fields.GetValueOrDefault("anchor" + i + "_draftUrl") != "undefined") return false;
        return fields.GetValueOrDefault("rootTx") == "256" && fields.GetValueOrDefault("rootTy") == "360" && fields.GetValueOrDefault("rootA") == "5" && fields.GetValueOrDefault("rootD") == "5";
    }
    internal static bool BodyCaptureMatches(IReadOnlyDictionary<string, string> fields, string body, long generation)
    {
        if (fields.GetValueOrDefault("body") != body || fields.GetValueOrDefault("animation") != "static" || fields.GetValueOrDefault("direction") != "2" ||
            !long.TryParse(fields.GetValueOrDefault("generation"), out long gen) || gen < generation ||
            fields.GetValueOrDefault("rootTx") != "256" || fields.GetValueOrDefault("rootTy") != "360" || fields.GetValueOrDefault("rootA") != "5" || fields.GetValueOrDefault("rootD") != "5") return false;
        return Enumerable.Range(1, 3).All(i => fields.GetValueOrDefault("anchor" + i + "_sourcePath") is { Length: > 0 } path && path != "undefined");
    }
    private static int AlphaCount(WearablePreviewFrame frame) { int n = 0; for (int i = 3; i < frame.Bgra.Length; i += 4) if (frame.Bgra[i] != 0) n++; return n; }
    internal static byte[] CropPng(WearablePreviewFrame frame, int size)
    {
        if (size is not (96 or 128) || frame.Bgra.Length != checked(frame.Width * frame.Height * 4)) throw new InvalidDataException("Invalid thumbnail frame.");
        int left = frame.Width, top = frame.Height, right = -1, bottom = -1;
        for (int y = 0; y < frame.Height; y++) for (int x = 0; x < frame.Width; x++) if (frame.Bgra[(y * frame.Width + x) * 4 + 3] != 0) { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
        if (right < left) throw new InvalidDataException("Empty native thumbnail.");
        if (left == 0 || top == 0 || right == frame.Width - 1 || bottom == frame.Height - 1) throw new InvalidDataException("Native thumbnail touches viewport edge: clipping cannot be excluded.");
        using var source = new SKBitmap(new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        Marshal.Copy(frame.Bgra, 0, source.GetPixels(), frame.Bgra.Length);
        using var target = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(target); canvas.Clear(SKColors.Transparent);
        float scale = Math.Min((size - 12f) / (right - left + 1), (size - 12f) / (bottom - top + 1));
        float w = (right - left + 1) * scale, h = (bottom - top + 1) * scale;
        using var sourceImage = SKImage.FromBitmap(source);
        canvas.DrawImage(sourceImage, new SKRect(left, top, right + 1, bottom + 1), new SKRect((size - w) / 2, (size - h) / 2, (size + w) / 2, (size + h) / 2), new SKSamplingOptions(SKFilterMode.Linear));
        using var image = SKImage.FromBitmap(target); using var png = image.Encode(SKEncodedImageFormat.Png, 100); return png.ToArray();
    }
    private void ResetSession()
    {
        lock (_lifecycle) { _session?.Dispose(); _session = null; _initialized = false; }
    }
    public void Stop()
    {
        lock (_lifecycle) { var old = _life; _life = new(); old.Cancel(); old.Dispose(); _session?.Dispose(); _session = null; _initialized = false; }
    }
    public void Dispose()
    {
        lock (_lifecycle) { if (_disposed) return; _disposed = true; Stop(); lock (_cacheGate) { _cache.Clear(); _cacheBytes = 0; } }
    }

    internal static double[] ResolveTransform(WearableBody body, WearableAnchorRule? rule)
    {
        if (rule is null) return [0, 0, 100, 100, 0];
        if (rule.BodyGfx != body.BodyGfx || !StringComparer.OrdinalIgnoreCase.Equals(rule.BodySha256, body.Sha256) || rule.Animation is not ("*" or "static") || rule.Direction is not ("*" or "2"))
            throw new InvalidDataException("Saved anchor rule does not match the current body and pose.");
        var m = rule.AdjustmentMatrix;
        if (m is not { Length: 6 } || m.Any(v => !double.IsFinite(v))) throw new InvalidDataException("Invalid anchor matrix.");
        double sx = Math.Sqrt(m[0] * m[0] + m[1] * m[1]);
        double sy = (m[0] * m[3] - m[1] * m[2]) / sx;
        if (!double.IsFinite(sx) || !double.IsFinite(sy) || sx <= 0 || sy <= 0 || sx > 16 || sy > 16 || Math.Abs(m[0] * m[2] + m[1] * m[3]) > 1e-7)
            throw new InvalidDataException("Anchor requires unsupported skew or reflection.");
        return [m[4], m[5], sx * 100, sy * 100, Math.Atan2(m[1], m[0]) * 180 / Math.PI];
    }
}
