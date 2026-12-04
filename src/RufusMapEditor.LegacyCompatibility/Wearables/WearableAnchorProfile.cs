namespace RufusMapEditor.LegacyCompatibility.Wearables;

public sealed record WearableAnchorRule
{
    public required int BodyGfx { get; init; }
    public required string BodySha256 { get; init; }
    public required string Animation { get; init; }
    public required string Direction { get; init; }
    /// <summary>Actual instance path in the body's animation, never a canvas coordinate.</summary>
    public required string RealSourceAnchor { get; init; }
    /// <summary>AS2 matrix order a,b,c,d,tx,ty. Translation is in local pixels.</summary>
    public required double[] NativeAnchorMatrix { get; init; }
    public double[] AdjustmentMatrix { get; init; } = [1, 0, 0, 1, 0, 0];
}

public sealed record WearableAnchorProfile
{
    public int Version { get; init; } = 1;
    public required WearableAssetIdentity Asset { get; init; }
    /// <summary>Optional references only. Item icon GFX is never inferred as equipment identity.</summary>
    public IReadOnlyList<int> ItemIds { get; init; } = [];
    public IReadOnlyList<WearableAnchorRule> Rules { get; init; } = [];

    public void Validate()
    {
        if (Version != 1 || Asset is null) throw new InvalidDataException("Versión de perfil no admitida.");
        ValidateIdentity(Asset);
        if (ItemIds is null || Rules is null || ItemIds.Any(i => i <= 0)) throw new InvalidDataException("Referencias de perfil inválidas.");
        var keys = new HashSet<(int, string, string)>();
        foreach (var rule in Rules)
        {
            if (rule is null || rule.BodyGfx <= 0 || !IsHash(rule.BodySha256) || string.IsNullOrWhiteSpace(rule.Animation) || string.IsNullOrWhiteSpace(rule.Direction)
                || string.IsNullOrWhiteSpace(rule.RealSourceAnchor) || rule.RealSourceAnchor.Contains('*'))
                throw new InvalidDataException("La regla requiere cuerpo, animación, dirección y anclaje real.");
            if (!keys.Add((rule.BodyGfx, rule.Animation, rule.Direction))) throw new InvalidDataException("Regla duplicada.");
            ValidateMatrix(rule.NativeAnchorMatrix); ValidateMatrix(rule.AdjustmentMatrix);
        }
    }

    public WearableAnchorRule? Resolve(int bodyGfx, string animation, string direction)
    {
        Validate();
        // No fallback across body identities. Exact > direction fallback > animation fallback > both.
        return Rules.Where(r => r.BodyGfx == bodyGfx && (r.Animation == animation || r.Animation == "*") && (r.Direction == direction || r.Direction == "*"))
            .OrderByDescending(r => (r.Animation == animation ? 2 : 0) + (r.Direction == direction ? 1 : 0)).FirstOrDefault();
    }

    /// <summary>Preview-safe resolution: a changed body never silently inherits an old rig adjustment.</summary>
    public WearableAnchorRule? Resolve(WearableBody body, string animation, string direction)
    {
        var rule = Resolve(body.BodyGfx, animation, direction);
        return rule is not null && string.Equals(rule.BodySha256, body.Sha256, StringComparison.OrdinalIgnoreCase) ? rule : null;
    }

    internal static bool IsHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    internal static void ValidateIdentity(WearableAssetIdentity asset)
    {
        if (string.IsNullOrWhiteSpace(asset.BankRelativePath) || string.IsNullOrWhiteSpace(asset.ExportName)) throw new InvalidDataException("Identidad incompleta.");
        if (asset.SourceFilePath is { } source && (!Path.IsPathFullyQualified(source) || source.Contains("://", StringComparison.Ordinal) || source.StartsWith("\\\\", StringComparison.Ordinal))) throw new InvalidDataException("La fuente importada debe ser un archivo local absoluto.");
        string relative = asset.BankRelativePath.Replace('\\', '/');
        string[] name = asset.ExportName.Split('_');
        if (!IsHash(asset.BankSha256) || Path.IsPathRooted(relative) || relative.Contains(':') || relative.Split('/').Any(p => p is ".." or "." or "")
            || !relative.StartsWith("sprites/accessories/", StringComparison.Ordinal) || !relative.EndsWith(".swf", StringComparison.OrdinalIgnoreCase)
            || name.Length != 2 || !int.TryParse(name[0], out int type) || type is not (16 or 17 or 18 or 131 or 134) || !int.TryParse(name[1], out int id) || id <= 0)
            throw new InvalidDataException("Identidad de accesorio inválida.");
    }
    private static void ValidateMatrix(double[]? m)
    {
        if (m is not { Length: 6 } || m.Any(v => !double.IsFinite(v)) || !double.IsFinite(m[0] * m[3] - m[1] * m[2]) || Math.Abs(m[0] * m[3] - m[1] * m[2]) < 1e-12)
            throw new InvalidDataException("Matriz no finita o escala nula.");
    }
}
