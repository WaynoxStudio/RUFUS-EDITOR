using System.IO.Compression;
using System.Text;
using RufusMapEditor.LegacyCompatibility.Wearables;

namespace RufusMapEditor.LegacyCompatibility.Tests.Wearables;

public sealed class WearableAuthoringTests
{
    private static byte[] Tag(int code, byte[] data)
    {
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        w.Write((ushort)((code << 6) | (data.Length < 63 ? data.Length : 63)));
        if (data.Length >= 63) w.Write(data.Length);
        w.Write(data); return ms.ToArray();
    }
    private static byte[] Swf(string export = "16_123", params string[] labels)
    {
        using var timeline = new MemoryStream(); using var tw = new BinaryWriter(timeline);
        tw.Write((ushort)1); tw.Write((ushort)Math.Max(1, labels.Length));
        foreach (var label in labels) { tw.Write(Tag(43, Encoding.UTF8.GetBytes(label + "\0"))); tw.Write(Tag(1, [])); }
        tw.Write(Tag(0, []));
        using var exports = new MemoryStream(); using var ew = new BinaryWriter(exports);
        ew.Write((ushort)1); ew.Write((ushort)1); ew.Write(Encoding.UTF8.GetBytes(export + "\0"));
        using var body = new MemoryStream(); using var bw = new BinaryWriter(body);
        bw.Write(new byte[] { 8, 0, 0, 12, 1, 0 });
        bw.Write(Tag(39, timeline.ToArray())); bw.Write(Tag(56, exports.ToArray())); bw.Write(Tag(0, []));
        using var file = new MemoryStream(); using var fw = new BinaryWriter(file);
        fw.Write(Encoding.ASCII.GetBytes("FWS")); fw.Write((byte)8); fw.Write((uint)(body.Length + 8)); fw.Write(body.ToArray()); return file.ToArray();
    }
    private static WearableAnchorProfile Profile(byte[] source) => new()
    {
        Asset = new("sprites/accessories/a1.swf", WearableSwfDocument.Hash(source), "16_123"),
        Rules = [Rule("walk", "R")],
    };
    private static WearableAnchorRule Rule(string animation, string direction) => new()
    {
        BodyGfx = 10, BodySha256 = new string('a', 64), Animation = animation, Direction = direction,
        RealSourceAnchor = "mcAnim.head.hat", NativeAnchorMatrix = [1, 0, 0, 1, 4.25, -2.5],
    };

