using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using RufusMapEditor.Admin.Views;
using RufusMapEditor.LegacyCompatibility.Wearables;

internal static class WearableCatalogRender
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Set(object target, string field, object? value) => target.GetType().GetField(field, Private)!.SetValue(target, value);
    private static void Call(object target, string method, params object?[] args) => target.GetType().GetMethod(method, Private)!.Invoke(target, args);
    private static T Find<T>(WearableAnchorView view, string name) where T : FrameworkElement => (T)view.FindName(name);

    public static int Run(string clipsRoot, string actualNativeQaDir, string outputPng)
    {
        clipsRoot = Path.GetFullPath(clipsRoot);
        actualNativeQaDir = Path.GetFullPath(actualNativeQaDir);
        outputPng = Path.GetFullPath(outputPng);
        if (!Directory.Exists(Path.GetDirectoryName(outputPng))) throw new DirectoryNotFoundException("La carpeta de salida debe existir.");
        using var proof = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(actualNativeQaDir, "REPORT.json")));
        if (!proof.RootElement.GetProperty("passed").GetBoolean() || !proof.RootElement.GetProperty("ownProjectorExited").GetBoolean())
            throw new InvalidDataException("La galería nativa fuente no tiene una prueba terminada correctamente.");
        var bankByExport = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["16_1"] = "sprites/accessories/a1.swf", ["17_1"] = "sprites/accessories/a2.swf",
            ["18_1"] = "sprites/accessories/a3.swf", ["17_23271"] = "sprites/accessories/frigost_equipment_20261128.swf"
        };
        var assets = new List<WearableAsset>();
        var images = new Dictionary<string, BitmapImage>(StringComparer.Ordinal);
        foreach (var (export, relative) in bankByExport)
        {
            var row = proof.RootElement.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("export").GetString() == export);
            string source = Path.Combine(clipsRoot, relative);
            WearableAssetCatalog.ValidateReadPath(clipsRoot, source);
            var document = WearableSwfDocument.Read(File.ReadAllBytes(source));
            if (!document.Sha256.Equals(row.GetProperty("sourceSHA").GetString(), StringComparison.OrdinalIgnoreCase)
                || !document.Exports.TryGetValue(export, out ushort id) || id != row.GetProperty("characterId").GetInt32())
                throw new InvalidDataException("El banco actual difiere de la prueba nativa: " + export);
            string png = Path.Combine(actualNativeQaDir, export + ".png");
            if (!WearableSwfDocument.Hash(File.ReadAllBytes(png)).Equals(row.GetProperty("pngSHA").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("La miniatura difiere de la prueba nativa: " + export);
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.UriSource = new Uri(png); image.EndInit(); image.Freeze();
            if (image.PixelWidth != 128 || image.PixelHeight != 128) throw new InvalidDataException("Miniatura nativa de tamaño inesperado.");
            images.Add(export, image);
            assets.Add(new(new(relative, document.Sha256, export), id, document.SpriteLabels.GetValueOrDefault(id) ?? []));
        }
        string bodyPath = Path.Combine(clipsRoot, "sprites/10.swf");
        WearableAssetCatalog.ValidateReadPath(clipsRoot, bodyPath);
        var bodyDoc = WearableSwfDocument.Read(File.ReadAllBytes(bodyPath));
        var body = new WearableBody(10, "sprites/10.swf", bodyDoc.Sha256, bodyDoc.Exports.Keys.ToArray());
        WearableCatalogSnapshot catalog;
        using (var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            catalog = WearableNameCatalog.Enrich(new(assets, [body], []), clipsRoot, "", cancellation.Token);
        if (catalog.Assets.Any(a => a.NameSources.Count == 0)) throw new InvalidDataException("No se pudieron acreditar los nombres vigentes de las cuatro apariencias.");

        var app = new RufusMapEditor.Admin.App(); app.InitializeComponent(); app.StartupUri = new Uri("about:blank", UriKind.Absolute);
        if (app.Windows.Count != 0 || app.Resources.MergedDictionaries.Count < 3) throw new InvalidOperationException("Tema Admin no aislado.");
        var view = new WearableAnchorView(() => null) { Width = 1200, Height = 850 };
        Set(view, "_playerExe", null); // No route in this renderer may launch a projector.
        Set(view, "_clips", clipsRoot); Set(view, "_catalog", catalog);
        view.SetResourceReference(Control.BackgroundProperty, "Panel"); view.SetResourceReference(Control.ForegroundProperty, "Text"); view.SetResourceReference(Control.FontFamilyProperty, "AppFont");
        var classNames = (Dictionary<int, string>)typeof(WearableAnchorView).GetField("_classNames", Private)!.GetValue(view)!;
        string spriteIndex = Path.Combine(clipsRoot, "sprites/sprites.xml"); WearableAssetCatalog.ValidateReadPath(clipsRoot, spriteIndex);
        foreach (var row in XDocument.Load(spriteIndex).Descendants("type").Where(t => (string?)t.Attribute("name") == "Classes").Elements("sprite"))
            if (int.TryParse((string?)row.Attribute("id"), out int gfx)) classNames[gfx] = (string?)row.Attribute("name") ?? gfx.ToString();
        Call(view, "BodyFilter_Click", view, new RoutedEventArgs());
        Find<ComboBox>(view, "AssetType").SelectedIndex = 3;
        Find<TabControl>(view, "PreviewTabs").SelectedIndex = 1;
        Call(view, "Filter");
        var cards = Find<ItemsControl>(view, "CatalogCards");
        if (cards.Items.Count != 4) throw new InvalidDataException("La composición debe contener exactamente cuatro apariencias reales.");
        foreach (object tile in cards.Items)
        {
            Type type = tile.GetType(); var asset = (WearableAsset)type.GetProperty("Asset")!.GetValue(tile)!;
            type.GetProperty("Thumbnail")!.SetValue(tile, images[asset.Identity.ExportName]);
            type.GetProperty("PreviewStatus")!.SetValue(tile, "");
        }
        Find<TextBlock>(view, "Status").Text = "Composición aislada con 4 miniaturas nativas probadas. Sin sesión activa.";
        view.Measure(new Size(1200, 850)); view.Arrange(new Rect(0, 0, 1200, 850)); view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1200, 850, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = new FileStream(outputPng, FileMode.Create, FileAccess.Write)) encoder.Save(file);
        Call(view, "StopCatalogRenderer", true); Call(view, "Stop");
        if (app.Windows.Count != 0) throw new InvalidOperationException("La composición no puede abrir ventanas.");
        app.Shutdown();
        Console.WriteLine("WPF 1200x850: cuatro bancos/exports/SHA y PNG nativos acreditados; nombres vigentes en RAM; sin Player, ventana ni escritura de perfiles.");
        foreach (var asset in catalog.Assets) Console.WriteLine(asset.Identity.ExportName + " · " + asset.DisplayName + " · " + string.Join("; ", asset.NameSources.Select(s => s.SourcePath + "#" + s.SourceSha256)));
        return 0;
    }
}
