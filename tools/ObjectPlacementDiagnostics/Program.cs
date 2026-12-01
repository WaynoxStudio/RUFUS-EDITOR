using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RufusMapEditor.Admin.Views;
using RufusMapEditor.Domain.Gfx;
using RufusMapEditor.LegacyCompatibility.Gfx;

// Isolated STA: never creates/shows a Window, never opens the installed Library.
internal static class Program
{
    private static readonly List<string> Checks = new();
    [STAThread]
    static int Main()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var task = Run();
        task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        try { task.GetAwaiter().GetResult(); Console.WriteLine(JsonSerializer.Serialize(new { passed = true, checks = Checks, shownWindows = 0, realLibraryWrites = 0 })); return 0; }
        catch (Exception e) { Console.WriteLine(JsonSerializer.Serialize(new { passed = false, checks = Checks, error = e.ToString() })); return 1; }
    }
    static void Check(bool value, string name) { if (!value) throw new Exception(name); Checks.Add(name); }
    static object? Field(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    static void Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    static async Task Until(Func<bool> condition)
    {
        var stop = DateTime.UtcNow.AddSeconds(15);
        while (!condition()) { if (DateTime.UtcNow > stop) throw new TimeoutException("Native WPF completion"); await Task.Delay(10); }
    }
    static BitmapImage? Bitmap(ObjectPlacementView view) => (BitmapImage?)Field(view, "_bitmap");
    static int? SourceId(ObjectPlacementView view) => ((GfxResource?)Field(view, "_source"))?.Id;
    static async Task Select(ObjectPlacementView view, ComboBox objects, int id)
    {
        objects.SelectedItem = id;
        await Until(() => SourceId(view) == id && Bitmap(view) is not null);
    }
    static void Png(string path, int color)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pixels = new byte[512 * 256 * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = (byte)color; pixels[i + 1] = (byte)(color * 3); pixels[i + 2] = 180; pixels[i + 3] = 255; }
        var image = BitmapSource.Create(512, 256, 96, 96, PixelFormats.Bgra32, null, pixels, 512 * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path); encoder.Save(file);
    }
    static void Fixture(string root, int color)
    {
        foreach (var category in new[] { "backgrounds", "grounds" }) Png(Path.Combine(root, "Images", category, "1.png"), color);
        foreach (var id in new[] { 10 }.Concat(Enumerable.Range(100, 12))) Png(Path.Combine(root, "Images", "objects", "test", id + ".png"), color + id);
        Directory.CreateDirectory(Path.Combine(root, "XML"));
        var xml = "<Positions>" + string.Concat(new[] { 1, 10 }.Concat(Enumerable.Range(100, 12)).Select(id => $"<Pos><ID>{id}</ID><X>20</X><Y>30</Y></Pos>")) + "</Positions>";
        File.WriteAllText(Path.Combine(root, "XML", "grounds.xml"), xml);
        File.WriteAllText(Path.Combine(root, "XML", "objects.xml"), xml);
    }
    static Dictionary<string, string> Fingerprint(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(p => Path.GetRelativePath(root, p), p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
    static async Task Run()
    {
        var temporary = Path.Combine(Path.GetTempPath(), "rufus-objects-diagnostic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            var rootA = Path.Combine(temporary, "A"); var rootB = Path.Combine(temporary, "B");
            Fixture(rootA, 1); Fixture(rootB, 40);
            var original = Fingerprint(rootA);
            var currentRoot = rootA;
            var view = new ObjectPlacementView(() => currentRoot, () => Task.CompletedTask);
            view.Measure(new Size(900, 650)); view.Arrange(new Rect(0, 0, 900, 650));
            var objects = (ComboBox)view.FindName("Objects");
            var search = (TextBox)view.FindName("SearchId");
            Call(view, "LoadCatalog", view, new RoutedEventArgs());
            Call(view, "LoadCatalog", view, new RoutedEventArgs());
            await Until(() => objects.Items.Count == 13 && objects.IsEnabled);
            Check(true, "Existing callback constructor and repeated load complete");
            search.Text = "10";
            await Task.Delay(70);
            Check(objects.SelectedItem is null, "Search prefix does not decode before debounce");
            search.Text = "100";
            await Until(() => SourceId(view) == 100);
            var first = Bitmap(view)!;
            Check(first.IsFrozen && first.PixelWidth == 512 && first.PixelHeight == 256, "Async bitmap is frozen at full source resolution");
            await Select(view, objects, 101); await Select(view, objects, 100);
            Check(ReferenceEquals(first, Bitmap(view)), "Repeated source selection reuses decoded bitmap");
            var canvas = (Canvas)view.FindName("Preview");
            var visuals = canvas.Children.Cast<UIElement>().ToArray();
            var offset = (TextBox)view.FindName("OffsetX");
            for (var i = 0; i < 200; i++) offset.Text = i.ToString();
            Check(visuals.Length == canvas.Children.Count && visuals.SequenceEqual(canvas.Children.Cast<UIElement>()), "200 placement edits preserve every visual instance");
            Check(!((Image)canvas.Children[1]).RenderTransform.Value.IsIdentity, "Persistent image transform changes with placement");
            for (var id = 101; id <= 111; id++) await Select(view, objects, id);
            var recent = Bitmap(view);
            await Select(view, objects, 100);
            Check(!ReferenceEquals(first, Bitmap(view)), "Bounded cache evicts an old source after visiting more than eight");
            await Select(view, objects, 111);
            Check(ReferenceEquals(recent, Bitmap(view)), "Bounded cache retains a recent source");
            for (var i = 0; i < 30; i++) objects.SelectedItem = i % 2 == 0 ? 100 : 101;
            await Until(() => SourceId(view) == 101);
            await Task.Delay(150);
            Check(SourceId(view) == 101 && objects.SelectedItem is 101, "Rapid A/B requests cannot publish stale A after B");
            Check(original.OrderBy(p => p.Key).SequenceEqual(Fingerprint(rootA).OrderBy(p => p.Key)), "Search, preview and drag never modify fixture images or XML");
            var sourceA = Bitmap(view);
            currentRoot = rootB;
            Call(view, "LoadCatalog", view, new RoutedEventArgs());
            await Until(() => Equals(Field(view, "_root"), rootB) && objects.IsEnabled);
            await Select(view, objects, 101);
            Check(!ReferenceEquals(sourceA, Bitmap(view)) && ((GfxResource)Field(view, "_source")!).FilePath.StartsWith(rootB), "Same ID in a different root cannot reuse the previous root bitmap");
            currentRoot = rootA;
            Call(view, "LoadCatalog", view, new RoutedEventArgs());
            currentRoot = rootB;
            Call(view, "LoadCatalog", view, new RoutedEventArgs());
            await Until(() => SourceId(view) == 101 && objects.IsEnabled);
            await Task.Delay(150);
            Check(Equals(Field(view, "_root"), rootB) && SourceId(view) == 101
                && ((GfxResource)Field(view, "_source")!).FilePath.StartsWith(rootB),
                "Returning to the loaded root during another scan restores its preview and rejects stale catalog");
            objects.SelectedItem = 100;
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            await Task.Delay(150);
            Check(SourceId(view) is null, "Unloaded view never accepts a pending selection");
            // Resume selection through the real event; no game/session state exists.
            objects.SelectedItem = 101;
            await Until(() => SourceId(view) == 101);
            var source = ((GfxResource)Field(view, "_source")!).FilePath;
            var before = File.ReadAllBytes(source); var timestamp = File.GetLastWriteTimeUtc(source);
            before[^1] ^= 1; File.WriteAllBytes(source, before); File.SetLastWriteTimeUtc(source, timestamp);
            Call(view, "SaveObject", false);
            Check(((TextBlock)view.FindName("Status")).Text.Contains("cambió"), "Save rejects external byte edit even with size and timestamp restored");
            Check(!File.Exists(ObjectPlacementOverride.ProfilePath(rootB, 101)), "Rejected save creates no placement profile");
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        }
        finally { Directory.Delete(temporary, recursive: true); }
    }
}
