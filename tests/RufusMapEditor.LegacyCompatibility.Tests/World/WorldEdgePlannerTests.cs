using RufusMapEditor.Domain.Maps;
using RufusMapEditor.Domain.World;
using RufusMapEditor.LegacyCompatibility.World;

namespace RufusMapEditor.LegacyCompatibility.Tests.World;

public sealed class WorldEdgePlannerTests
{
    private static void Add(WorldDocument world, string key, int id, int x, int y, bool? outdoor = true)
    {
        world.Documents[key] = new WorldMapEntry
        {
            Key = key,
            Document = new MapDocument
            {
                Id = id, Outdoor = outdoor, Width = 15, Height = 17,
                Cells = Enumerable.Range(0, MapGeometry.CellCount(15, 17)).Select(_ => new CellData()).ToList()
            }
        };
        world.Placements.Add(new WorldMapPlacement { DocumentKey = key, WorldX = x, WorldY = y });
    }

    [Fact]
    public void Grid_creates_24_directed_edges_and_ignores_unselected_house_at_same_coordinate()
    {
        var world = new WorldDocument();
        for (var y = 0; y < 3; y++)
        for (var x = 0; x < 3; x++) Add(world, $"{x}-{y}", 500 + y * 3 + x, x, y);
        var keys = world.Documents.Keys.ToArray();
        Add(world, "house", 1600, 1, 1, false);
        var plan = WorldEdgePlanner.Build(world, keys);
        Assert.Equal(24, plan.Links.Count);
        Assert.DoesNotContain(plan.Links, link => link.MapId == 1600 || link.NeighborId == 1600);
        Assert.All(plan.Links, link => Assert.Contains(plan.Links,
            reverse => reverse.MapId == link.NeighborId && reverse.Direction == (link.Direction + 2) % 4 && reverse.NeighborId == link.MapId));
    }

    [Fact]
    public void Duplicate_exterior_coordinate_is_rejected()
    {
        var world = new WorldDocument();
        Add(world, "a", 545, 1, 6);
        Add(world, "copy", 10351, 1, 6);
        Assert.Throws<InvalidOperationException>(() => WorldEdgePlanner.Build(world, ["a", "copy"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void Indoor_or_unclassified_map_requires_explicit_exterior_metadata(bool? outdoor)
    {
        var world = new WorldDocument();
        Add(world, "a", 545, 1, 6, outdoor);
        Assert.Throws<InvalidOperationException>(() => WorldEdgePlanner.Build(world, ["a"]));
    }

    [Fact]
    public void Selection_survives_world_save_and_legacy_files_keep_null_default()
    {
        var world = new WorldDocument { EdgeMapKeys = ["a"] };
        Add(world, "a", 545, 1, 6);
        var saved = RufworldSerializer.Deserialize(RufworldSerializer.Serialize(RufworldSerializer.FromWorld(world)));
        Assert.Equal(2, saved.FormatVersion);
        Assert.Equal(["a"], RufworldSerializer.ToWorld(saved).EdgeMapKeys);
        Assert.Null(RufworldSerializer.ToWorld(new RufworldFileDto { FormatVersion = 1 }).EdgeMapKeys);
        Assert.Equal(1, RufworldSerializer.FromWorld(new WorldDocument()).FormatVersion);
        world.EdgeMapKeys = [];
        Assert.Empty(RufworldSerializer.ToWorld(RufworldSerializer.FromWorld(world)).EdgeMapKeys!);
    }
}
