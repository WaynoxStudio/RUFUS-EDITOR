using System.Buffers.Binary;
using System.IO.Compression;

namespace RufusMapEditor.LegacyCompatibility.Wearables;

/// <summary>
/// Builds an AVM1 authoring movie in RAM. Definitions keep their original IDs
/// and bytes; the selected DefineSprite timeline becomes the new root timeline.
/// No matrices, labels, shapes, scripts or source-bank bytes are rewritten.
/// </summary>
public static class WearableDraftMovie
{
    private readonly record struct Tag(int Code, int Start, int Payload, int Length, int End);

    public static byte[] Build(byte[] bank, ushort characterId) => Build(bank, (int)characterId);

    public static byte[] Build(byte[] bank, int characterId)
    {
        ArgumentNullException.ThrowIfNull(bank);
        if (characterId is <= 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(characterId), "El ID de sprite debe estar entre 1 y 65535.");
        var body = Unpack(bank);
        int rectLength = (5 + 4 * (body[0] >> 3) + 7) / 8;
        int headerLength = checked(rectLength + 4);
        if (headerLength > body.Length) throw new InvalidDataException("Cabecera SWF truncada.");
        var tags = ReadTags(body, headerLength, body.Length);
        ValidateAvm1(body, tags, 0);
        Tag? selected = null;
        foreach (var tag in tags)
        {
            if (tag.Code != 39) continue;
            if (tag.Length < 4) throw new InvalidDataException("DefineSprite truncado.");
            if (BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(tag.Payload)) != characterId) continue;
            if (selected is not null) throw new InvalidDataException("El ID de sprite está duplicado.");
            selected = tag;
        }
        if (selected is not { } sprite)
            throw new InvalidDataException("El banco no contiene el DefineSprite seleccionado.");
        ushort frames = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(sprite.Payload + 2));
        if (frames == 0) throw new InvalidDataException("El sprite no declara fotogramas.");
        // Validate framing without interpreting or replacing selected frame actions.
        _ = ReadTags(body, sprite.Payload + 4, sprite.End);
        using var output = new MemoryStream();
        output.Write(new byte[] { (byte)'F', (byte)'W', (byte)'S', bank[3], 0, 0, 0, 0 });
        output.Write(body.AsSpan(0, headerLength - 2)); // Original RECT and frame rate.
        Span<byte> count = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(count, frames);
        output.Write(count);
        foreach (var tag in tags)
        {
            // These tags belong to the OLD root playback, not to the dictionary.
            // DoInitAction (59), imports, exports and the original DefineSprite
            // remain unchanged so dictionary references keep their identity.
            if (!IsRootPlayback(tag.Code))
                output.Write(body.AsSpan(tag.Start, tag.End - tag.Start));
        }
        output.Write(body.AsSpan(sprite.Payload + 4, sprite.Length - 4));
        if (output.Length > WearableSwfDocument.MaxBytes)
            throw new InvalidDataException("El borrador excede el límite de tamaño SWF.");
        var result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), checked((uint)result.Length));
        return result;
    }

    private static bool IsRootPlayback(int code) => code is
        0 or 1 or 4 or 5 or 12 or 15 or 18 or 19 or 26 or 28 or 43 or 45 or 61 or 70 or 86 or 89 or 94;

    private static byte[] Unpack(byte[] bank)
    {
        if (bank.Length < 12 || bank.Length > WearableSwfDocument.MaxBytes
            || bank[1] != 'W' || bank[2] != 'S' || (bank[0] != 'F' && bank[0] != 'C'))
            throw new InvalidDataException("Se requiere un banco FWS/CWS válido y acotado.");
        uint declared = BinaryPrimitives.ReadUInt32LittleEndian(bank.AsSpan(4));
        if (declared < 12 || declared > WearableSwfDocument.MaxBytes)
            throw new InvalidDataException("Longitud SWF inválida.");
        if (bank[0] == 'F')
        {
            if (bank.Length != declared) throw new InvalidDataException("La longitud FWS no coincide.");
            return bank[8..];
        }
        using var input = new MemoryStream(bank, 8, bank.Length - 8, false);
        using var zip = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var chunk = new byte[65536];
        int read;
        while ((read = zip.Read(chunk)) != 0)
        {
            if (output.Length + read > declared - 8)
                throw new InvalidDataException("El contenido CWS excede su cabecera.");
            output.Write(chunk, 0, read);
        }
        if (output.Length != declared - 8) throw new InvalidDataException("La longitud CWS no coincide.");
        return output.ToArray();
    }

    private static List<Tag> ReadTags(byte[] body, int start, int limit)
    {
        var tags = new List<Tag>();
        int position = start;
        while (position < limit)
        {
            int offset = position;
            if (tags.Count >= 1_000_000 || limit - position < 2)
                throw new InvalidDataException("Timeline truncado o demasiado grande.");
            ushort header = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(position));
            position += 2;
            int code = header >> 6;
            uint length = (uint)(header & 63);
            if (length == 63)
            {
                if (limit - position < 4) throw new InvalidDataException("Cabecera de tag truncada.");
                length = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(position));
                position += 4;
            }
            if (length > (uint)(limit - position)) throw new InvalidDataException("Tag fuera del timeline.");
            int end = position + (int)length;
            tags.Add(new Tag(code, offset, position, (int)length, end));
            position = end;
            if (code != 0) continue;
            if (length != 0 || body.AsSpan(end, limit - end).IndexOfAnyExcept((byte)0) >= 0)
                throw new InvalidDataException("Datos inesperados después de End.");
            return tags;
        }
        throw new InvalidDataException("Timeline sin End.");
    }

    private static void ValidateAvm1(byte[] body, IReadOnlyList<Tag> tags, int depth)
    {
        if (depth > 256) throw new InvalidDataException("Anidamiento SWF excesivo.");
        foreach (var tag in tags)
        {
            if (tag.Code is 72 or 82) throw new InvalidDataException("El borrador no convierte ActionScript 3.");
            if (tag.Code == 69)
            {
                if (tag.Length != 4) throw new InvalidDataException("FileAttributes inválido.");
                if ((BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(tag.Payload)) & 8) != 0)
                    throw new InvalidDataException("El borrador requiere AVM1, no ActionScript 3.");
            }
            if (tag.Code == 39)
            {
                if (tag.Length < 4) throw new InvalidDataException("DefineSprite truncado.");
                ValidateAvm1(body, ReadTags(body, tag.Payload + 4, tag.End), depth + 1);
            }
        }
    }
}
