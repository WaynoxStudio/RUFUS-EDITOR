using System.Text.Json;

namespace RufusMapEditor.LegacyCompatibility.Scene20;

/// <summary>One map-local graphical binding; movement and other cell fields are preserved.</summary>
public sealed record Scene20NativeSlot(int Cell, int Layer, int GfxId, JsonElement Before, JsonElement After)
{
    public static Scene20NativeSlot? Prepare(Scene20Document document, int cell, int layer)
    {
        if (document.NativeCells.Count == 0) return null;
        if (document.NativeCells.Count != 595 || cell < 0 || cell >= 595 || layer is not (1 or 2))
            throw new InvalidDataException("Celda o capa inválida para el mapa importado.");
        var field = "object" + layer;
        var before = document.NativeCells[cell];
        var gfx = before.GetProperty(field).GetInt32();
        if (gfx == 0)
        {
            var occupied = document.NativeCells.SelectMany(c => new[] {
                c.GetProperty("object1").GetInt32(), c.GetProperty("object2").GetInt32() }).ToHashSet();
            var preferred = cell + 1 + (layer == 2 ? 595 : 0);
            gfx = !occupied.Contains(preferred) ? preferred
                : Enumerable.Range(1, 16383).FirstOrDefault(id => !occupied.Contains(id));
            if (gfx == 0) throw new InvalidDataException("No quedan enlaces gráficos libres en este mapa.");
        }
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(before.GetRawText())!;
        values[field] = JsonSerializer.SerializeToElement(gfx);
        return new(cell, layer, gfx, before, JsonSerializer.SerializeToElement(values));
    }
    public void Apply(Scene20Document document) => document.NativeCells[Cell] = After;
    public void Undo(Scene20Document document) => document.NativeCells[Cell] = Before;
    public static Scene20NativeSlot? ClearLastPiece(Scene20Document document, Scene20Piece piece)
    {
        if (document.NativeCells.Count == 0 || piece.NativeCell is not int cell || piece.NativeGfxId is not int gfx)
            return null;
        var layer = piece.Layer <= 0 ? 1 : 2;
        if (document.Pieces.Any(p => !ReferenceEquals(p, piece) && p.NativeCell == cell
            && (p.Layer <= 0 ? 1 : 2) == layer)) return null;
        var before = document.NativeCells[cell];
        var field = "object" + layer;
        if (before.GetProperty(field).GetInt32() != gfx) return null;
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(before.GetRawText())!;
        values[field] = JsonSerializer.SerializeToElement(0);
        return new(cell, layer, 0, before, JsonSerializer.SerializeToElement(values));
    }
}
