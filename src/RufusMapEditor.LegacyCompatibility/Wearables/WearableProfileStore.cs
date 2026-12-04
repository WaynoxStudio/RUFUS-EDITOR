using System.IO.Compression;
using System.Text.Json;

namespace RufusMapEditor.LegacyCompatibility.Wearables;

public sealed record WearableProfileSnapshot(WearableAnchorProfile Profile, string FileSha256);

/// <summary>Local authoring only. Never writes into a client or database.</summary>
public sealed class WearableProfileStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _root;
    public WearableProfileStore(string libraryRoot) => _root = Path.Combine(Path.GetFullPath(libraryRoot), "Visuals", "WearableProfiles");
    public string GetPath(WearableAssetIdentity asset)
    {
        WearableAnchorProfile.ValidateIdentity(asset);
        // Bank hash prevents ambiguous banks from overwriting each other's profiles.
        string identity = WearableSwfDocument.Hash(System.Text.Encoding.UTF8.GetBytes(asset.BankRelativePath + "\n" + asset.BankSha256.ToLowerInvariant() + "\n" + asset.ExportName + (asset.SourceFilePath is null ? "" : "\n" + Path.GetFullPath(asset.SourceFilePath))));
        return Path.Combine(_root, asset.ExportName + "_" + identity + ".json");
    }
    public WearableProfileSnapshot? Load(WearableAssetIdentity asset)
    {
        string path = GetPath(asset);
        if (!File.Exists(path)) return null;
        byte[] bytes = File.ReadAllBytes(path);
        var profile = JsonSerializer.Deserialize<WearableAnchorProfile>(bytes, Json) ?? throw new InvalidDataException("Perfil vacío.");
        profile.Validate();
        if (profile.Asset != asset) throw new InvalidDataException("La identidad del perfil no coincide.");
        return new(profile, WearableSwfDocument.Hash(bytes));
    }
    /// <summary>Null expected hash means create only, never blind overwrite.</summary>
    public string Save(WearableAnchorProfile profile, string? expectedFileSha256 = null)
    {
        profile.Validate();
        string path = GetPath(profile.Asset); Directory.CreateDirectory(_root);
        // Cross-process authoring mutex, scoped to this exact local profile. No lock/back-up files.
        string lockName = "Local\\RufusWearableProfile_" + WearableSwfDocument.Hash(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant()));
        using var mutex = new Mutex(false, lockName);
        bool held;
        try { held = mutex.WaitOne(TimeSpan.FromSeconds(10)); } catch (AbandonedMutexException) { held = true; }
        if (!held) throw new IOException("Perfil ocupado por otro editor.");
        string? temporary = null;
        try
        {
            if (File.Exists(path))
            {
                if (expectedFileSha256 is null || !string.Equals(WearableSwfDocument.Hash(File.ReadAllBytes(path)), expectedFileSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("El perfil ha cambiado. Recarga antes de guardar.");
            }
            else if (expectedFileSha256 is not null) throw new IOException("El perfil ya no existe.");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(profile, Json);
            temporary = Path.Combine(_root, "." + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) { stream.Write(bytes); stream.Flush(true); }
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
            temporary = null; return WearableSwfDocument.Hash(bytes);
        }
        finally { if (temporary is not null) File.Delete(temporary); mutex.ReleaseMutex(); }
    }

    /// <summary>Returns a local export package in RAM. Caller must ask user for its destination.</summary>
    public static byte[] ExportPackage(WearableAnchorProfile profile, byte[] exactSourceBank)
    {
        profile.Validate();
        var source = WearableSwfDocument.Read(exactSourceBank);
        if (!string.Equals(source.Sha256, profile.Asset.BankSha256, StringComparison.OrdinalIgnoreCase) || !source.Exports.ContainsKey(profile.Asset.ExportName))
            throw new InvalidDataException("El banco fuente cambió o no contiene el export elegido.");
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            using (var stream = archive.CreateEntry("profile.json").Open()) stream.Write(JsonSerializer.SerializeToUtf8Bytes(profile, Json));
            using (var stream = archive.CreateEntry("source.swf").Open()) stream.Write(exactSourceBank);
        }
        return memory.ToArray();
    }
}
