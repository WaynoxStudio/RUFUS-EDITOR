using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RufusMapEditor.Admin.Views;
using RufusMapEditor.LegacyCompatibility.Wearables;

internal static class WearableCatalogChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Get(object target, string field) => target.GetType().GetField(field, Private)!.GetValue(target);
    private static void Set(object target, string field, object? value) => target.GetType().GetField(field, Private)!.SetValue(target, value);
    private static object? Call(object target, string method, params object?[] values) => target.GetType().GetMethod(method, Private)!.Invoke(target, values);
    private static T Control<T>(WearableAnchorView view, string name) where T : FrameworkElement => (T)view.FindName(name);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void Pump()
    {
        var frame=new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false)); Dispatcher.PushFrame(frame);
    }

    public static int Run(string clips)
    {
        // No window, mouse input, network, session start or writes to real client assets.
        var app = new Application(); int checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new InvalidOperationException(label); checks++; Console.WriteLine("PASS " + label); }
        string temporary = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "RufusWearableChecks_" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(temporary);
        try
        {
            string bankPath = Path.Combine(clips, "sprites/accessories/a1.swf"), bodyPath = Path.Combine(clips, "sprites/10.swf");
            var bank = WearableSwfDocument.Read(File.ReadAllBytes(bankPath));
            var bodyDoc = WearableSwfDocument.Read(File.ReadAllBytes(bodyPath));
            string beforeBank = Hash(bankPath), beforeBody = Hash(bodyPath);
            var body = new WearableBody(10, "sprites/10.swf", bodyDoc.Sha256, bodyDoc.Exports.Keys.ToArray());
            var real = new WearableAsset(new("sprites/accessories/a1.swf", bank.Sha256, "16_1"), bank.Exports["16_1"], [])
            { DisplayName = "Sombrero Puntiagudo", Aliases = ["Sombrero Puntiagudo", "Nombre alternativo"], ItemIds = [629] };
            var others = Enumerable.Range(2, 24).Select(i => new WearableAsset(new("sprites/accessories/a1.swf", bank.Sha256, "16_" + (10000+i)), 1, []) { DisplayName = "Modelo " + i.ToString("00") }).ToArray();
            var cape = new WearableAsset(new("sprites/accessories/a2.swf", new string('a',64), "17_1"), 1, []) { DisplayName = "Capa de prueba" };
            var view = new WearableAnchorView(() => temporary);
            Set(view, "_playerExe", null); // Offscreen checks must never start a projector.
            Set(view, "_clips", clips);
            Set(view, "_catalog", new WearableCatalogSnapshot(new[] { real }.Concat(others).Append(cape).ToArray(), [body], []));
            ((Dictionary<int,string>)Get(view, "_classNames")!)[10] = "Feca";
            Call(view, "BodyFilter_Click", view, new RoutedEventArgs());
            Call(view, "Filter");
            Check(Control<ListBox>(view,"Assets").Items.Count == 25, "all hats listed, capes kept separately");
            Check(((System.Collections.ICollection)Control<ItemsControl>(view,"CatalogCards").Items).Count == 12, "catalogue first page bounded to twelve cards");
            Check(Control<Button>(view,"NextCatalogPage").IsEnabled && !Control<Button>(view,"PreviousCatalogPage").IsEnabled, "catalogue paging controls");
            Call(view,"NextCatalogPage_Click",view,new RoutedEventArgs());
            Check((int)Get(view,"_catalogPage")! == 1 && Control<ItemsControl>(view,"CatalogCards").Items.Count == 12, "next page keeps all records");
            Call(view,"NextCatalogPage_Click",view,new RoutedEventArgs());
            Check(Control<ItemsControl>(view,"CatalogCards").Items.Count == 1 && !Control<Button>(view,"NextCatalogPage").IsEnabled, "last page never repeats or drops a card");
            Control<TextBox>(view,"Search").Text = "pUnTiÁgUdO"; Call(view,"Filter");
            Check(Control<ListBox>(view,"Assets").Items.Count == 1 && ReferenceEquals(Control<ListBox>(view,"Assets").Items[0],real), "search names ignores case and accents");
            Control<TextBox>(view,"Search").Text = "alternativo"; Call(view,"Filter");
            Check(Control<ListBox>(view,"Assets").Items.Count == 1, "all alternative names are searchable");
            Control<TextBox>(view,"Search").Text = "629"; Call(view,"Filter");
            Check(Control<ListBox>(view,"Assets").Items.Count == 1, "search item identity independently of appearance GFX");
            Control<TextBox>(view,"Search").Text = ""; Control<ComboBox>(view,"AssetType").SelectedIndex = 1;
            Check(Control<ListBox>(view,"Assets").Items.Count == 1 && ReferenceEquals(Control<ListBox>(view,"Assets").Items[0],cape), "cape category is exact");
            Control<ComboBox>(view,"AssetType").SelectedIndex = 0;
            var store = new WearableProfileStore(temporary); Set(view,"_store",store);
            Control<ListBox>(view,"Assets").SelectedItem = real;
            WearableAnchorRule Rule(string animation,string direction,double x) => new() { BodyGfx=10,BodySha256=body.Sha256,Animation=animation,Direction=direction,RealSourceAnchor="fixture.slot",NativeAnchorMatrix=[1,0,0,1,0,0],AdjustmentMatrix=[1,0,0,1,x,0] };
            var initial = new WearableAnchorProfile { Asset=real.Identity,Rules=[Rule("static","0",3),Rule("walk","1",99)] };
            string initialSha = store.Save(initial);
            Set(view,"_profile",initial);Set(view,"_profileSha",initialSha);
            Set(view,"_nativeAnchor",new double[]{1,0,0,1,0,0});Set(view,"_anchorPath","fixture.slot");
            Control<TextBox>(view,"OffsetX").Text="12";
            Call(view,"Apply_Click",view,new RoutedEventArgs());
            var saved = store.Load(real.Identity)!;
            Check(saved.Profile.Rules.Count == 2 && saved.Profile.Resolve(body,"static","0")!.AdjustmentMatrix[4] == 12, "Apply writes and overwrites the actual profile rule");
            Check(saved.Profile.Resolve(body,"walk","1")!.AdjustmentMatrix[4] == 99, "Apply preserves other movement rules");
            Check(saved.Profile.ItemIds.Contains(629) && Get(view,"_dirty") is false, "Apply saves item references and clears unsaved flag");
            string profilePath = store.GetPath(real.Identity), persisted = Hash(profilePath);
            Set(view,"_pressPoint",new Point(10,10));Set(view,"_hasDragged",false);
            Call(view,"FinishPreviewGesture",true,true);
            Check(Control<ComboBox>(view,"Directions").SelectedIndex == 1, "single click rotates the preview once");
            Set(view,"_pressPoint",new Point(10,10));Set(view,"_hasDragged",true);Call(view,"FinishPreviewGesture",true,true);
            Check(Control<ComboBox>(view,"Directions").SelectedIndex == 1, "drag release never rotates the character");
            Set(view,"_pressPoint",new Point(10,10));Set(view,"_hasDragged",false);Call(view,"FinishPreviewGesture",true,false);
            Check(Control<ComboBox>(view,"Directions").SelectedIndex == 1, "release outside the preview cancels rotation");
            for(int i=0;i<7;i++) Call(view,"RotatePreview");
            Check(Control<ComboBox>(view,"Directions").SelectedIndex == 0 && Hash(profilePath)==persisted, "eight rotations wrap without implicitly rewriting profile files");
            Set(view,"_nativeAnchor",new double[]{1,0,0,1,0,0});Set(view,"_anchorPath","fixture.slot");
            var concurrent = saved.Profile with { Rules=[Rule("static","0",77),Rule("walk","1",99)] };
            store.Save(concurrent,saved.FileSha256); string concurrentSha=Hash(profilePath);
            Control<TextBox>(view,"OffsetX").Text="19";Call(view,"Apply_Click",view,new RoutedEventArgs());
            Check(Hash(profilePath)==concurrentSha && store.Load(real.Identity)!.Profile.Resolve(body,"static","0")!.AdjustmentMatrix[4]==77,"Apply rejects concurrent profile replacement instead of overwriting it");
            Check(Get(view,"_dirty") is true,"conflicting adjustment remains unsaved in memory");
            using (var fakeSession = new NativeWearablePreviewSession(clips, Environment.ProcessPath!))
            {
                Set(view,"_session",fakeSession);Set(view,"_runtimeReady",true);Set(view,"_bodyReady",true);Set(view,"_sentBody",10);
                Control<CheckBox>(view,"Playing").IsChecked=false;
                Call(view,"SendContext");
                var queued=new List<IReadOnlyDictionary<string,string>>();
                for(int i=0;i<100;i++)
                {
                    var next=(IReadOnlyDictionary<string,string>)Call(fakeSession,"NextCommand")!;
                    if(next["action"]=="none")break; queued.Add(next);
                }
                Check(queued.Any(c=>c["action"]=="play"&&c["play"]=="1")&&!queued.Any(c=>c["action"]=="play"&&c["play"]=="0"),"paused rotation first lets the real rig initialize");
                Check(Get(view,"_pauseAfterReady") is true,"pause remains pending until this exact appearance is ready");
                string url=(string)Get(view,"_draftUrl")!;
                var capture=new Dictionary<string,string>{{"body",body.RelativePath},{"animation","static"},{"direction","0"},{"anchor1_loaded","true"},{"anchor1_draftUrl",url},{"anchor1_artWidth","0"},{"anchor1_artHeight","0"},
                    {"anchor1_a","1"},{"anchor1_b","0"},{"anchor1_c","0"},{"anchor1_d","1"},{"anchor1_tx","4"},{"anchor1_ty","5"},{"anchor1_sourcePath","fixture.ready.slot"}};
                Call(view,"OnNativeEvent",fakeSession,"capture",capture);Pump();
                Check(Get(view,"_pauseAfterReady") is true,"empty appearance cannot prematurely freeze the rig");
                capture["anchor1_artWidth"]="20";capture["anchor1_artHeight"]="16";
                Call(view,"OnNativeEvent",fakeSession,"capture",capture);Pump();
                Check(Get(view,"_pauseAfterReady") is false && Control<Button>(view,"SaveButton").IsEnabled,"loaded native anchor completes paused rotation readiness");
                var pause=(IReadOnlyDictionary<string,string>)Call(fakeSession,"NextCommand")!;
                Check(pause["action"]=="play"&&pause["play"]=="0","pause command follows validated appearance rather than preceding initialization");
                Set(view,"_session",null);
            }
            Check(Hash(bankPath)==beforeBank && Hash(bodyPath)==beforeBody,"source bank and body remain byte exact");
            Call(view,"StopCatalogRenderer",true);Call(view,"Stop");
            Console.WriteLine($"{checks}/{checks} catalogue/save/gesture checks; no window or Player started.");
            return 0;
        }
        finally
        {
            string tempBase=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if(!temporary.StartsWith(tempBase,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(temporary).StartsWith("RufusWearableChecks_",StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe fixture cleanup path.");
            Directory.Delete(temporary,true); app.Shutdown();
        }
    }
}
