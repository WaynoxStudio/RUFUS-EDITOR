using RufusMapEditor.LegacyCompatibility.VisualLibrary;

namespace RufusMapEditor.LegacyCompatibility.Tests.VisualLibrary;

public sealed class PreparedThumbnailOfflineTests
{
    [Fact]
    public void Offline_prepared_icon_keeps_type_identity()
    {
        var root = Path.Combine(Path.GetTempPath(), "rufus-offline-icon-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Visuals", "ItemsBySwf"));
            File.WriteAllBytes(Path.Combine(root, "Visuals", "ItemsBySwf", "items_23_10.png"), new byte[] { 0x89, 0x50 });
            var service = new ItemIconPreviewService();
            service.Configure(root);
            Assert.Equal(ItemIconPreviewService.PreviewSource.SwfKey, service.ResolvePreview(10, 23).Source);
            Assert.Equal("Visuals/ItemsBySwf/items_23_10.png", service.ResolvePreview(10, 23).LibraryRelativePath);
            Assert.Equal(ItemIconPreviewService.PreviewSource.None, service.ResolvePreview(10, 5).Source);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Existing_source_identity_takes_priority_over_offline_alternative()
    {
        var root = Path.Combine(Path.GetTempPath(), "rufus-source-icon-" + Guid.NewGuid().ToString("N"));
        try
        {
            var clips = Path.Combine(root, "clips");
            Directory.CreateDirectory(Path.Combine(clips, "items", "0"));
            // Identity lookup only: this service does not parse SWF contents.
            File.WriteAllBytes(Path.Combine(clips, "items", "0", "10.swf"), Array.Empty<byte>());
            Directory.CreateDirectory(Path.Combine(root, "Visuals", "ItemsBySwf"));
            File.WriteAllBytes(Path.Combine(root, "Visuals", "ItemsBySwf", "items_23_10.png"), new byte[] { 0x89, 0x50 });
            var service = new ItemIconPreviewService();
            service.Configure(root, clips);
            var result = service.ResolvePreview(10, 23);
            Assert.Equal("items/0/10.swf", result.PreviewKey!.Value.ResolvedSwfRelativePath);
            Assert.Equal(ItemIconPreviewService.PreviewSource.None, result.Source);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