    [Fact]
    public void Metadata_preserves_pet_movements_and_exact_source_bytes()
    {
        var raw = Swf("18_5", "S", "R", "WR", "WB"); var before = raw.ToArray();
        var document = WearableSwfDocument.Read(raw);
        Assert.Equal(new[] { "S", "R", "WR", "WB" }, document.SpriteLabels[document.Exports["18_5"]]);
        Assert.Equal(before, raw);
        using var compressed = new MemoryStream(); compressed.Write(raw.AsSpan(0, 8));
        using (var zip = new ZLibStream(compressed, CompressionLevel.Optimal, true)) zip.Write(raw.AsSpan(8));
        var cws = compressed.ToArray(); cws[0] = (byte)'C';
        Assert.Equal(document.SpriteLabels[1], WearableSwfDocument.Read(cws).SpriteLabels[1]);
    }
    [Fact]
    public void Catalog_keeps_ambiguous_banks_and_body_exported_animation_names()
    {
        string root = Path.Combine(Path.GetTempPath(), "wearables-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sprites", "accessories"));
            foreach (var name in new[] { "a1", "a2" }) File.WriteAllBytes(Path.Combine(root, "sprites", "accessories", name + ".swf"), Swf("16_123", "S", "F"));
            File.WriteAllBytes(Path.Combine(root, "sprites", "10.swf"), Swf("walkR", "frame1"));
            var catalog = WearableAssetCatalog.Scan(root);
            Assert.Equal(2, catalog.Find("16_123").Count); Assert.Empty(catalog.Issues);
            Assert.Contains("walkR", Assert.Single(catalog.Bodies).AnimationLabels);
            Assert.DoesNotContain("frame1", Assert.Single(catalog.Bodies).AnimationLabels);
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public void Fallback_is_scoped_to_body_and_exact_rule_wins()
    {
        var profile = Profile(Swf()) with { Rules = [Rule("*", "*"), Rule("walk", "*"), Rule("walk", "R")] };
        Assert.Equal("R", profile.Resolve(10, "walk", "R")!.Direction);
        Assert.Equal("walk", profile.Resolve(10, "walk", "L")!.Animation);
        Assert.Null(profile.Resolve(20, "walk", "R"));
        Assert.NotNull(profile.Resolve(new WearableBody(10, "sprites/10.swf", new string('a', 64), []), "walk", "R"));
        Assert.Null(profile.Resolve(new WearableBody(10, "sprites/10.swf", new string('b', 64), []), "walk", "R"));
    }
    [Theory]
    [InlineData(0)] [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)]
    public void Rejects_zero_or_nonfinite_scale(double scale)
    {
        var profile = Profile(Swf()) with { Rules = [Rule("S", "R") with { AdjustmentMatrix = [scale, 0, 0, 1, 0, 0] }] };
        Assert.Throws<InvalidDataException>(profile.Validate);
    }
    [Fact]
    public void Rejects_duplicate_rules_and_unscoped_body()
    {
        var p = Profile(Swf());
        Assert.Throws<InvalidDataException>((p with { Rules = [Rule("S", "R"), Rule("S", "R")] }).Validate);
        Assert.Throws<InvalidDataException>((p with { Rules = [Rule("S", "R") with { BodyGfx = 0 }] }).Validate);
    }
    [Fact]
    public void Store_roundtrip_CAS_no_blind_overwrite_and_bank_identity_isolated()
    {
        string root = Path.Combine(Path.GetTempPath(), "wearable-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var profile = Profile(Swf()); var store = new WearableProfileStore(root);
            string sha = store.Save(profile); var loaded = store.Load(profile.Asset)!;
            Assert.Equal(sha, loaded.FileSha256);
            Assert.Equal(4.25, loaded.Profile.Rules[0].NativeAnchorMatrix[4]);
            Assert.Throws<IOException>(() => store.Save(profile));
            Assert.Throws<IOException>(() => store.Save(profile, new string('0', 64)));
            var edit = profile with { ItemIds = [12345] }; string next = store.Save(edit, sha);
            Assert.NotEqual(sha, next); Assert.Equal(12345, store.Load(profile.Asset)!.Profile.ItemIds[0]);
            Assert.Null(store.Load(profile.Asset with { BankSha256 = new string('b', 64) }));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(store.GetPath(profile.Asset))!));
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public void Export_package_contains_unchanged_bank_and_local_profile_only()
    {
        byte[] source = Swf(); var profile = Profile(source);
        byte[] package = WearableProfileStore.ExportPackage(profile, source);
        using var zip = new ZipArchive(new MemoryStream(package));
        Assert.Equal(2, zip.Entries.Count);
        using var stream = zip.GetEntry("source.swf")!.Open(); using var copy = new MemoryStream(); stream.CopyTo(copy);
        Assert.Equal(source, copy.ToArray());
        Assert.Throws<InvalidDataException>(() => WearableProfileStore.ExportPackage(profile, Swf("16_124")));
    }
    [Fact]
    public void Rejects_truncated_or_oversized_declared_movie()
    {
        byte[] raw = Swf(); raw[4]++;
        Assert.Throws<InvalidDataException>(() => WearableSwfDocument.Read(raw));
        raw = Swf(); Array.Fill(raw, (byte)255, 4, 4);
        Assert.Throws<InvalidDataException>(() => WearableSwfDocument.Read(raw));
    }

    [Fact]
    public void Imported_source_path_is_metadata_not_a_persistent_source_copy()
    {
        string root = Path.Combine(Path.GetTempPath(), "wearable-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root); byte[] bank = Swf();
            var original = Path.Combine(root, "chosen.swf"); File.WriteAllBytes(original, bank);
            var profile = Profile(bank) with { Asset = new("sprites/accessories/imported/chosen.swf", WearableSwfDocument.Hash(bank), "16_123", original) };
            var store = new WearableProfileStore(Path.Combine(root, "Library")); store.Save(profile);
            Assert.Equal(original, store.Load(profile.Asset)!.Profile.Asset.SourceFilePath);
            Assert.NotEqual(store.GetPath(profile.Asset), store.GetPath(profile.Asset with { SourceFilePath = Path.Combine(root, "other.swf") }));
            Assert.Equal(new[] { original }, Directory.GetFiles(root, "*.swf", SearchOption.AllDirectories));
            Assert.NotEmpty(WearableProfileStore.ExportPackage(profile, bank));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Source_paths_reject_escape_and_missing_files_before_reading()
    {
        string root = Path.Combine(Path.GetTempPath(), "wearable-safe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            Assert.Throws<IOException>(() => WearableAssetCatalog.ValidateReadPath(root, Path.Combine(root, "..", "outside.swf")));
            Assert.Throws<FileNotFoundException>(() => WearableAssetCatalog.ValidateReadPath(root, Path.Combine(root, "absent.swf")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Imported_profile_rejects_remote_or_relative_source()
    {
        var profile = Profile(Swf());
        Assert.Throws<InvalidDataException>((profile with { Asset = profile.Asset with { SourceFilePath = "https://example.test/source.swf" } }).Validate);
        Assert.Throws<InvalidDataException>((profile with { Asset = profile.Asset with { SourceFilePath = "relative.swf" } }).Validate);
    }
}
