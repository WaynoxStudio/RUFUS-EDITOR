using RufusMapEditor.LegacyCompatibility.Wearables;
using SkiaSharp;

namespace RufusMapEditor.LegacyCompatibility.Tests.Wearables;

public sealed class NativeWearableThumbnailServiceTests
{
    private static readonly WearableBody Body = new(10, "sprites/10.swf", new string('a', 64), []);
    [Fact]
    public async Task Missing_projector_is_explicit_and_does_not_touch_client_or_start_process()
    {
        using var service = new NativeWearableThumbnailService(Path.GetTempPath(), "", Body);
        var asset = new WearableAsset(new("sprites/accessories/a1.swf", new string('b', 64), "16_1"), 1, []);
        Assert.Null(await service.RenderAsync(asset)); Assert.Equal("native-player-unavailable", service.LastDiagnostic);
        service.Stop(); Assert.Null(await service.RenderAsync(asset, 128));
    }
    [Fact]
    public async Task Canceled_requests_never_start_native_and_disposed_service_rejects_work()
    {
        var service = new NativeWearableThumbnailService(Path.GetTempPath(), "", Body);
        var asset = new WearableAsset(new("sprites/accessories/a1.swf", new string('b', 64), "16_1"), 1, []);
        using var ct = new CancellationTokenSource(); ct.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RenderAsync(asset, 96, ct.Token));
        service.Dispose(); service.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.RenderAsync(asset));
    }
    [Fact]
    public void Diagnostic_snapshot_isolated_and_does_not_expose_private_draft_URLs()
    {
        using var service = new NativeWearableThumbnailService(Path.GetTempPath(), "", Body);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        service.GetType().GetField("_expectedUrl", flags)!.SetValue(service, "draft/1.swf?token=secret-private-value&sha=exact");
        var snapshot = service.GetDiagnostics();
        var counters = Assert.IsType<Dictionary<string,int>>(snapshot["eventCounts"]);
        counters["invented"] = 900;
        Assert.False(Assert.IsType<Dictionary<string,int>>(service.GetDiagnostics()["eventCounts"]).ContainsKey("invented"));
        string json = System.Text.Json.JsonSerializer.Serialize(snapshot);
        Assert.DoesNotContain("secret-private-value", json); Assert.DoesNotContain("token=", json);
        Assert.Equal(false, snapshot["nativeStarted"]); Assert.Equal(0, snapshot["ownedProjectorId"]);
    }
    [Theory]
    [InlineData(96)] [InlineData(128)]
    public void Alpha_crop_keeps_native_colour_centres_silhouette_without_changing_frame(int size)
    {
        byte[] pixels = new byte[80 * 60 * 4];
        for (int y = 12; y < 42; y++) for (int x = 27; x < 47; x++) { int p = (y * 80 + x) * 4; pixels[p] = 30; pixels[p+1] = 70; pixels[p+2] = 180; pixels[p+3] = 255; }
        byte[] before = pixels.ToArray();
        var png = NativeWearableThumbnailService.CropPng(new(80, 60, pixels), size);
        using var image = SKBitmap.Decode(png); Assert.Equal(size, image.Width); Assert.Equal(size, image.Height);
        Assert.Equal(new SKColor(180, 70, 30), image.GetPixel(size / 2, size / 2)); Assert.Equal(0, image.GetPixel(0,0).Alpha);
        Assert.Equal(before, pixels);
    }
    [Fact]
    public void Empty_and_clipped_native_rasters_are_not_fabricated_into_successful_cards()
    {
        Assert.Throws<InvalidDataException>(() => NativeWearableThumbnailService.CropPng(new(8,8,new byte[256]),96));
        byte[] clipped = new byte[256]; clipped[3] = 255;
        Assert.Throws<InvalidDataException>(() => NativeWearableThumbnailService.CropPng(new(8,8,clipped),96));
    }
    private static Dictionary<string,string> Fields() => new()
    {
        ["body"]="sprites/10.swf", ["animation"]="static", ["direction"]="2", ["generation"]="4",
        ["anchor1_draftUrl"]="draft/1.swf?sha=exact", ["anchor1_loaded"]="true", ["anchor1_sourcePath"]="/real/native/anchor",
        ["anchor1_artWidth"]="80", ["anchor1_artHeight"]="60", ["rootTx"]="256", ["rootTy"]="360", ["rootA"]="5", ["rootD"]="5"
    };
    [Fact]
    public void Capture_requires_exact_body_generation_loaded_draft_and_exclusive_slot()
    {
        var fields=Fields(); Assert.True(NativeWearableThumbnailService.CaptureMatches(fields,"sprites/10.swf",1,"draft/1.swf?sha=exact",4));
        foreach (var pair in new[] { ("body","sprites/11.swf"), ("generation","3"), ("anchor1_draftUrl","draft/1.swf?sha=old"), ("anchor1_loaded","false"), ("anchor1_artWidth","NaN"), ("rootA","1.5"), ("anchor2_draftUrl","draft/2.swf?sha=old") })
        { var wrong=Fields(); wrong[pair.Item1]=pair.Item2; Assert.False(NativeWearableThumbnailService.CaptureMatches(wrong,"sprites/10.swf",1,"draft/1.swf?sha=exact",4)); }
    }
    [Fact]
    public void Warmup_requires_real_GAC_anchor_paths_but_does_not_require_equipped_assets()
    {
        var fields = Fields(); fields["anchor2_sourcePath"] = "/native/cape"; fields["anchor3_sourcePath"] = "/native/pet";
        fields["anchor1_loaded"] = "false"; fields.Remove("anchor1_artWidth"); fields.Remove("anchor1_artHeight");
        Assert.True(NativeWearableThumbnailService.BodyCaptureMatches(fields, "sprites/10.swf", 4));
        foreach (string key in new[] { "anchor1_sourcePath", "anchor2_sourcePath", "anchor3_sourcePath" })
        { var missing = new Dictionary<string,string>(fields); missing.Remove(key); Assert.False(NativeWearableThumbnailService.BodyCaptureMatches(missing, "sprites/10.swf", 4)); }
        Assert.False(NativeWearableThumbnailService.BodyCaptureMatches(fields, "sprites/11.swf", 4));
        Assert.False(NativeWearableThumbnailService.BodyCaptureMatches(fields, "sprites/10.swf", 5));
    }
    private static WearableAnchorRule Rule(double[] matrix) => new() { BodyGfx=10,BodySha256=Body.Sha256,Animation="static",Direction="2",RealSourceAnchor="/native", NativeAnchorMatrix=[1,0,0,1,0,0],AdjustmentMatrix=matrix };
    [Fact]
    public void Saved_adjustment_preserves_local_translation_nonuniform_scale_rotation_and_body_identity()
    {
        var value=NativeWearableThumbnailService.ResolveTransform(Body,Rule([0,2,-3,0,7,-9]));
        Assert.Equal(new double[]{7,-9,200,300,90},value);
        Assert.Throws<InvalidDataException>(()=>NativeWearableThumbnailService.ResolveTransform(Body,Rule([1,0,0,1,0,0]) with { BodySha256=new string('b',64) }));
        Assert.Throws<InvalidDataException>(()=>NativeWearableThumbnailService.ResolveTransform(Body,Rule([1,0,1,1,0,0])));
        Assert.Throws<InvalidDataException>(()=>NativeWearableThumbnailService.ResolveTransform(Body,Rule([-1,0,0,1,0,0])));
        Assert.Equal(new double[]{0,0,100,100,0},NativeWearableThumbnailService.ResolveTransform(Body,null));
    }
}
