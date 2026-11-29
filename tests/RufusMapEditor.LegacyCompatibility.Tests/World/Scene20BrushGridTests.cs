using RufusMapEditor.Domain.Gfx;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.LegacyCompatibility.World;
using RufusMapEditor.Rendering;

namespace RufusMapEditor.LegacyCompatibility.Tests.World;

public class Scene20BrushGridTests
{
    [Theory]
    [InlineData(7411)]
    [InlineData(31040)]
    [InlineData(31432)]
    [InlineData(31483)]
    public void Other_previews_keep_their_existing_canvas(int id)
    {
        var map = new MapDocument { Id = id, Width = 15, Height = 21 };
        Assert.False(WorldGeometry.UsesScene20GridPreview(map));
        Assert.Null(WorldGeometry.GetScene20PreviewCrop(map, 780, 546));
    }

    [Fact]
    public void Final_stamp_matches_preview_bounds_and_anchor_for_edges_flips_and_rotations()
    {
        var resource = new GfxResource { Id = 1, Category = GfxCategory.Object,
            FilePath = "memory.png", Folder = "", Extension = ".png", Anchor = new GfxAnchor(57, -8) };
        var tester = new IsoHitTester(15, 21);
        foreach (var cell in new[] { 0, 14, 15, 28, 29, 100, 289, 566, 579, 594 })
        foreach (var flip in new[] { false, true })
        foreach (var rotation in Enumerable.Range(0, 4))
        foreach (var isObject in new[] { false, true })
        {
            Assert.True(GfxPlacementPipeline.TryBuild(15, 21, cell, resource, 63, 91,
                flip, rotation, isObject, out var preview));
            Assert.True(tester.TryGetCellCornersInHitSpace(cell, out var corners));
            var center = IsoGeometry.GetCellCenter(corners);
            var placed = Scene20BrushPlacement.FromPreview(preview, center.X, center.Y);
            Assert.Equal(preview.DrawXHit, placed.X * 52 / 53, 8);
            Assert.Equal(preview.DrawYHit, placed.Y * 26 / 27, 8);
            Assert.Equal(preview.DrawWidth, placed.Width * 52 / 53, 8);
            Assert.Equal(preview.DrawHeight, placed.Height * 26 / 27, 8);
            Assert.Equal(center.X, (placed.X + placed.AnchorX) * 52 / 53, 8);
            Assert.Equal(center.Y, (placed.Y + placed.AnchorY) * 26 / 27, 8);
        }
    }

    [Theory]
    [InlineData(31041)]
    [InlineData(31148)]
    [InlineData(31448)]
    [InlineData(31453)]
    public void World_preview_uses_grid_extent_and_client_guide_uses_same_space(int id)
    {
        var map = new MapDocument { Id = id, Width = 15, Height = 21 };
        Assert.Equal((728, 520), WorldGeometry.GetScene20PreviewCrop(map, 780, 546));
        Assert.Null(WorldGeometry.GetScene20PreviewCrop(map, 728, 520));
        var visible = WorldGeometry.GetFixedClientViewport(map, 728, 520, playablePreview: true);
        Assert.Equal((0.0, 104.0, 728.0, 416.0), visible);
        var tester = new IsoHitTester(15, 21);
        for (var cell = 0; cell < 595; cell++)
        {
            Assert.True(tester.TryGetCellCornersInHitSpace(cell, out var corners));
            var center = IsoGeometry.GetCellCenter(corners);
            var nativeX = center.X * 53 / 52;
            var nativeY = center.Y * 27 / 26;
            Assert.Equal(cell, tester.HitTest(nativeX * 52 / 53, nativeY * 26 / 27));
        }
    }
}
