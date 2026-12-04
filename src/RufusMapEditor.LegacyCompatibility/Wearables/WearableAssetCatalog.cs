namespace RufusMapEditor.LegacyCompatibility.Wearables;

public sealed record WearableAssetIdentity(string BankRelativePath, string BankSha256, string ExportName, string? SourceFilePath = null);
public sealed record WearableAsset(WearableAssetIdentity Identity, ushort CharacterId, IReadOnlyList<string> AnimationLabels)
{
    public string DisplayName { get; init; } = WearableNameCatalog.FallbackName(Identity.ExportName);
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public IReadOnlyList<int> ItemIds { get; init; } = [];
    public IReadOnlyList<WearableNameSource> NameSources { get; init; } = [];
    public string SearchText => string.Join(" ", new[] { DisplayName, Identity.ExportName, Identity.BankRelativePath }.Concat(Aliases).Concat(ItemIds.Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
}
public sealed record WearableBody(int BodyGfx, string RelativePath, string Sha256, IReadOnlyList<string> AnimationLabels)
{
    public string DisplayName { get; init; } = BodyGfx.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
public sealed record WearableCatalogSnapshot(IReadOnlyList<WearableAsset> Assets, IReadOnlyList<WearableBody> Bodies, IReadOnlyList<string> Issues)
{
    /// <summary>All candidates are retained: multiple banks require explicit user choice.</summary>
    public IReadOnlyList<WearableAsset> Find(string exportName) => Assets.Where(a => a.Identity.ExportName == exportName).ToArray();
}

public static class WearableAssetCatalog
{
    private static readonly HashSet<int> Supported = [16, 17, 18, 131, 134];
    public static WearableCatalogSnapshot Scan(string clipsRoot, CancellationToken cancellationToken = default)
    {
        var assets = new List<WearableAsset>(); var bodies = new List<WearableBody>(); var issues = new List<string>();
        string root = Path.GetFullPath(clipsRoot);
        ValidateReadPath(root, root);
        string sprites = Path.Combine(root, "sprites");
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        string accessories = Path.Combine(sprites, "accessories");
        if (Directory.Exists(accessories))
            foreach (string path in Directory.EnumerateFiles(accessories, "*.swf", options).Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    ValidateReadPath(root, path);
                    if (new FileInfo(path).Length > WearableSwfDocument.MaxBytes) throw new InvalidDataException("SWF demasiado grande.");
                    var doc = WearableSwfDocument.Read(File.ReadAllBytes(path));
                    foreach (string warning in doc.Warnings) issues.Add(Path.GetRelativePath(root, path) + ": " + warning);
                    string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                    foreach (var (name, cid) in doc.Exports)
                    {
                        string[] parts = name.Split('_');
                        if (parts.Length != 2 || !int.TryParse(parts[0], out int type) || !Supported.Contains(type) || !int.TryParse(parts[1], out int id) || id <= 0) continue;
                        assets.Add(new(new(relative, doc.Sha256, name), cid, doc.SpriteLabels.GetValueOrDefault(cid) ?? []));
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { issues.Add(Path.GetRelativePath(root, path) + ": " + ex.Message); }
            }
        if (Directory.Exists(sprites))
            foreach (string path in Directory.EnumerateFiles(sprites, "*.swf", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!int.TryParse(Path.GetFileNameWithoutExtension(path), out int id) || id <= 0) continue;
                try
                {
                    ValidateReadPath(root, path);
                    if (new FileInfo(path).Length > WearableSwfDocument.MaxBytes) throw new InvalidDataException("SWF demasiado grande.");
                    var doc = WearableSwfDocument.Read(File.ReadAllBytes(path));
                    foreach (string warning in doc.Warnings) issues.Add(Path.GetRelativePath(root, path) + ": " + warning);
                    // Exported animation names are not replaced by a fixed list of static poses.
                    var labels = doc.Exports.Keys.ToArray();
                    bodies.Add(new(id, Path.GetRelativePath(root, path).Replace('\\', '/'), doc.Sha256, labels));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { issues.Add(Path.GetRelativePath(root, path) + ": " + ex.Message); }
            }
        return new(assets.AsReadOnly(), bodies.AsReadOnly(), issues.AsReadOnly());
    }

    public static void ValidateReadPath(string clipsRoot, string sourcePath)
    {
        string root = Path.GetFullPath(clipsRoot), full = Path.GetFullPath(sourcePath);
        string relative = Path.GetRelativePath(root, full);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new IOException("Fuente fuera de clips.");
        if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException("La fuente no existe.", full);
        for (FileSystemInfo? entry = File.Exists(full) ? new FileInfo(full) : new DirectoryInfo(full); entry is not null; entry = entry is FileInfo file ? file.Directory : ((DirectoryInfo)entry).Parent)
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("No se admiten enlaces o junctions en la fuente: " + entry.FullName);
    }
}
