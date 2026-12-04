using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using RufusMapEditor.Admin.Views;
using RufusMapEditor.LegacyCompatibility.Wearables;

internal static class WearableViewChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Field(object instance, string name) => instance.GetType().GetField(name, Private)!.GetValue(instance);
    private static void Field(object instance, string name, object? value) => instance.GetType().GetField(name, Private)!.SetValue(instance, value);
    private static object? Call(object instance, string name, params object?[] args) => instance.GetType().GetMethod(name, Private)!.Invoke(instance, args);
    private static T Control<T>(WearableAnchorView view, string name) => (T)view.FindName(name);
    private static void Pump()
    {
        var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame);
    }
    public static int Run(string clips)
    {
        var app = new Application(); var view = new WearableAnchorView(() => null); int count = 0;
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException(name); count++; Console.WriteLine("PASS " + name); }
        Check(Control<TextBox>(view, "Zoom").Text == "500", "default zoom500");
        Check(Control<ComboBox>(view, "Directions").Items.Count == 8, "all native eight directions");
        Check(Control<CheckBox>(view, "Playing").IsChecked == true, "play default");
        Check(Field(view, "_dirty") is false, "new view clean");
        string index = Path.Combine(clips, "sprites", "sprites.xml"); WearableAssetCatalog.ValidateReadPath(clips, index);
        var classRows = XDocument.Load(index).Descendants("type").Where(t => (string?)t.Attribute("name") == "Classes").Elements("sprite").ToArray();
        Check(classRows.Length >= 24, "actual Classes XML has twelve classes and sexes");
        var names = (Dictionary<int,string>)Field(view, "_classNames")!;
        foreach (var row in classRows) if (int.TryParse((string?)row.Attribute("id"), out int id)) names[id] = (string?)row.Attribute("name") ?? id.ToString();
        byte[] bodyBytes = File.ReadAllBytes(Path.Combine(clips, "sprites", "10.swf")); var bodyDoc = WearableSwfDocument.Read(bodyBytes);
        var labels = bodyDoc.Exports.Keys.ToArray();
        var body = new WearableBody(10,"sprites/10.swf",bodyDoc.Sha256,labels);
        var asset = new WearableAsset(new("sprites/accessories/test.swf",new string('b',64),"16_123"),1,["S","R"]);
        Field(view,"_catalog",new WearableCatalogSnapshot([asset],[body],[]));
        Call(view,"BodyFilter_Click",view,new RoutedEventArgs());
        Check(((WearableBody)Control<ComboBox>(view,"Bodies").SelectedItem).BodyGfx == 10,"Feca10 default");
        Check((string?)Control<ComboBox>(view,"Animations").SelectedItem == "static","native static default");
        Check(((WearableBody)Control<ComboBox>(view,"Bodies").SelectedItem).DisplayName.Contains(names[10]),"class name from actual XML");
        for (int direction = 0; direction < 8; direction++)
        {
            Control<ComboBox>(view,"Directions").SelectedItem = direction;
            string side = direction switch { 0 or 4 => "S", 1 or 3 => "R", 2 => "F", 5 or 7 => "L", _ => "B" };
            var offered = Control<ComboBox>(view,"Animations").Items.Cast<string>().ToArray();
            Check(offered.Length > 0 && offered.All(animation => body.AnimationLabels.Contains(animation + side)), "all offered movements attachable for direction " + direction);
        }
        Control<ComboBox>(view,"Directions").SelectedItem = 0;
        var rule = new WearableAnchorRule { BodyGfx=10,BodySha256=body.Sha256,Animation="static",Direction="0",RealSourceAnchor="native.test",NativeAnchorMatrix=[1,0,0,1,0,0],AdjustmentMatrix=[2,0,0,3,4,5] };
        Field(view,"_profile",new WearableAnchorProfile{Asset=asset.Identity,Rules=[rule]}); Field(view,"_asset",asset);
        Call(view,"LoadRule");
        Check(Control<TextBox>(view,"OffsetX").Text=="4"&&Control<TextBox>(view,"OffsetY").Text=="5","load local offsets");
        Check(Control<TextBox>(view,"Scale").Text=="200"&&Control<TextBox>(view,"ScaleY").Text=="300","load independent scales");
        Check(Field(view,"_dirty") is false,"LoadRule does not dirty view");
        Field(view,"_nativeAnchor",new double[]{1,0,0,1,0,0});Field(view,"_anchorPath","native.test");
        Call(view,"Apply",false); Check(Field(view,"_dirty") is false,"initial transform does not dirty view");
        Control<TextBox>(view,"OffsetX").Text="7";Call(view,"Apply",true);
        Check(Field(view,"_dirty") is true,"user transform dirties draft");
        Check(((WearableAnchorProfile)Field(view,"_profile")!).Rules.Single().AdjustmentMatrix[4]==7,"user transform preserved in draft");
        Field(view,"_dirty",false); Call(view,"LoadRule");
        Check(Control<TextBox>(view,"OffsetX").Text=="7","context reload preserves RAM edit");
        using var previous = new NativeWearablePreviewSession(clips,Environment.ProcessPath!);
        using var active = new NativeWearablePreviewSession(clips,Environment.ProcessPath!);
        Field(view,"_session",active);
        Call(view,"OnNativeEvent",previous,"runtimeReady",new Dictionary<string,string>());Pump();
        Check(Field(view,"_runtimeReady") is false,"old runtime callback ignored after replacement");
        Call(view,"OnFrame",previous,new WearablePreviewFrame(1,1,new byte[]{0,0,0,0}));Pump();
        Check(Control<Image>(view,"Preview").Source is null,"old frame ignored after replacement");
        Field(view,"_clips",clips); Field(view,"_bodyReady",true); Field(view,"_sentBody",10);
        Control<Button>(view,"SaveButton").IsEnabled=true;
        Call(view,"OnNativeEvent",active,"runtimeReady",new Dictionary<string,string>());Pump();
        Check(!Control<Button>(view,"SaveButton").IsEnabled && Field(view,"_nativeAnchor") is null,"missing or changed bank caught inside runtimeReady dispatcher callback");
        Check(Field(view,"_bodyReady") is false,"callback source failure invalidates body readiness");
        Call(view,"OnNativeEvent",active,"bodyReady",new Dictionary<string,string>{{"url","sprites/999999.swf"}});Pump();
        Check(Field(view,"_bodyReady") is false,"stale bodyReady URL ignored");
        foreach(string kind in new[]{"bodyError","draftError","missingPose","command"})
        {
            Control<Button>(view,"SaveButton").IsEnabled=true;
            Call(view,"OnNativeEvent",active,kind,new Dictionary<string,string>{{"ok","false"},{"action","pose"}});Pump();
            Check(!Control<Button>(view,"SaveButton").IsEnabled,"native error disables save: "+kind);
        }
        Field(view,"_session",null);app.Shutdown();Console.WriteLine($"{count}/{count} WPF checks; no window shown, no Player launched.");return 0;
    }
}
