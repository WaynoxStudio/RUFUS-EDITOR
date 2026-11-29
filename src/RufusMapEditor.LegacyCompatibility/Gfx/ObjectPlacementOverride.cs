using System.Text.Json;
using RufusMapEditor.Domain.Gfx;

namespace RufusMapEditor.LegacyCompatibility.Gfx;

public sealed record ObjectPlacementOverride(
    int AnchorX, int AnchorY, int OffsetX, int OffsetY, double Angle,
    int RenderAnchorX, int RenderAnchorY, int Width, int Height, Guid Revision)
{
    public static string ProfilePath(string root, int id) =>
        Path.Combine(root, "XML", "ObjectPlacements", $"{id}.json");

    public string ImagePath(string root, int id) =>
        Path.Combine(root, "XML", "ObjectPlacements", $"{id}-{Revision:N}.png");

    public static ObjectPlacementOverride? Read(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<ObjectPlacementOverride>(File.ReadAllText(path)) : null;

    internal static void Apply(string root, Dictionary<int, GfxResource> objects, List<GfxCatalogIssue> issues)
    {
        var directory = Path.GetDirectoryName(ProfilePath(root, 0))!;
        if (!Directory.Exists(directory))
            return;

        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(path), out var id)
                || !objects.TryGetValue(id, out var source))
                continue;

            try
            {
                var profile = Read(path);
                if (profile is null || profile.Width <= 0 || profile.Height <= 0)
                    throw new InvalidDataException("Perfil de colocación inválido.");
                var image = profile.ImagePath(root, id);
                var pixels = GfxImageDimensions.TryRead(image)
                    ?? throw new InvalidDataException("Falta la imagen correspondiente al perfil.");
                objects[id] = new GfxResource
                {
                    Id = id, Category = GfxCategory.Object, Folder = source.Folder,
                    FilePath = image, Extension = ".png",
                    PixelWidth = pixels.Width, PixelHeight = pixels.Height,
                    LogicalWidth = profile.Width, LogicalHeight = profile.Height,
                    Anchor = new GfxAnchor(profile.RenderAnchorX, profile.RenderAnchorY),
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                issues.Add(new GfxCatalogIssue
                {
                    Severity = GfxIssueSeverity.Warning, Code = GfxIssueCode.UnreadableFile,
                    Category = GfxCategory.Object, GfxId = id, Path = path, Message = ex.Message,
                });
            }
        }
    }
}

