using RufusMapEditor.LegacyCompatibility.Gfx;
using RufusMapEditor.LegacyCompatibility.Portable;
using RufusMapEditor.LegacyCompatibility.Tests.Support;

namespace RufusMapEditor.LegacyCompatibility.Tests.Portable;

public sealed class MasterLibraryTests
{
    [Fact]
    public void Repo_master_library_exists()
    {
        var root = RufusTestPaths.ResolveMasterLibrary();
        Assert.NotNull(root);
        Assert.True(Directory.Exists(Path.Combine(root!, "Images", "grounds")));
        Assert.True(Directory.Exists(Path.Combine(root, "Images", "objects")));
        Assert.True(File.Exists(Path.Combine(root, "XML", "grounds.xml")));
    }

    [Fact]
    public void Master_graphics_match_integrated_20261130_snapshot()
    {
        var root = RufusTestPaths.ResolveMasterLibrary();
        if (root is null) return;

        var backgrounds = CountImageFiles(Path.Combine(root, "Images", "backgrounds"));
        var grounds = CountImageFiles(Path.Combine(root, "Images", "grounds"));
        var objects = CountImageFiles(Path.Combine(root, "Images", "objects"));
        var groundIds = CountUniqueIds(Path.Combine(root, "Images", "grounds"));
        var objectIds = CountUniqueIds(Path.Combine(root, "Images", "objects"));
        // Maps is a local workspace with user-enabled 14-day retention.
        // Its lifecycle is verified in MapLibraryRetentionTests, not frozen to a historical count.

        // Integration of db1499a and Alex 715ee5a preserves existing assets and adds his delivery.
        Assert.Equal(98, backgrounds);
        Assert.Equal(569, grounds);
        Assert.Equal(11014, objects);
        Assert.Equal(568, groundIds);
        Assert.Equal(10760, objectIds);
    }

    [Fact]
    public void Sibling_library_resolution_prefers_executable_directory()
    {
        var sibling = PortableLibraryPaths.GetSiblingLibraryPath();
        Assert.EndsWith("Library", sibling, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GfxId_374_resolves_differently_in_master_library()
    {
        var root = RufusTestPaths.ResolveMasterLibrary();
        if (root is null) return;

        var built = AstriaGfxCatalogBuilder.Build(root);
        Assert.True(built.Catalog.TryGet(Domain.Gfx.GfxCategory.Ground, 374, out var g));
        Assert.True(built.Catalog.TryGet(Domain.Gfx.GfxCategory.Object, 374, out var o));
        Assert.NotEqual(g!.FilePath, o!.FilePath, StringComparer.OrdinalIgnoreCase);
    }

    private static int CountImageFiles(string dir) =>
        Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                .Count(f => AstriaGfxLibraryLayout.SupportedExtensions.Contains(Path.GetExtension(f)))
            : 0;

    private static int CountUniqueIds(string dir)
    {
        var ids = new HashSet<int>();
        if (!Directory.Exists(dir)) return 0;
        foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
        {
            if (!AstriaGfxLibraryLayout.SupportedExtensions.Contains(Path.GetExtension(file))) continue;
            if (int.TryParse(Path.GetFileNameWithoutExtension(file), out var id))
                ids.Add(id);
        }
        return ids.Count;
    }
}
