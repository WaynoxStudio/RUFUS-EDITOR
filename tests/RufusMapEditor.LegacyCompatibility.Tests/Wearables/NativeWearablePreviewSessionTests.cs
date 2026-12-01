using System.Diagnostics;
using System.Reflection;
using System.Text;
using RufusMapEditor.LegacyCompatibility.Wearables;

namespace RufusMapEditor.LegacyCompatibility.Tests.Wearables;

public sealed class NativeWearablePreviewSessionTests
{
    [Fact]
    public void DecodeFrame_preserves_ARGB_alpha_and_converts_to_BGRA_exactly()
    {
        var frame = NativeWearablePreviewSession.DecodeFrame(3, 1, "1:ff123456,1:80112233,1:00000000");
        Assert.Equal(3, frame.Width); Assert.Equal(1, frame.Height);
        Assert.Equal(new byte[] { 0x56, 0x34, 0x12, 0xff, 0x33, 0x22, 0x11, 0x80, 0, 0, 0, 0 }, frame.Bgra);
    }
    [Fact]
    public void DecodeFrame_uses_base36_run_count_without_signed_ARGB_loss()
    {
        var frame = NativeWearablePreviewSession.DecodeFrame(10, 1, "a:ffffffff");
        Assert.Equal(40, frame.Bgra.Length); Assert.All(frame.Bgra, value => Assert.Equal(255, value));
    }
    [Theory]
    [InlineData(0, 1)] [InlineData(1, 0)] [InlineData(1025, 1)] [InlineData(1, 1025)]
    public void DecodeFrame_rejects_out_of_bounds_dimensions(int width, int height) =>
        Assert.Throws<InvalidDataException>(() => NativeWearablePreviewSession.DecodeFrame(width, height, "1:ffffffff"));
    [Theory]
    [InlineData("0:ffffffff")] [InlineData("2:ffffffff")] [InlineData("1:ffffffff,1:ffffffff")]
    [InlineData("1")] [InlineData("A:ffffffff")]
    public void DecodeFrame_rejects_zero_excess_or_malformed_runs(string rle) =>
        Assert.Throws<InvalidDataException>(() => NativeWearablePreviewSession.DecodeFrame(1, 1, rle));
    [Fact]
    public void DecodeFrame_rejects_incomplete_image() =>
        Assert.Throws<InvalidDataException>(() => NativeWearablePreviewSession.DecodeFrame(2, 1, "1:ffffffff"));

