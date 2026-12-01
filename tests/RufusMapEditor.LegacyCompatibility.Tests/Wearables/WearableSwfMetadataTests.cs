using System.IO.Compression;
using System.Text;
using RufusMapEditor.LegacyCompatibility.Wearables;

namespace RufusMapEditor.LegacyCompatibility.Tests.Wearables;

public sealed class WearableSwfMetadataTests
{
    private static byte[] Tag(int code, byte[] data)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        writer.Write((ushort)((code << 6) | (data.Length < 63 ? data.Length : 63)));
        if (data.Length >= 63) writer.Write(data.Length);
        writer.Write(data); return stream.ToArray();
    }
    private static byte[] Export(params (ushort Id, string Name)[] entries)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        writer.Write((ushort)entries.Length);
        foreach (var (id, name) in entries) { writer.Write(id); writer.Write(Encoding.UTF8.GetBytes(name + "\0")); }
        return Tag(56, stream.ToArray());
    }
    private static byte[] Sprite(ushort id, params string[] labels)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        writer.Write(id); writer.Write((ushort)Math.Max(1, labels.Length));
        foreach (string label in labels) { writer.Write(Tag(43, Encoding.UTF8.GetBytes(label + "\0"))); writer.Write(Tag(1, [])); }
        writer.Write(Tag(0, [])); return Tag(39, stream.ToArray());
    }
    private static byte[] Movie(bool compressed, params byte[][] tags)
    {
        using var body = new MemoryStream(); body.Write(new byte[] { 8, 0, 0, 12, 1, 0 });
        foreach (var tag in tags) body.Write(tag);
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
        writer.Write(Encoding.ASCII.GetBytes(compressed ? "CWS" : "FWS")); writer.Write((byte)8); writer.Write((uint)(body.Length + 8));
        if (compressed) { using var zip = new ZLibStream(output, CompressionLevel.Optimal, true); zip.Write(body.ToArray()); }
        else writer.Write(body.ToArray());
        return output.ToArray();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Unique_exports_labels_hash_and_original_bytes_are_preserved(bool compressed)
    {
        var raw = Movie(compressed, Sprite(7, "S", "R", "WR"), Export((7, "18_42")), Tag(43, Encoding.UTF8.GetBytes("root\0")), Tag(0, []));
        var before = raw.ToArray(); var document = WearableSwfDocument.Read(raw);
        Assert.Equal((ushort)7, document.Exports["18_42"]); Assert.Empty(document.Warnings); Assert.Empty(document.AmbiguousExportNames);
        Assert.Equal(new[] { "S", "R", "WR" }, document.SpriteLabels[7]); Assert.Equal(new[] { "root" }, document.RootLabels);
        Assert.Equal(WearableSwfDocument.Hash(before), document.Sha256); Assert.Equal(before, raw);
        var binding = Assert.Single(document.RawExportBindings);
        Assert.Equal(new WearableExportBinding("18_42", 7, 1, 0), binding);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Same_alias_same_id_repetition_is_unambiguous_and_every_binding_remains(bool compressed)
    {
        var document = WearableSwfDocument.Read(Movie(compressed, Sprite(7, "S"), Export((7, "16_42"), (7, "16_42")), Tag(0, [])));
        Assert.Equal((ushort)7, document.Exports["16_42"]); Assert.Single(document.Exports);
        Assert.Empty(document.AmbiguousExportNames); Assert.Single(document.Warnings); Assert.Equal(2, document.RawExportBindings.Count);
        Assert.Equal(0, document.RawExportBindings[0].EntryIndex); Assert.Equal(1, document.RawExportBindings[1].EntryIndex);
        Assert.Equal(1, document.RawExportBindings[0].TagIndex); Assert.Equal(1, document.RawExportBindings[1].TagIndex);
        Assert.Throws<NotSupportedException>(() => ((IList<WearableExportBinding>)document.RawExportBindings).Clear());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Same_target_repeated_across_tags_is_retained_with_source_order(bool compressed)
    {
        var document = WearableSwfDocument.Read(Movie(compressed, Sprite(7, "S"), Export((7, "16_42")), Tag(1, []), Export((7, "16_42")), Tag(0, [])));
        Assert.Equal((ushort)7, document.Exports["16_42"]); Assert.Empty(document.AmbiguousExportNames);
        Assert.Equal(new[] { 1, 3 }, document.RawExportBindings.Select(b => b.TagIndex)); Assert.Single(document.Warnings);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Conflicting_generic_alias_does_not_discard_bank_or_unique_typed_exports(bool compressed)
    {
        var raw = Movie(compressed, Sprite(7, "S", "F"), Sprite(8, "R", "B"),
            Export((7, "Cape_5"), (8, "Cape_5"), (7, "16_42"), (8, "17_34")), Tag(0, []));
        var before = raw.ToArray(); var document = WearableSwfDocument.Read(raw);
        Assert.False(document.Exports.ContainsKey("Cape_5")); Assert.Equal(new[] { "Cape_5" }, document.AmbiguousExportNames);
        Assert.Equal((ushort)7, document.Exports["16_42"]); Assert.Equal((ushort)8, document.Exports["17_34"]);
        Assert.Equal(4, document.RawExportBindings.Count); Assert.Equal(new ushort[] { 7, 8 }, document.RawExportBindings.Take(2).Select(b => b.CharacterId));
        Assert.Equal(new[] { "S", "F" }, document.SpriteLabels[7]); Assert.Equal(new[] { "R", "B" }, document.SpriteLabels[8]);
        Assert.Single(document.Warnings); Assert.Contains("ambiguo", document.Warnings[0]); Assert.Equal(before, raw);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Repeated_original_target_after_conflict_does_not_assume_first_or_last_wins(bool compressed)
    {
        var document = WearableSwfDocument.Read(Movie(compressed, Sprite(7, "S"), Sprite(8, "R"),
            Export((7, "Proof")), Export((8, "Proof")), Export((7, "Proof")), Export((8, "18_9")), Tag(0, [])));
        Assert.False(document.Exports.ContainsKey("Proof")); Assert.Equal(new[] { "Proof" }, document.AmbiguousExportNames);
        Assert.Equal((ushort)8, document.Exports["18_9"]); Assert.Equal(new ushort[] { 7, 8, 7 }, document.RawExportBindings.Take(3).Select(b => b.CharacterId));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Typed_conflict_if_ever_encountered_omits_only_the_conflicting_alias(bool compressed)
    {
        var document = WearableSwfDocument.Read(Movie(compressed, Sprite(7, "S"), Sprite(8, "R"),
            Export((7, "16_42"), (8, "16_42"), (8, "131_8"), (7, "134_9")), Tag(0, [])));
        Assert.False(document.Exports.ContainsKey("16_42")); Assert.Equal((ushort)8, document.Exports["131_8"]);
        Assert.Equal((ushort)7, document.Exports["134_9"]); Assert.Single(document.AmbiguousExportNames);
    }

    [Fact]
    public void Alias_names_remain_case_sensitive()
    {
        var document = WearableSwfDocument.Read(Movie(false, Sprite(7, "S"), Sprite(8, "R"), Export((7, "Proof"), (8, "proof")), Tag(0, [])));
        Assert.Equal(2, document.Exports.Count); Assert.Empty(document.Warnings); Assert.Empty(document.AmbiguousExportNames);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Duplicate_sprite_definitions_remain_a_structural_error(bool compressed) =>
        Assert.Throws<InvalidDataException>(() => WearableSwfDocument.Read(Movie(compressed, Sprite(7, "S"), Sprite(7, "R"), Tag(0, []))));

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Unterminated_export_name_is_still_rejected(bool compressed) =>
        Assert.Throws<InvalidDataException>(() => WearableSwfDocument.Read(Movie(compressed, Tag(56, [1, 0, 7, 0, (byte)'x']), Tag(0, []))));

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Truncated_export_id_is_still_rejected(bool compressed) =>
        Assert.Throws<InvalidDataException>(() => WearableSwfDocument.Read(Movie(compressed, Tag(56, [1, 0, 7]), Tag(0, []))));

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Missing_end_is_still_rejected(bool compressed) =>
        Assert.Throws<InvalidDataException>(() => WearableSwfDocument.Read(Movie(compressed, Sprite(7, "S"), Export((7, "16_42")))));

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Declared_length_mismatch_is_still_rejected(bool compressed)
    {
        var movie = Movie(compressed, Tag(0, [])); movie[4]++;
        Assert.Throws<InvalidDataException>(() => WearableSwfDocument.Read(movie));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Catalog_propagates_warnings_but_keeps_valid_assets_and_bodies(bool compressed)
    {
        var root = Path.Combine(Path.GetTempPath(), "wearable-metadata-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = Path.Combine(root, "sprites", "accessories"); Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "a1.swf"), Movie(compressed, Sprite(7, "S"), Sprite(8, "R"), Export((7, "Cape_5"), (8, "Cape_5"), (7, "16_42")), Tag(0, [])));
            File.WriteAllBytes(Path.Combine(root, "sprites", "10.swf"), Movie(compressed, Sprite(7, "R"), Sprite(8, "L"), Export((7, "walkS_Back"), (8, "walkS_Back"), (7, "walkR")), Tag(0, [])));
            var catalog = WearableAssetCatalog.Scan(root);
            Assert.Single(catalog.Assets); Assert.Equal("16_42", catalog.Assets[0].Identity.ExportName);
            Assert.Single(catalog.Bodies); Assert.Contains("walkR", catalog.Bodies[0].AnimationLabels);
            Assert.DoesNotContain("walkS_Back", catalog.Bodies[0].AnimationLabels);
            Assert.Equal(2, catalog.Issues.Count); Assert.Contains(catalog.Issues, s => s.Contains("Cape_5")); Assert.Contains(catalog.Issues, s => s.Contains("walkS_Back"));
        }
        finally
        {
            var full = Path.GetFullPath(root);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), full);
            Assert.StartsWith("wearable-metadata-", Path.GetFileName(full));
            if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
        }
    }
}
