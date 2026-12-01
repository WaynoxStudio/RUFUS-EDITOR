using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using RufusMapEditor.LegacyCompatibility.Wearables;

namespace RufusMapEditor.LegacyCompatibility.Tests.Wearables;

internal static class DraftSwfFixture
{
    internal static byte[] Tag(int code, byte[] payload, bool forceLong = false)
    {
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
        bool large = forceLong || payload.Length >= 63;
        writer.Write((ushort)((code << 6) | (large ? 63 : payload.Length)));
        if (large) writer.Write(payload.Length);
        writer.Write(payload); return output.ToArray();
    }
    internal static byte[] Movie(params byte[][] tags)
    {
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
        writer.Write(Encoding.ASCII.GetBytes("FWS")); writer.Write((byte)8); writer.Write((uint)0);
        writer.Write(new byte[] { 8, 0, 0, 24, 1, 0 });
        foreach (var tag in tags) writer.Write(tag);
        var raw = output.ToArray(); BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4), (uint)raw.Length); return raw;
    }
    internal static byte[] Sprite(int id, int frames, params byte[][] timeline)
    {
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
        writer.Write((ushort)id); writer.Write((ushort)frames);
        foreach (var tag in timeline) writer.Write(tag);
        return Tag(39, output.ToArray());
    }
    internal static byte[] Export(int id, string name)
    {
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
        writer.Write((ushort)1); writer.Write((ushort)id); writer.Write(Encoding.ASCII.GetBytes(name + "\0"));
        return Tag(56, output.ToArray());
    }
    internal static byte[] Compress(byte[] raw)
    {
        using var output = new MemoryStream(); output.Write(raw.AsSpan(0, 8));
        using (var zip = new ZLibStream(output, CompressionLevel.Optimal, true)) zip.Write(raw.AsSpan(8));
        var result = output.ToArray(); result[0] = (byte)'C'; return result;
    }
    internal static List<(int Code, byte[] Payload, byte[] Raw)> RootTags(byte[] file)
    {
        int pos = 8 + (5 + 4 * (file[8] >> 3) + 7) / 8 + 4;
        var tags = new List<(int, byte[], byte[])>();
        while (pos < file.Length)
        {
            int start = pos, header = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(pos)); pos += 2;
            int length = header & 63;
            if (length == 63) { length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos))); pos += 4; }
            var payload = file.AsSpan(pos, length).ToArray(); pos += length;
            tags.Add((header >> 6, payload, file.AsSpan(start, pos - start).ToArray()));
            if (header >> 6 == 0) break;
        }
        return tags;
    }
}

public sealed class WearableDraftMovieTests
{
    private static byte[] Label(string name) => DraftSwfFixture.Tag(43, Encoding.ASCII.GetBytes(name + "\0"));
    private static byte[][] Timeline() => [Label("R"), DraftSwfFixture.Tag(26, [6, 1, 0, 4, 0, 0]), DraftSwfFixture.Tag(1, []),
        Label("WR"), DraftSwfFixture.Tag(28, [1, 0]), DraftSwfFixture.Tag(12, [6, 0]), DraftSwfFixture.Tag(1, []),
        Label("WB"), DraftSwfFixture.Tag(1, []), DraftSwfFixture.Tag(0, [])];
    private static byte[][] Globals() => [DraftSwfFixture.Tag(69, [0, 0, 0, 0]),
        DraftSwfFixture.Tag(32, Enumerable.Range(0, 80).Select(i => (byte)i).ToArray(), true),
        DraftSwfFixture.Tag(57, [97, 46, 115, 119, 102, 0, 1, 0, 4, 0, 120, 0]),
        DraftSwfFixture.Tag(71, [98, 46, 115, 119, 102, 0, 1, 0, 1, 0, 5, 0, 121, 0]),
        DraftSwfFixture.Sprite(7, 3, Timeline()), DraftSwfFixture.Export(7, "18_5"),
        DraftSwfFixture.Tag(59, [7, 0, 0])];
    private static byte[] Bank() => DraftSwfFixture.Movie(Globals().Concat(new[] {
        Label("OLD_ROOT"), DraftSwfFixture.Tag(26, [6, 22, 0, 7, 0, 0]), DraftSwfFixture.Tag(12, [7, 0]),
        DraftSwfFixture.Tag(15, [1, 0, 0]), DraftSwfFixture.Tag(86, [0, 0]), DraftSwfFixture.Tag(1, []), DraftSwfFixture.Tag(0, []) }).ToArray());

