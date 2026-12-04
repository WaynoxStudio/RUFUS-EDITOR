using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace RufusMapEditor.LegacyCompatibility.Wearables;

/// <summary>One original ExportAssets row, retained in file order even when its alias is ambiguous.</summary>
public sealed record WearableExportBinding(string Name, ushort CharacterId, int TagIndex, int EntryIndex);

/// <summary>Bounded metadata reader. Never executes scripts or decodes shape payloads.</summary>
public sealed class WearableSwfDocument
{
    public const int MaxBytes = 256 * 1024 * 1024;
    public byte Version { get; private init; }
    public string Sha256 { get; private init; } = "";
    /// <summary>Only aliases resolving to one distinct character ID. Conflicts never discard the rest of a bank.</summary>
    public IReadOnlyList<WearableExportBinding> RawExportBindings { get; private init; } = [];
    public IReadOnlyList<string> AmbiguousExportNames { get; private init; } = [];
    public IReadOnlyList<string> Warnings { get; private init; } = [];
    public IReadOnlyDictionary<string, ushort> Exports { get; private init; } = new Dictionary<string, ushort>();
    public IReadOnlyDictionary<ushort, IReadOnlyList<string>> SpriteLabels { get; private init; } = new Dictionary<ushort, IReadOnlyList<string>>();
    public IReadOnlyList<string> RootLabels { get; private init; } = [];
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static WearableSwfDocument Read(byte[] file)
    {
        if (file.Length < 12 || file.Length > MaxBytes || file[1] != 'W' || file[2] != 'S' || (file[0] != 'F' && file[0] != 'C'))
            throw new InvalidDataException("SWF FWS/CWS inválido o demasiado grande.");
        uint declared = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        if (declared < 12 || declared > MaxBytes) throw new InvalidDataException("Longitud SWF inválida.");
        byte[] body;
        if (file[0] == 'F') body = file[8..];
        else
        {
            using var input = new MemoryStream(file, 8, file.Length - 8, false);
            using var zip = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var chunk = new byte[65536]; int read;
            while ((read = zip.Read(chunk)) > 0)
            {
                if (output.Length + read > declared - 8) throw new InvalidDataException("SWF descomprimido excede cabecera.");
                output.Write(chunk, 0, read);
            }
            body = output.ToArray();
        }
        if (body.Length != declared - 8) throw new InvalidDataException("Longitud SWF no coincide.");
        int rectBytes = (5 + 4 * (body[0] >> 3) + 7) / 8;
        int start = checked(rectBytes + 4);
        if (start > body.Length) throw new InvalidDataException("Cabecera de película truncada.");
        var exports = new Dictionary<string, ushort>(StringComparer.Ordinal);
        var rawBindings = new List<WearableExportBinding>();
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        int tagIndex = 0;
        var labels = new Dictionary<ushort, IReadOnlyList<string>>();
        var root = new List<string>();
        ReadTimeline(body.AsMemory(start), root, (code, data) =>
        {
            int currentTagIndex = tagIndex++;
            if (code == 56)
            {
                var span = data.Span;
                if (span.Length < 2) throw new InvalidDataException("ExportAssets truncado.");
                int count = BinaryPrimitives.ReadUInt16LittleEndian(span); int pos = 2;
                for (int i = 0; i < count; i++)
                {
                    if (pos + 2 > span.Length) throw new InvalidDataException("Export truncado.");
                    ushort id = BinaryPrimitives.ReadUInt16LittleEndian(span[pos..]); pos += 2;
                    string name = ReadString(span, ref pos);
                    rawBindings.Add(new(name, id, currentTagIndex, i));
                    // No first/last-wins assumption: preserve every raw binding and omit only
                    // the conflicting alias. Repeating the same target is unambiguous.
                    if (ambiguous.Contains(name)) continue;
                    if (exports.TryGetValue(name, out ushort previous) && previous != id)
                    {
                        exports.Remove(name);
                        ambiguous.Add(name);
                    }
                    else exports.TryAdd(name, id);
                }
            }
            else if (code == 39)
            {
                if (data.Length < 4) throw new InvalidDataException("DefineSprite truncado.");
                ushort id = BinaryPrimitives.ReadUInt16LittleEndian(data.Span);
                var frames = new List<string>();
                ReadTimeline(data[4..], frames, null);
                if (!labels.TryAdd(id, frames.AsReadOnly())) throw new InvalidDataException("Sprite duplicado.");
            }
        });
        var warnings = rawBindings.GroupBy(b => b.Name, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => ambiguous.Contains(g.Key)
                ? $"Alias exportado ambiguo '{g.Key}': {g.Count()} entradas, varios CharacterId. Sólo se omite este alias; el banco se conserva."
                : $"Alias exportado repetido '{g.Key}': {g.Count()} entradas para CharacterId {g.First().CharacterId}; se conserva su único destino.")
            .ToArray();
        return new WearableSwfDocument
        {
            Version = file[3], Sha256 = Hash(file), Exports = exports, SpriteLabels = labels, RootLabels = root.AsReadOnly(),
            RawExportBindings = rawBindings.AsReadOnly(), AmbiguousExportNames = Array.AsReadOnly(ambiguous.Order(StringComparer.Ordinal).ToArray()),
            Warnings = Array.AsReadOnly(warnings),
        };
    }

    private static string ReadString(ReadOnlySpan<byte> data, ref int pos)
    {
        int length = data[pos..].IndexOf((byte)0);
        if (length < 0 || length > 4096) throw new InvalidDataException("Cadena SWF sin terminador.");
        string value = Encoding.UTF8.GetString(data.Slice(pos, length)); pos += length + 1; return value;
    }

    private static void ReadTimeline(ReadOnlyMemory<byte> memory, List<string> labels, Action<int, ReadOnlyMemory<byte>>? visitor)
    {
        int pos = 0, tags = 0;
        while (pos < memory.Length)
        {
            if (++tags > 1_000_000 || pos + 2 > memory.Length) throw new InvalidDataException("Timeline SWF inválida.");
            int header = BinaryPrimitives.ReadUInt16LittleEndian(memory.Span[pos..]); pos += 2;
            int code = header >> 6, length = header & 63;
            if (length == 63)
            {
                if (pos + 4 > memory.Length) throw new InvalidDataException("Tag truncado.");
                uint large = BinaryPrimitives.ReadUInt32LittleEndian(memory.Span[pos..]); pos += 4;
                if (large > MaxBytes) throw new InvalidDataException("Tag demasiado grande.");
                length = (int)large;
            }
            if (length > memory.Length - pos) throw new InvalidDataException("Tag fuera de límites.");
            var payload = memory.Slice(pos, length); pos += length;
            if (code == 43) { int p = 0; labels.Add(ReadString(payload.Span, ref p)); }
            visitor?.Invoke(code, payload);
            if (code == 0) return;
        }
        throw new InvalidDataException("Timeline sin End.");
    }
}
