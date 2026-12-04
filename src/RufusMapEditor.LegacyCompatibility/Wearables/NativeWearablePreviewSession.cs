using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using RufusMapEditor.LegacyCompatibility.Swf.Hd;
using RufusMapEditor.LegacyCompatibility.VisualLibrary.SwfSprite;

namespace RufusMapEditor.LegacyCompatibility.Wearables;

public sealed record WearablePreviewFrame(int Width, int Height, byte[] Bgra);

/// <summary>Read-only native preview. Its projector lives on a private Windows desktop, never on the user's desktop.</summary>
public sealed class NativeWearablePreviewSession : IDisposable
{
    private readonly string root, player, token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly HttpListener listener = new();
    private readonly CancellationTokenSource cancel = new();
    private readonly List<IReadOnlyDictionary<string, string>> commands = [];
    private readonly object commandGate = new();
    private readonly ConcurrentDictionary<int, byte[]> drafts = new();
    private readonly ConcurrentDictionary<string, byte[]> pinnedAssets = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim signal = new(0);
    private IntPtr desktop, process, thread;
    private string origin = "";
    private byte[] boot = [];
    private long revision;
    private int disposed;
    private readonly EventHandler exitHandler;
    /// <summary>Only this session's projector; retained after disposal for lifecycle diagnostics.</summary>
    public int OwnedProjectorId { get; private set; }
    public event Action<WearablePreviewFrame>? FrameReceived;
    public event Action<string, IReadOnlyDictionary<string, string>>? EventReceived;
    public NativeWearablePreviewSession(string clipsRoot, string playerExe)
    {
        root = Path.GetFullPath(clipsRoot); player = Path.GetFullPath(playerExe);
        exitHandler = (_, _) => Dispose();
        AppDomain.CurrentDomain.ProcessExit += exitHandler;
    }

