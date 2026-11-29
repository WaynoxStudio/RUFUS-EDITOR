using RufusMapEditor.Domain.Maps;
using RufusMapEditor.LegacyCompatibility.World;

namespace RufusMapEditor.LegacyCompatibility.Tests.World;

public class WorldEditFramingTests
{
    [Fact]
    public void Island_client_guide_matches_fixed_flash_crop_for_all_implemented_maps()
    {
        var ids = Enumerable.Range(31040, 197).Concat(Enumerable.Range(31433, 50));
        foreach (var id in ids)
        {
            var map = new MapDocument { Id = id, Width = 15, Height = 21 };
            var artWidth = id == 31040 ? 780.0 : 795.0;
            var artHeight = id == 31040 ? 546.0 : 567.0;
            foreach (var (w, h) in new[] { (artWidth, artHeight), (780.0, 546.0), (728.0, 520.0) })
            {
                var crop = WorldGeometry.GetFixedClientViewport(map, w, h);
                Assert.True(crop.HasValue);
                var rect = crop.Value;
                // Undo preview scaling and apply the client's fixed camera (0,-108).
                Assert.Equal(0, rect.X / w * artWidth, 8);
                Assert.Equal(0, rect.Y / h * artHeight - 108, 8);
                Assert.Equal(742, rect.Width / w * artWidth, 8);
                Assert.Equal(432, rect.Height / h * artHeight, 8);
                Assert.True(rect.X >= 0 && rect.Y >= 0 &&
                    rect.X + rect.Width <= w && rect.Y + rect.Height <= h);
            }
        }
    }

    [Theory]
    [InlineData(7411, 15, 17)]
    [InlineData(31432, 15, 21)]
    [InlineData(31483, 15, 21)]
    [InlineData(31040, 15, 17)]
    public void Other_maps_have_no_island_crop_guide(int id, int width, int height)
    {
        Assert.Null(WorldGeometry.GetFixedClientViewport(
            new MapDocument { Id = id, Width = width, Height = height }, 728, 520));
    }

    [Theory]
    [InlineData(15, 21, -66, 30)]
    [InlineData(15, 21, -65, 31)]
    [InlineData(15, 17, 14, -55)]
    public void Editing_image_matches_cell_overlay_and_hit_test_rectangle(int width, int height, int x, int y)
    {
        var map = new MapDocument { Width = width, Height = height };
        var native = WorldGeometry.GetMapRect(x, y, map, true);
        var editing = WorldGeometry.GetDisplayRect(x, y, map, true, true, true);
        Assert.Equal(native, editing);
        Assert.Equal(WorldGeometry.GetSlotRect(x, y, true),
            WorldGeometry.GetDisplayRect(x, y, map, true, true, false));
        var hit = WorldGeometry.HitTestWorldCell(editing.X + editing.Width / 2.0,
            editing.Y + editing.Height / 2.0, new[] { (x, y, map) }, true);
        Assert.True(hit.HasValue);
        Assert.Equal((x, y), hit.Value);
    }
}