    [Theory]
    [InlineData("../outside.xml")] [InlineData("/absolute.xml")] [InlineData("sprites/../secret.xml")]
    [InlineData("sprites/./10.swf")] [InlineData("sprites//10.swf")] [InlineData("C:/secret.xml")]
    [InlineData("sprites\\10.swf")] [InlineData("sprites/file.txt")]
    public void ResolveAsset_rejects_escape_paths_and_non_asset_extensions(string relative) =>
        Assert.Throws<InvalidDataException>(() => NativeWearablePreviewSession.ResolveAsset(Path.GetTempPath(), relative));
    [Fact]
    public void ResolveAsset_returns_only_a_normal_asset_under_the_explicit_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "wearable-resolve-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "sprites"));
        try
        {
            var path = Path.Combine(root, "sprites", "10.swf"); File.WriteAllBytes(path, [1, 2, 3]);
            Assert.Equal(path, NativeWearablePreviewSession.ResolveAsset(root, "sprites/10.swf"));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        }
        finally { Directory.Delete(root, true); }
    }
    private static void Junction(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        string stdout = process.StandardOutput.ReadToEnd(), stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(); Assert.True(process.ExitCode == 0, stdout + stderr);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void ResolveAsset_rejects_root_or_nested_junction_to_an_outside_fixture(bool rootLink)
    {
        var temporary = Path.Combine(Path.GetTempPath(), "wearable-links-" + Guid.NewGuid().ToString("N"));
        var outside = Path.Combine(temporary, "outside"); Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "10.swf"), [1, 2, 3]);
        var root = Path.Combine(temporary, "clips");
        var link = rootLink ? root : Path.Combine(root, "sprites");
        if (!rootLink) Directory.CreateDirectory(root);
        try
        {
            Junction(link, outside);
            Assert.Throws<InvalidDataException>(() => NativeWearablePreviewSession.ResolveAsset(root, rootLink ? "10.swf" : "sprites/10.swf"));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(outside, "10.swf")));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link); // Remove link itself, never its target.
            Directory.Delete(temporary, true);
        }
    }

    private static NativeWearablePreviewSession CommandOnlySession() =>
        new(Path.GetTempPath(), Path.Combine(Path.GetTempPath(), "unused-projector.exe"));
    private static Dictionary<string, string> Next(NativeWearablePreviewSession session) =>
        (Dictionary<string, string>)typeof(NativeWearablePreviewSession).GetMethod("NextCommand", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(session, null)!;
    private static Dictionary<string, string> Transform(string slot, string x) =>
        new() { ["action"] = "transform", ["slot"] = slot, ["x"] = x };

    [Fact]
    public void Mouse_burst_keeps_only_latest_transform_and_one_capture_without_queue_overflow()
    {
        using var session = CommandOnlySession(); // No StartAsync, sockets or process.
        for (int i = 0; i < 1000; i++)
        {
            session.SendCommand(Transform("1", i.ToString()));
            session.SendCommand(new Dictionary<string, string> { ["action"] = "capture" });
        }
        var edit = Next(session); var capture = Next(session);
        Assert.Equal("transform", edit["action"]); Assert.Equal("999", edit["x"]);
        Assert.Equal("capture", capture["action"]);
        Assert.Equal("none", Next(session)["action"]);
    }
    [Theory]
    [InlineData("body")] [InlineData("draft")] [InlineData("pose")]
    public void Coalescing_does_not_move_an_edit_across_a_body_draft_or_pose_boundary(string barrier)
    {
        using var session = CommandOnlySession();
        session.SendCommand(Transform("1", "0")); session.SendCommand(Transform("1", "1"));
        session.SendCommand(new Dictionary<string, string> { ["action"] = barrier });
        session.SendCommand(Transform("1", "2"));
        Assert.Equal("1", Next(session)["x"]);
        Assert.Equal(barrier, Next(session)["action"]);
        Assert.Equal("2", Next(session)["x"]);
        Assert.Equal("none", Next(session)["action"]);
    }
    [Fact]
    public void Independent_accessory_slots_keep_their_own_latest_transform()
    {
        using var session = CommandOnlySession();
        session.SendCommand(Transform("1", "1")); session.SendCommand(Transform("2", "2")); session.SendCommand(Transform("1", "3"));
        var first = Next(session); var second = Next(session);
        Assert.Equal("1", first["slot"]); Assert.Equal("3", first["x"]);
        Assert.Equal("2", second["slot"]); Assert.Equal("2", second["x"]);
        Assert.Equal("none", Next(session)["action"]);
    }
    [Fact]
    public void Caller_dictionary_mutation_never_changes_an_enqueued_command_snapshot()
    {
        using var session = CommandOnlySession();
        var input = Transform("1", "4"); session.SendCommand(input);
        input["action"] = "body"; input["slot"] = "2"; input["x"] = "999";
        var queued = Next(session);
        Assert.Equal("transform", queued["action"]); Assert.Equal("1", queued["slot"]); Assert.Equal("4", queued["x"]);
        Assert.Equal("none", Next(session)["action"]);
    }

    private static byte[] GacAction()
    {
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
        foreach (var name in new[] { "getSpriteData", "applyAccessory", "garbageCollector" })
        {
            var text = Encoding.ASCII.GetBytes(name + "\0");
            writer.Write((byte)0x96); writer.Write((ushort)(text.Length + 1)); writer.Write((byte)0); writer.Write(text); writer.Write((byte)0x17);
        }
        writer.Write((byte)0); return output.ToArray();
    }
    private static byte[] GacInit() => DraftSwfFixture.Tag(59, new byte[] { 4, 0 }.Concat(GacAction()).ToArray());
    [Fact]
    public void BuildBootstrap_extracts_unique_native_GAC_and_exact_embedded_engine_without_touching_loader()
    {
        var loader = DraftSwfFixture.Movie(GacInit(), DraftSwfFixture.Tag(12, [7, 0]), DraftSwfFixture.Tag(1, []), DraftSwfFixture.Tag(0, []));
        var original = loader.ToArray();
        var bootstrap = NativeWearablePreviewSession.BuildBootstrap(loader);
        var tags = DraftSwfFixture.RootTags(bootstrap);
        Assert.Equal(new[] { 12, 12, 1, 0 }, tags.Select(t => t.Code));
        Assert.Equal(GacAction(), tags[0].Payload);
        using var embedded = typeof(NativeWearablePreviewSession).Assembly.GetManifestResourceStream("NativeWearablePreview.action")!;
        using var copy = new MemoryStream(); embedded.CopyTo(copy);
        Assert.NotEmpty(copy.ToArray()); Assert.Equal(copy.ToArray(), tags[1].Payload);
        Assert.Equal(original, loader);
        Assert.Equal(bootstrap, NativeWearablePreviewSession.BuildBootstrap(DraftSwfFixture.Compress(loader)));
    }
    [Fact]
    public void BuildBootstrap_rejects_missing_or_ambiguous_native_GAC_without_fallback()
    {
        Assert.Throws<InvalidDataException>(() => NativeWearablePreviewSession.BuildBootstrap(DraftSwfFixture.Movie(DraftSwfFixture.Tag(0, []))));
        var ambiguous = DraftSwfFixture.Movie(GacInit(), GacInit(), DraftSwfFixture.Tag(0, []));
        Assert.Throws<InvalidDataException>(() => NativeWearablePreviewSession.BuildBootstrap(ambiguous));
    }
}