    [Fact]
    public void Standalone_root_uses_exact_selected_labels_frame_count_actions_and_display_bytes()
    {
        var original = Bank(); var before = original.ToArray();
        var draft = WearableDraftMovie.Build(original, 7);
        Assert.Equal("FWS", Encoding.ASCII.GetString(draft, 0, 3));
        Assert.Equal((uint)draft.Length, BinaryPrimitives.ReadUInt32LittleEndian(draft.AsSpan(4)));
        Assert.Equal(original.AsSpan(8, 4).ToArray(), draft.AsSpan(8, 4).ToArray()); // RECT and frame rate.
        Assert.Equal(3, BinaryPrimitives.ReadUInt16LittleEndian(draft.AsSpan(12)));
        var tags = DraftSwfFixture.RootTags(draft);
        Assert.Equal(Globals().SelectMany(x => x), tags.Take(Globals().Length).SelectMany(x => x.Raw));
        Assert.Equal(Timeline().SelectMany(x => x), tags.Skip(Globals().Length).SelectMany(x => x.Raw));
        var parsed = WearableSwfDocument.Read(draft);
        Assert.Equal(new[] { "R", "WR", "WB" }, parsed.RootLabels);
        Assert.DoesNotContain("OLD_ROOT", parsed.RootLabels);
        Assert.Equal(parsed.RootLabels, parsed.SpriteLabels[7]);
        Assert.Equal((ushort)7, parsed.Exports["18_5"]);
        Assert.Equal(before, original);
    }
    [Fact]
    public void Compressed_source_and_ushort_overload_produce_identical_uncompressed_draft()
    {
        var plain = Bank(); var compressed = DraftSwfFixture.Compress(plain); var saved = compressed.ToArray();
        Assert.Equal(WearableDraftMovie.Build(plain, 7), WearableDraftMovie.Build(compressed, (ushort)7));
        Assert.Equal(saved, compressed);
    }
    [Theory]
    [InlineData(-1)] [InlineData(0)] [InlineData(65536)]
    public void Rejects_invalid_character_ids(int id) => Assert.Throws<ArgumentOutOfRangeException>(() => WearableDraftMovie.Build(Bank(), id));
    [Fact]
    public void Rejects_missing_or_duplicate_selected_sprite()
    {
        Assert.Throws<InvalidDataException>(() => WearableDraftMovie.Build(Bank(), 8));
        var duplicate = DraftSwfFixture.Movie(DraftSwfFixture.Sprite(7, 3, Timeline()), DraftSwfFixture.Sprite(7, 3, Timeline()), DraftSwfFixture.Tag(0, []));
        Assert.Throws<InvalidDataException>(() => WearableDraftMovie.Build(duplicate, 7));
    }
    [Theory]
    [InlineData(69)] [InlineData(72)] [InlineData(82)]
    public void Rejects_AVM2_flag_and_ABC_without_converting(int code)
    {
        var as3 = DraftSwfFixture.Movie(DraftSwfFixture.Tag(code, code == 69 ? [8, 0, 0, 0] : [0]), DraftSwfFixture.Sprite(7, 3, Timeline()), DraftSwfFixture.Tag(0, []));
        var original = as3.ToArray();
        Assert.Throws<InvalidDataException>(() => WearableDraftMovie.Build(as3, 7)); Assert.Equal(original, as3);
    }
    [Fact]
    public void Rejects_ABC_hidden_in_a_nested_sprite()
    {
        var nested = DraftSwfFixture.Sprite(2, 1, DraftSwfFixture.Tag(82, [0]), DraftSwfFixture.Tag(0, []));
        var bank = DraftSwfFixture.Movie(nested, DraftSwfFixture.Sprite(7, 3, Timeline()), DraftSwfFixture.Tag(0, []));
        Assert.Throws<InvalidDataException>(() => WearableDraftMovie.Build(bank, 7));
    }
    [Fact]
    public void Rejects_broken_lengths_and_missing_selected_timeline_end()
    {
        var raw = Bank(); raw[4]++;
        Assert.Throws<InvalidDataException>(() => WearableDraftMovie.Build(raw, 7));
        raw = DraftSwfFixture.Movie(DraftSwfFixture.Sprite(7, 1, Label("R")), DraftSwfFixture.Tag(0, []));
        Assert.Throws<InvalidDataException>(() => WearableDraftMovie.Build(raw, 7));
    }
    [Fact]
    public void Does_not_promote_non_sprite_definition_even_if_its_id_matches()
    {
        var raw = DraftSwfFixture.Movie(DraftSwfFixture.Tag(32, [7, 0, 0, 0]), DraftSwfFixture.Tag(0, []));
        Assert.Throws<InvalidDataException>(() => WearableDraftMovie.Build(raw, 7));
    }
}