    public Task StartAsync()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (origin.Length != 0) throw new InvalidOperationException("La vista previa ya está iniciada.");
        if (!File.Exists(player)) throw new FileNotFoundException("Selecciona Flash Player de CS6.", player);
        RejectLinks(root);
        string loaderPath = Path.Combine(Directory.GetParent(root)!.FullName, "loader.swf");
        RejectLinks(loaderPath);
        var loader = File.ReadAllBytes(loaderPath);
        boot = BuildBootstrap(loader);
        using (var port = new TcpListener(IPAddress.Loopback, 0))
        { port.Start(); origin = "http://127.0.0.1:" + ((IPEndPoint)port.LocalEndpoint).Port; }
        listener.Prefixes.Add(origin + "/"); listener.Start();
        _ = Serve();
        string name = "RufusWearable_" + Guid.NewGuid().ToString("N");
        desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01FF, IntPtr.Zero);
        if (desktop == IntPtr.Zero) { Dispose(); throw new System.ComponentModel.Win32Exception(); }
        var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), lpDesktop = name };
        var line = new StringBuilder('"' + player + "\" \"" + origin + "/boot.swf?token=" + token + '"');
        if (!CreateProcess(player, line, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, Path.GetDirectoryName(player), ref startup, out var info))
        { int error = Marshal.GetLastWin32Error(); Dispose(); throw new System.ComponentModel.Win32Exception(error); }
        process = info.hProcess; thread = info.hThread; OwnedProjectorId = checked((int)info.dwProcessId);
        return Task.CompletedTask;
    }

    public void SendCommand(IReadOnlyDictionary<string, string> command)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        var copy = new Dictionary<string, string>(command);
        lock (commandGate)
        {
            string action = copy.GetValueOrDefault("action", "");
            // Mouse movement may arrive much faster than native frames. Keep the
            // latest edit within this pose, without crossing a body/draft/pose load.
            if (action is "transform" or "capture" or "view" or "colors" or "play")
                for (int i = commands.Count - 1; i >= 0; i--)
                {
                    string previous = commands[i].GetValueOrDefault("action", "");
                    if (previous is "body" or "draft" or "pose") break;
                    if (previous == action && commands[i].GetValueOrDefault("slot", "") == copy.GetValueOrDefault("slot", ""))
                    { commands[i] = copy; return; }
                }
            if (commands.Count >= 128) throw new InvalidOperationException("La vista previa está ocupada.");
            commands.Add(copy); signal.Release();
        }
    }
    private Dictionary<string,string> NextCommand()
    {
        lock (commandGate)
        {
            if (commands.Count == 0) return new() { ["action"] = "none" };
            var result = new Dictionary<string,string>(commands[0]); commands.RemoveAt(0); return result;
        }
    }
    public string SetDraft(int slot, byte[] rawSwf)
    {
        if (slot is < 1 or > 3 || rawSwf.Length > 64 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(slot));
        drafts[slot] = rawSwf.ToArray();
        return "draft/" + slot + ".swf?token=" + token + "&sha=" + Convert.ToHexString(SHA256.HashData(rawSwf));
    }
    /// <summary>Pin the actual body bytes against the catalogue identity for this preview only.</summary>
    public void PinBody(WearableBody body)
    {
        byte[] bytes = File.ReadAllBytes(ResolveAsset(root, body.RelativePath));
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), body.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("El personaje ha cambiado. Recarga el catálogo antes de continuar.");
        pinnedAssets.Clear(); pinnedAssets[body.RelativePath] = bytes;
    }

    private async Task Serve()
    {
        while (!cancel.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().WaitAsync(cancel.Token); }
            catch (Exception) when (cancel.IsCancellationRequested) { return; }
            _ = Handle(context);
        }
    }
    private async Task Handle(HttpListenerContext c)
    {
        try
        {
            if (c.Request.RemoteEndPoint is null || !IPAddress.IsLoopback(c.Request.RemoteEndPoint.Address)) { c.Response.StatusCode = 403; return; }
            string path = c.Request.Url!.AbsolutePath;
            bool control = path is "/boot.swf" or "/poll" or "/event" || path.StartsWith("/draft/", StringComparison.Ordinal);
            if (control && !string.Equals(c.Request.QueryString["token"], token, StringComparison.Ordinal)) { c.Response.StatusCode = 403; return; }
            if (path == "/boot.swf") { await Write(c, boot, "application/x-shockwave-flash"); return; }
            if (path == "/poll" && c.Request.HttpMethod == "GET")
            {
                await signal.WaitAsync(TimeSpan.FromMilliseconds(400), cancel.Token);
                var values = NextCommand();
                values["keyrev"] = Interlocked.Increment(ref revision).ToString(CultureInfo.InvariantCulture);
                await Write(c, Encoding.UTF8.GetBytes(Encode(values)), "application/x-www-form-urlencoded"); return;
            }
            if (path == "/event" && c.Request.HttpMethod == "POST")
            {
                if (c.Request.ContentLength64 > 8 * 1024 * 1024) throw new InvalidDataException("Respuesta demasiado grande.");
                using var input = new MemoryStream();
                byte[] buffer = new byte[8192]; int read;
                while ((read = await c.Request.InputStream.ReadAsync(buffer, cancel.Token)) != 0)
                {
                    if (input.Length + read > 8 * 1024 * 1024) throw new InvalidDataException("Respuesta demasiado grande.");
                    input.Write(buffer, 0, read);
                }
                string body = Encoding.UTF8.GetString(input.GetBuffer(), 0, checked((int)input.Length));
                var values = Parse(body); string kind = values.GetValueOrDefault("kind", "");
                var payload = Parse(values.GetValueOrDefault("payload", ""));
                foreach (var field in values) if (field.Key.StartsWith("anchor", StringComparison.Ordinal)) payload[field.Key] = field.Value;
                if (kind == "capture")
                {
                    var frame = DecodeFrame(int.Parse(values["width"], CultureInfo.InvariantCulture), int.Parse(values["height"], CultureInfo.InvariantCulture), values["argbRle"]);
                    FrameReceived?.Invoke(frame);
                }
                EventReceived?.Invoke(kind, payload);
                await Write(c, Encoding.ASCII.GetBytes("ack=1"), "application/x-www-form-urlencoded"); return;
            }
            if (c.Request.HttpMethod != "GET") { c.Response.StatusCode = 405; return; }
            if (path.StartsWith("/draft/", StringComparison.Ordinal))
            {
                if (!int.TryParse(Path.GetFileNameWithoutExtension(path), out int slot) || !drafts.TryGetValue(slot, out var draft)) { c.Response.StatusCode = 404; return; }
                if (!string.Equals(c.Request.QueryString["sha"], Convert.ToHexString(SHA256.HashData(draft)), StringComparison.Ordinal)) { c.Response.StatusCode = 409; return; }
                await Write(c, draft, "application/x-shockwave-flash"); return;
            }
            string relative = Uri.UnescapeDataString(path).TrimStart('/');
            if (relative.StartsWith("clips/", StringComparison.OrdinalIgnoreCase)) relative = relative[6..];
            if (pinnedAssets.TryGetValue(relative, out var pinned)) { await Write(c, pinned, "application/x-shockwave-flash"); return; }
            string asset = ResolveAsset(root, relative);
            if (!File.Exists(asset)) { c.Response.StatusCode = 404; return; }
            await Write(c, await File.ReadAllBytesAsync(asset, cancel.Token), "application/octet-stream");
        }
        catch (Exception) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { try { c.Response.StatusCode = 400; EventReceived?.Invoke("error", new Dictionary<string,string> { ["message"] = ex.Message }); } catch { } }
        finally { try { c.Response.Close(); } catch { } }
    }
    internal static string ResolveAsset(string root, string relative)
    {
        if (relative.Contains('\\') || relative.Contains(':') || relative.Split('/').Any(p => p is ".." or "." or "")) throw new InvalidDataException("Ruta no permitida.");
        if (Path.GetExtension(relative).ToLowerInvariant() is not (".swf" or ".png" or ".xml")) throw new InvalidDataException("Tipo no permitido.");
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string result = Path.GetFullPath(Path.Combine(fullRoot, relative));
        if (!result.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Fuera de clips.");
        RejectLinks(result);
        return result;
    }
    private static void RejectLinks(string path)
    {
        for (string? p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Enlace no permitido.");
    }
    private static async Task Write(HttpListenerContext c, byte[] data, string type)
    { c.Response.ContentType = type; c.Response.ContentLength64 = data.Length; c.Response.Headers["Cache-Control"] = "no-store"; await c.Response.OutputStream.WriteAsync(data); }
    internal static Dictionary<string,string> Parse(string text)
    {
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (string pair in text.Split('&')) { var kv = pair.Split('=', 2); if (kv.Length == 2) result[WebUtility.UrlDecode(kv[0])] = WebUtility.UrlDecode(kv[1]); }
        return result;
    }
    private static string Encode(IReadOnlyDictionary<string,string> fields) => string.Join("&", fields.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
    internal static WearablePreviewFrame DecodeFrame(int width, int height, string rle)
    {
        if (width < 1 || height < 1 || width > 1024 || height > 1024) throw new InvalidDataException("Tamaño de imagen inválido.");
        byte[] data = new byte[checked(width * height * 4)]; int cursor = 0;
        foreach (string run in rle.Split(','))
        {
            var pair = run.Split(':'); if (pair.Length != 2) throw new InvalidDataException("Píxeles inválidos.");
            int count = 0;
            foreach (char ch in pair[0]) { int n = ch is >= '0' and <= '9' ? ch - '0' : ch is >= 'a' and <= 'z' ? ch - 'a' + 10 : -1; if (n < 0) throw new InvalidDataException(); count = checked(count * 36 + n); }
            if (count <= 0 || count > (data.Length - cursor) / 4) throw new InvalidDataException("Número de píxeles inválido.");
            uint pixel = uint.Parse(pair[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            for (int i = 0; i < count; i++) { data[cursor++] = (byte)pixel; data[cursor++] = (byte)(pixel >> 8); data[cursor++] = (byte)(pixel >> 16); data[cursor++] = (byte)(pixel >> 24); }
        }
        if (cursor != data.Length) throw new InvalidDataException("Imagen incompleta.");
        return new(width,height,data);
    }
    internal static byte[] BuildBootstrap(byte[] loader)
    {
        byte[] body = SwfStream.Decompress(loader);
        var candidates = SwfStream.EnumerateTags(body, SwfStream.SkipMovieHeader(body), body.Length).Where(t => t.Code == 59 && t.Data.Length > 2)
            .Where(t => new[] { "getSpriteData", "applyAccessory", "garbageCollector" }.All(s => t.Data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(s)) >= 0)).ToArray();
        if (candidates.Length != 1) throw new InvalidDataException("No se ha encontrado una única clase GAC nativa.");
        using var actionStream = typeof(NativeWearablePreviewSession).Assembly.GetManifestResourceStream("NativeWearablePreview.action") ?? throw new InvalidDataException("Motor de vista previa ausente.");
        using var action = new MemoryStream(); actionStream.CopyTo(action);
        var header = new SwfBitWriter(); header.WriteRect(0,10240,0,9600); header.WriteUi16(25*256); header.WriteUi16(1);
        using var movie = new MemoryStream(); movie.Write(header.ToArray());
        SwfHdTagWriter.WriteTag(movie,12,candidates[0].Data[2..]); SwfHdTagWriter.WriteTag(movie,12,action.ToArray()); SwfHdTagWriter.WriteTag(movie,1,[]); SwfHdTagWriter.WriteTag(movie,0,[]);
        using var file = new MemoryStream(); file.Write([(byte)'F',(byte)'W',(byte)'S',8]); file.Write(BitConverter.GetBytes(checked((uint)movie.Length+8))); file.Write(movie.ToArray()); return file.ToArray();
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed,1) != 0) return;
        AppDomain.CurrentDomain.ProcessExit -= exitHandler;
        cancel.Cancel(); listener.Close();
        if (process != IntPtr.Zero) { if (WaitForSingleObject(process,0) == 258) TerminateProcess(process,0); WaitForSingleObject(process,2000); CloseHandle(process); process=IntPtr.Zero; }
        if (thread != IntPtr.Zero) { CloseHandle(thread); thread=IntPtr.Zero; }
        if (desktop != IntPtr.Zero) { CloseDesktop(desktop); desktop=IntPtr.Zero; }
        drafts.Clear(); pinnedAssets.Clear();
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct StartupInfo { public int cb; public string? lpReserved, lpDesktop, lpTitle; public int dwX,dwY,dwXSize,dwYSize,dwXCountChars,dwYCountChars,dwFillAttribute,dwFlags; public short wShowWindow,cbReserved2; public IntPtr lpReserved2,hStdInput,hStdOutput,hStdError; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public IntPtr hProcess,hThread; public uint dwProcessId,dwThreadId; }
    [DllImport("user32.dll",EntryPoint="CreateDesktopW",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr attributes);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool CloseDesktop(IntPtr handle);
    [DllImport("kernel32.dll",EntryPoint="CreateProcessW",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool CreateProcess(string application,StringBuilder command,IntPtr processAttributes,IntPtr threadAttributes,bool inherit,uint flags,IntPtr environment,string? directory,ref StartupInfo startup,out ProcessInformation info);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr handle,uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
