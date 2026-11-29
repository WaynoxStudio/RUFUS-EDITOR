using System.Text;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.LegacyCompatibility.MapData;
using RufusMapEditor.LegacyCompatibility.Rufmap;
using RufusMapEditor.LegacyCompatibility.Sql;
using RufusMapEditor.LegacyCompatibility.Swf;

namespace RufusMapEditor.LegacyCompatibility.Tests.Swf;

public sealed class SwfExportTests
{
    private static string RepositoryRoot
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "RufusMapEditor.slnx")))
                    return dir.FullName;
            throw new DirectoryNotFoundException("RufusMapEditor repository root not found.");
        }
    }

    private static string FlasmExe => Path.Combine(RepositoryRoot, "Library", "Flasm", "flasm.exe");
    private static string BlankSwf => Path.Combine(RepositoryRoot, "Library", "Flasm", "blank.swf");

    private static string FixturesRoot
    {
        get
        {
            var fromProject = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "maps"));
            if (Directory.Exists(fromProject)) return fromProject;
            throw new DirectoryNotFoundException("fixtures/maps missing");
        }
    }

    private static string ArtifactsRoot
    {
        get
        {
            var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "artifacts", "swf"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static MapDocument LoadMapWithSwfMeta(int mapId)
    {
        var sql = Path.Combine(FixturesRoot, $"{mapId}.sql");
        var map = AstriaSqlMapParser.ParseFile(sql);
        map.Cells = MapDataCodec.DecodeMap(map.MapData);

        // SQL omits SWF-only metadata. These are explicit export test inputs,
        // not claims about an unavailable external Astria installation.
        // Exercise both boolean values and non-default numeric fields over all 30 maps.
        map.BackgroundId = mapId is >= 30001 and <= 30004 ? 340 : 284;
        map.BackgroundDefined = true;
        map.AmbianceId = 4;
        map.AmbianceDefined = true;
        map.MusicId = 15;
        map.MusicDefined = true;
        map.Capabilities = 102;
        map.CapabilitiesDefined = true;
        map.Outdoor = mapId % 2 != 0;

        return map;
    }

    [Fact]
    public void Export_10420_roundtrip_MapData_and_metadata()
    {
        var map = LoadMapWithSwfMeta(10420);
        Assert.NotNull(map.Outdoor);

        var dest = Path.Combine(ArtifactsRoot, "10420_rufus.swf");
        if (File.Exists(dest)) File.Delete(dest);

        var result = SwfMapExporter.Export(new SwfExportRequest
        {
            Document = map,
            DestinationSwfPath = dest,
            FlasmExePath = FlasmExe,
            BlankSwfTemplatePath = BlankSwf,
        });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(dest));
        Assert.True(result.OutputBytes > 0);
        Assert.Equal(map.MapData, result.ReadBackMapData);
        Assert.NotNull(result.ReadBack);
        Assert.Equal(map.Id, result.ReadBack!.Id);
        Assert.Equal(map.Width, result.ReadBack.Width);
        Assert.Equal(map.Height, result.ReadBack.Height);
        Assert.Equal(map.BackgroundId, result.ReadBack.BackgroundNum);
        Assert.Equal(map.AmbianceId, result.ReadBack.AmbianceId);
        Assert.Equal(map.MusicId, result.ReadBack.MusicId);
        Assert.Equal(map.Outdoor, result.ReadBack.Outdoor);
        Assert.Equal(map.Capabilities, result.ReadBack.Capabilities);

        // Assemble a hand-written reference, independently of FlasmScriptBuilder.
        var referenceDir = Path.Combine(ArtifactsRoot, "reference");
        Directory.CreateDirectory(referenceDir);
        File.Copy(BlankSwf, Path.Combine(referenceDir, "blank.swf"), overwrite: true);
        var sqlMapData = AstriaSqlMapParser.ParseFile(Path.Combine(FixturesRoot, "10420.sql")).MapData;
        var referenceScript = File.ReadAllText(Path.Combine(FixturesRoot, "..", "swf", "10420_reference.flm"))
            .Replace("{{MAP_DATA}}", sqlMapData, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(referenceDir, "reference.flm"), referenceScript);
        var assembly = FlasmProcessRunner.Run(FlasmExe, new[] { "-a", "reference.flm" }, referenceDir);
        Assert.False(assembly.TimedOut);
        Assert.True(assembly.ExitCode == 0, assembly.StdErr);
        var reference = FlasmSwfMetadataReader.Read(Path.Combine(referenceDir, "blank.swf"), FlasmExe, includeMapData: true);
        Assert.Empty(SwfMapExporter.Compare(map, reference));
        Assert.Equal(reference.MapData, result.ReadBackMapData);

        // Independent expected values: do not create a reference SWF with the exporter
        // under test or depend on ignored artifacts from a previous run.
        Assert.Equal(10420, result.ReadBack.Id);
        Assert.Equal(15, result.ReadBack.Width);
        Assert.Equal(17, result.ReadBack.Height);
        Assert.Equal(284, result.ReadBack.BackgroundNum);
        Assert.Equal(4, result.ReadBack.AmbianceId);
        Assert.Equal(15, result.ReadBack.MusicId);
        Assert.False(result.ReadBack.Outdoor);
        Assert.Equal(102, result.ReadBack.Capabilities);
        Assert.Equal(AstriaSqlMapParser.ParseFile(Path.Combine(FixturesRoot, "10420.sql")).MapData,
            result.ReadBackMapData);
    }

    [Fact]
    public void Export_10420_modified_cells_appear_in_SWF()
    {
        var map = LoadMapWithSwfMeta(10420);
        var cellId = 50;
        var originalMapData = map.MapData;
        MapCellEditor.SetLayerGfx(map.Cells[cellId], MapCellEditor.Layer.Ground, 750, flip: true, rotation: 1);
        MapCellEditor.SetLayerGfx(map.Cells[cellId], MapCellEditor.Layer.Object1, 1101, flip: false, rotation: 2);
        map.Cells[cellId].LineOfSight = !map.Cells[cellId].LineOfSight;
        MapCellEditor.SyncMapDataString(map);
        var expected = map.MapData;

        var dest = Path.Combine(ArtifactsRoot, "10420_modified.swf");
        var result = SwfMapExporter.Export(new SwfExportRequest
        {
            Document = map,
            DestinationSwfPath = dest,
            FlasmExePath = FlasmExe,
            BlankSwfTemplatePath = BlankSwf,
        });
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(expected, result.ReadBackMapData);

        var decoded = MapDataCodec.DecodeMap(result.ReadBackMapData!);
        Assert.Equal(750, decoded[cellId].GroundGfxId);
        Assert.True(decoded[cellId].FlipGround);
        Assert.Equal(1, decoded[cellId].GroundRotation);
        Assert.Equal(1101, decoded[cellId].Object1GfxId);
        Assert.Equal(2, decoded[cellId].Object1Rotation);
        Assert.Equal(map.Cells[cellId].LineOfSight, decoded[cellId].LineOfSight);

        var original = MapDataCodec.DecodeMap(originalMapData);
        // Every untouched cell must retain all ten encoded characters, including flags.
        for (var i = 0; i < original.Length; i++)
        {
            if (i == cellId) continue;
            Assert.Equal(originalMapData.Substring(i * 10, 10), result.ReadBackMapData!.Substring(i * 10, 10));
        }
        for (var i = 0; i < original.Length; i++)
        {
            if (i == cellId) continue;
            Assert.Equal(original[i].GroundGfxId, decoded[i].GroundGfxId);
            Assert.Equal(original[i].Object1GfxId, decoded[i].Object1GfxId);
            Assert.Equal(original[i].Object2GfxId, decoded[i].Object2GfxId);
            Assert.Equal(original[i].LineOfSight, decoded[i].LineOfSight);
            Assert.Equal(original[i].Movement, decoded[i].Movement);
        }
    }

    [Fact]
    public void Export_from_rufmap_without_sql()
    {
        var map = LoadMapWithSwfMeta(10420);
        Assert.NotNull(map.Outdoor);
        var rufPath = Path.GetFullPath(Path.Combine(ArtifactsRoot, "..", "manual", "10420_test.rufmap"));
        Directory.CreateDirectory(Path.GetDirectoryName(rufPath)!);
        var dto = RufmapSerializer.FromDocument(map, Guid.NewGuid().ToString("D"), DateTimeOffset.UtcNow,
            new RufmapSourceDto { Kind = "LegacyAstria", OriginalMapId = 10420 }, "10420_test");
        RufmapIo.SaveAtomic(rufPath, RufmapSerializer.Serialize(dto));

        var loaded = RufmapIo.LoadFile(rufPath);
        Assert.NotNull(loaded.Document.Outdoor);

        var dest = Path.Combine(ArtifactsRoot, "10420_from_rufmap.swf");
        var result = SwfMapExporter.Export(new SwfExportRequest
        {
            Document = loaded.Document,
            DestinationSwfPath = dest,
            FlasmExePath = FlasmExe,
            BlankSwfTemplatePath = BlankSwf,
        });
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(loaded.Document.MapData, result.ReadBackMapData);
    }

    [Fact]
    public void Export_all_30_fixtures_report()
    {
        var sqlFiles = Directory.GetFiles(FixturesRoot, "*.sql").OrderBy(f => f).ToArray();
        Assert.Equal(30, sqlFiles.Length);

        var sb = new StringBuilder();
        sb.AppendLine("# SWF export report");
        sb.AppendLine();
        sb.AppendLine("| MapID | Export | ReadBack | MapData | Metadata | Errores Flasm | Estado |");
        sb.AppendLine("|---|---|---|---|---|---|---|");

        var ok = 0;
        foreach (var sql in sqlFiles)
        {
            var id = Path.GetFileNameWithoutExtension(sql);
            try
            {
                var map = LoadMapWithSwfMeta(int.Parse(id));
                Assert.NotNull(map.Outdoor);

                var dest = Path.Combine(ArtifactsRoot, "batch", $"{id}_rufus.swf");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var result = SwfMapExporter.Export(new SwfExportRequest
                {
                    Document = map,
                    DestinationSwfPath = dest,
                    FlasmExePath = FlasmExe,
                    BlankSwfTemplatePath = BlankSwf,
                });

                if (!result.Success)
                {
                    sb.AppendLine($"| {id} | FAIL | — | — | — | {Escape(result.ErrorMessage)} | ERROR |");
                    continue;
                }

                var mdOk = result.ReadBackMapData == map.MapData ? "OK" : "DIFF";
                var metaOk = SwfMapExporter.Compare(map, result.ReadBack!).Count == 0 ? "OK" : "DIFF";
                var flasm = result.FlasmAssemble?.ExitCode == 0 ? "OK" : $"exit {result.FlasmAssemble?.ExitCode}";
                var state = mdOk == "OK" && metaOk == "OK" && flasm == "OK" ? "PASS" : "FAIL";
                if (state == "PASS") ok++;
                sb.AppendLine($"| {id} | OK | OK | {mdOk} | {metaOk} | {flasm} | {state} |");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"| {id} | FAIL | — | — | — | {Escape(ex.Message)} | ERROR |");
            }
        }

        sb.AppendLine();
        sb.AppendLine($"## Summary: {ok}/30 PASS");
        sb.AppendLine();
        sb.AppendLine("## Resource Gap 30001–30004");
        sb.AppendLine("Background GfxID 340 may be missing as PNG; SWF still stores `backgroundNum=340` unchanged.");
        File.WriteAllText(Path.Combine(ArtifactsRoot, "swf_export_report.md"), sb.ToString());
        Assert.Equal(30, ok);
    }

    [Fact]
    public void Flasm_missing_exe_does_not_crash()
    {
        var map = LoadMapWithSwfMeta(10420);
        var result = SwfMapExporter.Export(new SwfExportRequest
        {
            Document = map,
            DestinationSwfPath = Path.Combine(ArtifactsRoot, "should_not_exist.swf"),
            FlasmExePath = Path.Combine(ArtifactsRoot, "no-such-flasm.exe"),
            BlankSwfTemplatePath = BlankSwf,
        });
        Assert.False(result.Success);
        Assert.Contains("Flasm no encontrado", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Flasm_invalid_input_handled()
    {
        var map = LoadMapWithSwfMeta(10420);
        map.Outdoor = null;
        var result = SwfMapExporter.Export(new SwfExportRequest
        {
            Document = map,
            DestinationSwfPath = Path.Combine(ArtifactsRoot, "no_outdoor.swf"),
            FlasmExePath = FlasmExe,
            BlankSwfTemplatePath = BlankSwf,
        });
        Assert.False(result.Success);
        Assert.Contains("Outdoor", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Export_works_with_spaces_in_paths()
    {
        var map = LoadMapWithSwfMeta(10420);
        // The template and destination have spaces even when the checkout path does not.
        var destDir = Path.Combine(ArtifactsRoot, "path with spaces");
        Directory.CreateDirectory(destDir);
        var template = Path.Combine(destDir, "blank template.swf");
        File.Copy(BlankSwf, template, overwrite: true);
        var dest = Path.Combine(destDir, "10420 rufus.swf");
        var result = SwfMapExporter.Export(new SwfExportRequest
        {
            Document = map,
            DestinationSwfPath = dest,
            FlasmExePath = FlasmExe,
            BlankSwfTemplatePath = template,
        });
        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(dest));
        Assert.Equal(map.MapData, result.ReadBackMapData);
        Assert.Empty(SwfMapExporter.Compare(map, result.ReadBack!));
    }

    [Fact]
    public void Background_340_preserved_without_png()
    {
        var map = LoadMapWithSwfMeta(30001);
        Assert.Equal(340, map.BackgroundId);
        Assert.NotNull(map.Outdoor);
        var dest = Path.Combine(ArtifactsRoot, "30001_bg340.swf");
        var result = SwfMapExporter.Export(new SwfExportRequest
        {
            Document = map,
            DestinationSwfPath = dest,
            FlasmExePath = FlasmExe,
            BlankSwfTemplatePath = BlankSwf,
        });
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(340, result.ReadBack!.BackgroundNum);
    }

    private static string Escape(string? s) =>
        (s ?? "").Replace("|", "/", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
}
