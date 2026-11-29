using RufusMapEditor.Domain.World;
using RufusMapEditor.LegacyCompatibility.MapData;

namespace RufusMapEditor.LegacyCompatibility.World;

public sealed record WorldEdgeMap(int MapId, int X, int Y, int Width, int Height, string MapData);
public sealed record WorldEdgeLink(int MapId, int Direction, int NeighborId)
{
    public string Side => new[] { "Arriba", "Derecha", "Abajo", "Izquierda" }[Direction];
}
public sealed record WorldEdgePlan(string WorldId, IReadOnlyList<WorldEdgeMap> Maps, IReadOnlyList<WorldEdgeLink> Links);

public static class WorldEdgePlanner
{
    private static readonly (int X, int Y)[] Offsets = [(0, -1), (1, 0), (0, 1), (-1, 0)];

    public static WorldEdgePlan Build(WorldDocument world, IReadOnlyCollection<string> selectedKeys)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (string.IsNullOrWhiteSpace(world.WorldId) || world.WorldId.Length > 80)
            throw new InvalidOperationException("El mundo necesita un identificador válido.");
        var selected = selectedKeys.ToHashSet(StringComparer.Ordinal);
        var maps = new List<WorldEdgeMap>();
        foreach (var key in selected)
        {
            if (!world.Documents.TryGetValue(key, out var entry))
                throw new InvalidOperationException("Un mapa seleccionado ya no está en el mundo.");
            var placements = world.Placements.Where(p => p.DocumentKey == key).ToArray();
            if (placements.Length != 1)
                throw new InvalidOperationException($"Coloca una sola vez el mapa {entry.Document.Id} en Mundo.");
            var map = entry.Document;
            if (map.Outdoor != true)
                throw new InvalidOperationException($"El mapa {map.Id} necesita estar definido como exterior.");
            if (map.Id <= 0 || map.Id > short.MaxValue || map.Width < 2 || map.Height < 2 ||
                map.Cells.Count != Domain.Maps.MapGeometry.CellCount(map.Width, map.Height))
                throw new InvalidOperationException($"El mapa {map.Id} tiene un ID o una geometría incompatible con el servidor.");
            maps.Add(new(map.Id, placements[0].WorldX, placements[0].WorldY, map.Width, map.Height,
                MapDataCodec.EncodeMap(map.Cells.ToArray())));
        }
        if (maps.Select(m => m.MapId).Distinct().Count() != maps.Count)
            throw new InvalidOperationException("Hay varias copias del mismo Map ID seleccionadas.");
        if (maps.Select(m => (m.X, m.Y)).Distinct().Count() != maps.Count)
            throw new InvalidOperationException("Hay exteriores seleccionados en las mismas coordenadas. Excluye la copia que no corresponde.");
        var grid = maps.ToDictionary(m => (m.X, m.Y));
        var links = new List<WorldEdgeLink>();
        foreach (var map in maps.OrderBy(m => m.MapId))
        for (var direction = 0; direction < Offsets.Length; direction++)
        {
            var offset = Offsets[direction];
            if (grid.TryGetValue((map.X + offset.X, map.Y + offset.Y), out var neighbor))
                links.Add(new(map.MapId, direction, neighbor.MapId));
        }
        return new(world.WorldId, maps, links);
    }
}
