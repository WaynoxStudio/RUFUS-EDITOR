using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using RufusMapEditor.LegacyCompatibility.Wearables;
using SkiaSharp;

internal static class Program
{
    private sealed record Capture(long Index, WearablePreviewFrame Frame, IReadOnlyDictionary<string, string> Fields, int AlphaPixels);
    private sealed record SourceDraft(int Slot, string Name, ushort Id, byte[] Bytes, IReadOnlyList<string> Labels, string BankPath);
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(IntPtr handle);
    private static readonly ConcurrentQueue<(long Index, string Kind, IReadOnlyDictionary<string, string> Fields)> Events = new();
    private static readonly ConcurrentQueue<Capture> Captures = new();
    private static long sequence;
    private static WearablePreviewFrame? lastFrame;
    private static int emptyWarmupFrames;
    private static int CountAlpha(ReadOnlySpan<byte> bytes)
    {
        int count = 0;
        for (int i = 3; i < bytes.Length; i += 4) if (bytes[i] != 0) count++;
        return count;
    }
    private static readonly object frameGate = new();
    private static string Redact(string text)
    {
        text = Regex.Replace(text, @"https?://[^\s]+", "<local>", RegexOptions.IgnoreCase);
        return Regex.Replace(text, @"token=[^&\s]+", "token=<redacted>", RegexOptions.IgnoreCase);
    }
    private static string Hash(byte[] raw) => Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
    private static void Guard(string path)
    {
        for (string? p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked source is not allowed.");
    }
    private static async Task Wait(Func<bool> ready, CancellationToken token)
    { while (!ready()) await Task.Delay(25, token); }
    private static async Task<bool> Command(NativeWearablePreviewSession session, string action, CancellationToken token, params (string Key, string Value)[] fields)
    {
        long after = Volatile.Read(ref sequence);
        var command = fields.ToDictionary(p => p.Key, p => p.Value); command["action"] = action;
        session.SendCommand(command);
        await Wait(() => Events.Any(e => e.Index > after && e.Kind == "command" && e.Fields.GetValueOrDefault("action") == action), token);
        var ack = Events.First(e => e.Index > after && e.Kind == "command" && e.Fields.GetValueOrDefault("action") == action);
        bool accepted = ack.Fields.GetValueOrDefault("ok") == "true";
        if (!accepted && action != "capture") throw new InvalidDataException("Native command rejected: " + action);
        return accepted;
    }
    private static async Task RequestCapture(NativeWearablePreviewSession session, CancellationToken token)
    {
        // Busy/poseAge<100ms is a documented native non-error. Never accept an
        // absent raster; retry only the command, then require a matching frame.
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (await Command(session, "capture", token)) return;
            await Task.Delay(200, token);
        }
        throw new InvalidDataException("Native capture remained busy.");
    }
    private static Dictionary<string, object> Save(Capture capture, string output, string name)
    {
        var frame = capture.Frame;
        int alpha = 0;
        for (int i = 3; i < frame.Bgra.Length; i += 4) if (frame.Bgra[i] != 0) alpha++;

        byte[] rgba = new byte[frame.Bgra.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        { rgba[i] = frame.Bgra[i + 2]; rgba[i + 1] = frame.Bgra[i + 1]; rgba[i + 2] = frame.Bgra[i]; rgba[i + 3] = frame.Bgra[i + 3]; }
        using var bitmap = new SKBitmap(new SKImageInfo(frame.Width, frame.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        var png = encoded.ToArray(); var path = Path.Combine(output, name + ".png");
        using (var stream = new FileStream(path, FileMode.CreateNew)) stream.Write(png);
        return new() { ["name"] = name, ["path"] = path, ["pngSHA256"] = Hash(png), ["rgbaSHA256"] = Hash(rgba),
            ["alphaPixels"] = alpha, ["width"] = frame.Width, ["height"] = frame.Height,
            ["anchors"] = capture.Fields.Where(p => p.Key.StartsWith("anchor", StringComparison.Ordinal)
                && !p.Key.EndsWith("_draftUrl", StringComparison.Ordinal)).ToDictionary(p => p.Key, p => p.Value) };
    }
    private static void SaveChecked(Capture capture, string output, string name, List<Dictionary<string, object>> pictures)
    {
        var picture = Save(capture, output, name);
        pictures.Add(picture); // Preserve even an empty/failing native raster.
        if ((int)picture["alphaPixels"] < 100)
            throw new InvalidDataException("Native frame has fewer than 100 visible alpha pixels.");
    }
    private static async Task<int> Main(string[] args)
    {
        var options = new Dictionary<string, string>();
        bool run = args.Contains("--run-native", StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--run-native") continue;
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length) throw new ArgumentException("Expected --clips, --player and optional --output.");
            options.Add(args[i], args[++i]);
        }
        string clips = Path.GetFullPath(options["--clips"]), player = Path.GetFullPath(options["--player"]);
        string accessories = Path.Combine(clips, "sprites", "accessories"), bodyPath = Path.Combine(clips, "sprites", "10.swf");
        string loaderPath = Path.Combine(Directory.GetParent(clips)!.FullName, "loader.swf");
        foreach (var path in new[] { clips, accessories, bodyPath, loaderPath, player }) Guard(path);
        byte[] body = File.ReadAllBytes(bodyPath), loader = File.ReadAllBytes(loaderPath);
        var sourceBanks = new Dictionary<string, byte[]>();
        var drafts = new List<SourceDraft>();
        var pending = new HashSet<int> { 16, 17, 18 };
        foreach (string bankPath in Directory.EnumerateFiles(accessories, "*.swf", SearchOption.TopDirectoryOnly)
            .OrderBy(p => Path.GetFileName(p).Length).ThenBy(p => p, StringComparer.Ordinal))
        {
            Guard(bankPath);
            if (new FileInfo(bankPath).Length > WearableSwfDocument.MaxBytes) throw new InvalidDataException("Source bank exceeds reader limit.");
            byte[] raw = File.ReadAllBytes(bankPath); var doc = WearableSwfDocument.Read(raw);
            foreach (int type in pending.ToArray())
            {
                var selected = doc.Exports.Where(p => p.Key.StartsWith(type + "_", StringComparison.Ordinal))
                    .OrderBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault();
                if (selected.Key is null) continue;
                var draft = WearableDraftMovie.Build(raw, selected.Value);
                var draftDoc = WearableSwfDocument.Read(draft);
                if (!draftDoc.RootLabels.SequenceEqual(doc.SpriteLabels[selected.Value]))
                    throw new InvalidDataException("Draft source labels changed.");
                sourceBanks.TryAdd(bankPath, raw);
                drafts.Add(new SourceDraft(type == 16 ? 1 : type == 17 ? 2 : 3, selected.Key, selected.Value, draft, draftDoc.RootLabels, bankPath));
                pending.Remove(type);
            }
            if (pending.Count == 0) break;
        }
        if (pending.Count != 0) throw new InvalidDataException("Missing exact source exports for types: " + string.Join(",", pending));
        drafts.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        var report = new Dictionary<string, object> { ["prepared"] = true, ["nativeStarted"] = false,
            ["sourceBodySHA256"] = Hash(body), ["sourceLoaderSHA256"] = Hash(loader),
            ["drafts"] = drafts.Select(d => new { slot = d.Slot, export = d.Name, characterId = d.Id,
                sourceBank = Path.GetRelativePath(clips, d.BankPath).Replace('\\', '/'), sourceBankSHA256 = Hash(sourceBanks[d.BankPath]),
                sha256 = Hash(d.Bytes), labels = d.Labels }).ToArray(),
            ["nativeAssemblySHA256"] = Hash(File.ReadAllBytes(typeof(NativeWearablePreviewSession).Assembly.Location)),
            ["sourcePolicy"] = "Read-only exact clips sources; no client copies or changes; all three drafts only RAM" };
        using var engineResource = typeof(NativeWearablePreviewSession).Assembly.GetManifestResourceStream("NativeWearablePreview.action")
            ?? throw new InvalidDataException("No compiled native preview engine.");
        using var engineCopy = new MemoryStream(); engineResource.CopyTo(engineCopy);
        string embeddedEngineHash = Hash(engineCopy.ToArray());
        string? sourceEngine = null;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "tools", "WearablePreview", "assets", "NativeWearablePreview.action");
            if (File.Exists(candidate)) { sourceEngine = candidate; break; }
        }
        if (sourceEngine is null || Hash(File.ReadAllBytes(sourceEngine)) != embeddedEngineHash)
            throw new IOException("Embedded engine differs from current source; rebuild this smoke before native execution.");
        report["embeddedEngineSHA256"] = embeddedEngineHash;
        report["embeddedEngineMatchesCurrentSource"] = true;
        if (!run) { Console.WriteLine(JsonSerializer.Serialize(report)); return 0; }
        if (!options.TryGetValue("--output", out var destination)) throw new ArgumentException("Native run requires a NEW --output directory.");
        string output = Path.GetFullPath(destination);
        if (Directory.Exists(output)) throw new IOException("QA output already exists; preserve previous evidence.");
        Directory.CreateDirectory(output);
        var pictures = new List<Dictionary<string, object>>();
        var session = new NativeWearablePreviewSession(clips, player);
        Process? ownedPlayer = null;
        bool exited = false;
        int timeoutSeconds = options.TryGetValue("--timeout-seconds", out string? duration) ? int.Parse(duration, CultureInfo.InvariantCulture) : 90;
        if (timeoutSeconds is < 1 or > 90) throw new ArgumentOutOfRangeException("--timeout-seconds");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        string phase = "start";
        session.FrameReceived += frame => { lock (frameGate) lastFrame = frame; };
        session.EventReceived += (kind, fields) =>
        {
            long index = Interlocked.Increment(ref sequence);
            // Never persist URLs/query strings or session tokens.
            var safe = fields.Where(p => p.Key != "url" && p.Key != "token").ToDictionary(p => p.Key, p => p.Value);
            Events.Enqueue((index, kind, safe));
            if (kind == "capture") lock (frameGate) if (lastFrame is not null)
            {
                int alpha = CountAlpha(lastFrame.Bgra);
                if (alpha == 0) Interlocked.Increment(ref emptyWarmupFrames);
                Captures.Enqueue(new(index, lastFrame, safe, alpha));
                while (Captures.Count > 16) Captures.TryDequeue(out _);
            }
        };
        try
        {
            session.PinBody(new WearableBody(10, "sprites/10.swf", Hash(body), []));
            await session.StartAsync(); report["nativeStarted"] = true; phase = "runtimeReady";
            var handle = (IntPtr)typeof(NativeWearablePreviewSession).GetField("process", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
            int pid = checked((int)GetProcessId(handle));
            if (pid == 0) throw new InvalidOperationException("No owned private projector PID.");
            ownedPlayer = Process.GetProcessById(pid); report["ownedProjectorPID"] = pid;
            await Wait(() => Events.Any(e => e.Kind == "runtimeReady"), deadline.Token);
            phase = "view-command";
            await Command(session, "view", deadline.Token, ("x", "256"), ("y", "360"), ("zoom", "150"));
            phase = "body-command";
            await Command(session, "body", deadline.Token, ("body", "sprites/10.swf"));
            phase = "body-ready";
            await Wait(() => Events.Any(e => e.Kind == "bodyReady"), deadline.Token);
            phase = "pose-command";
            await Command(session, "pose", deadline.Token, ("name", "static"), ("direction", "2"));
            phase = "baseline-capture";
            long baselineAfter = Volatile.Read(ref sequence);
            long generation = long.Parse(Events.Last(e => e.Kind == "pose").Fields["generation"], CultureInfo.InvariantCulture);
            bool Current(Capture c, long after, long expected) => c.Index > after && c.AlphaPixels >= 100
                && c.Fields.GetValueOrDefault("body") == "sprites/10.swf"
                && c.Fields.GetValueOrDefault("animation") == "static" && c.Fields.GetValueOrDefault("direction") == "2"
                && long.TryParse(c.Fields.GetValueOrDefault("generation"), out long value) && value >= expected
                && c.Fields.GetValueOrDefault("rootTx") == "256" && c.Fields.GetValueOrDefault("rootTy") == "360"
                && c.Fields.GetValueOrDefault("rootA") == "1.5" && c.Fields.GetValueOrDefault("rootD") == "1.5";
            // The engine emits real automatic captures. A manual capture command
            // may legitimately return false while busy or before poseAge 100ms.
            await Wait(() => Captures.Any(c => Current(c, baselineAfter, generation)), deadline.Token);
            SaveChecked(Captures.First(c => Current(c, baselineAfter, generation)), output, "body10-static", pictures);
            var activeUrls = new Dictionary<int, string>();
            foreach (var draft in drafts)
            {
                phase = "draft-slot-" + draft.Slot;
                if (draft.Slot == 3)
                {
                    // Pause BEFORE the final MovieClipLoader.onLoadInit: this
                    // specifically exercises V5 stopping newly loaded pet trees.
                    await Command(session, "play", deadline.Token, ("play", "0"));
                    report["pausedBeforeFinalDraftLoader"] = true;
                }
                string url = session.SetDraft(draft.Slot, draft.Bytes);
                activeUrls[draft.Slot] = url;
                long draftAfter = Volatile.Read(ref sequence);
                await Command(session, "draft", deadline.Token, ("slot", draft.Slot.ToString(CultureInfo.InvariantCulture)), ("url", url));
                await Wait(() => Events.Any(e => e.Index > draftAfter && e.Kind == "draftReady"
                    && e.Fields.GetValueOrDefault("slot") == draft.Slot.ToString(CultureInfo.InvariantCulture)), deadline.Token);
                if (draft.Slot == 3)
                    await Wait(() => activeUrls.Keys.All(slot => Events.Any(e => e.Index > draftAfter && e.Kind == "draftReady"
                        && e.Fields.GetValueOrDefault("slot") == slot.ToString(CultureInfo.InvariantCulture))), deadline.Token);
                long captureAfter = Volatile.Read(ref sequence);
                generation = long.Parse(Events.Last(e => e.Kind == "pose").Fields["generation"], CultureInfo.InvariantCulture);
                bool Anchored(Capture c) => Current(c, captureAfter, generation) && activeUrls.All(pair =>
                    c.Fields.GetValueOrDefault("anchor" + pair.Key + "_draftUrl") == pair.Value
                    && c.Fields.GetValueOrDefault("anchor" + pair.Key + "_loaded") is "true" or "1"
                    && !string.IsNullOrWhiteSpace(c.Fields.GetValueOrDefault("anchor" + pair.Key + "_sourcePath"))
                    && double.TryParse(c.Fields.GetValueOrDefault("anchor" + pair.Key + "_artWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out double w) && double.IsFinite(w) && w > 0
                    && double.TryParse(c.Fields.GetValueOrDefault("anchor" + pair.Key + "_artHeight"), NumberStyles.Float, CultureInfo.InvariantCulture, out double h) && double.IsFinite(h) && h > 0);
                if (draft.Slot == 3) { await Task.Delay(200, deadline.Token); await RequestCapture(session, deadline.Token); }
                await Wait(() => Captures.Any(Anchored), deadline.Token);
                var captured = Captures.First(Anchored);
                SaveChecked(captured, output, "body10-draft-through-slot" + draft.Slot, pictures);
                if (draft.Slot == 3)
                {
                    await Task.Delay(350, deadline.Token);
                    captureAfter = Volatile.Read(ref sequence);
                    await RequestCapture(session, deadline.Token);
                    await Wait(() => Captures.Any(Anchored), deadline.Token);
                    var repeated = Captures.First(Anchored);
                    SaveChecked(repeated, output, "body10-paused-repeat", pictures);
                    bool identical = captured.Frame.Bgra.AsSpan().SequenceEqual(repeated.Frame.Bgra);
                    report["pausedDraftRasterIdentical"] = identical;
                    if (!identical) throw new InvalidDataException("Paused draft raster changed after final loader initialization.");
                }
            }
            if (Events.Any(e => e.Kind is "bodyError" or "draftError" or "missingPose" or "error")) throw new InvalidDataException("Native preview reported an error.");
            report["passed"] = true;
        }
        catch (Exception exception)
        {
            report["passed"] = false;
            report["errorType"] = exception.GetType().Name;
            report["errorText"] = Redact(exception.Message);
            report["failurePhase"] = phase;
            // Do not serialize exception URLs or control tokens.
        }
        finally
        {
            session.Dispose();
            if (ownedPlayer is not null) { exited = ownedPlayer.WaitForExit(3000); ownedPlayer.Dispose(); }
            report["ownedProjectorExited"] = exited;
            report["captures"] = pictures;
            report["events"] = Events.Select(e => new { index = e.Index, kind = e.Kind,
                fields = e.Fields.Where(p => p.Key != "argbRle").ToDictionary(p => p.Key,
                    p => p.Key.EndsWith("_draftUrl", StringComparison.Ordinal) ? "<private-draft-url>" : Redact(p.Value)) }).ToArray();
            report["decodedFrames"] = Captures.Select(c => new { index = c.Index, width = c.Frame.Width, height = c.Frame.Height,
                bgraSHA256 = Hash(c.Frame.Bgra), alphaPixels = c.AlphaPixels }).ToArray();
            report["emptyWarmupFramesObserved"] = Volatile.Read(ref emptyWarmupFrames);
            report["rawRleMetricsAvailableToConsumer"] = false;
            report["eventKinds"] = Events.GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Count());
            report["engineSourceStillExact"] = Hash(File.ReadAllBytes(sourceEngine)) == embeddedEngineHash;
            report["sourceBytesUnchanged"] = sourceBanks.All(p => Hash(p.Value) == Hash(File.ReadAllBytes(p.Key))) && Hash(body) == Hash(File.ReadAllBytes(bodyPath)) && Hash(loader) == Hash(File.ReadAllBytes(loaderPath));
            if (!exited || !(bool)report["sourceBytesUnchanged"] || !(bool)report["engineSourceStillExact"]) report["passed"] = false;
            using var stream = new FileStream(Path.Combine(output, "REPORT.json"), FileMode.CreateNew);
            JsonSerializer.Serialize(stream, report, new JsonSerializerOptions { WriteIndented = true });
        }
        Console.WriteLine(JsonSerializer.Serialize(report));
        return report.GetValueOrDefault("passed") is true ? 0 : 1;
    }
}
