using System.Text.Json;
using RufusMapEditor.Domain.Gfx;

namespace RufusMapEditor.LegacyCompatibility.Gfx;

/// <summary>Placement aliases resolve to one shared image; only canonical assets enter the palette.</summary>
public static class Imported20Catalog
{
    public const string InternalFolder = "__Import20_Internal";
    public static bool IsInternal(GfxResource resource) => resource.Folder == InternalFolder;

    internal static void Apply(string root, Dictionary<int, GfxResource> objects)
    {
        var path = Path.Combine(root, "Dofus20", "catalog.json");
        if (!File.Exists(path)) return;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var data = doc.RootElement;
        if (data.GetProperty("version").GetInt32() != 1)
            throw new InvalidDataException("Versión de biblioteca DOFUS 2 no compatible.");
        var assets = data.GetProperty("assets");
        var fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        foreach (var alias in data.GetProperty("aliases").EnumerateObject())
        {
            var id = int.Parse(alias.Name, System.Globalization.CultureInfo.InvariantCulture);
            var asset = assets.GetProperty(alias.Value.GetProperty("asset").GetString()!);
            var file = Path.GetFullPath(Path.Combine(root, asset.GetProperty("preview").GetString()!));
            if (!file.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                throw new InvalidDataException($"Recurso DOFUS 2 ausente o fuera de la biblioteca: {id}");
            var size = GfxImageDimensions.TryRead(file);
            objects[id] = new GfxResource
            {
                Id = id, Category = GfxCategory.Object, FilePath = file,
                Folder = InternalFolder, Extension = Path.GetExtension(file),
                PixelWidth = size?.Width, PixelHeight = size?.Height,
            };
        }
    }
}
