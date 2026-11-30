using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Diagnostics;
using System.Text.Json;
using RufusMapEditor.Admin.Services;
using RufusMapEditor.App.Services;
using RufusMapEditor.LegacyCompatibility.Portable;

namespace RufusMapEditor.Admin;

public partial class App : Application
{
    private void App_OnStartup(object sender, StartupEventArgs e)
    {
        if (e.Args.Length == 3 && e.Args[0] is ("--audit-library-maps" or "--prune-library-maps"))
        {
            try
            {
                if (OtherEditorIsRunning())
                    throw new IOException("Hay otro editor abierto; no se limpia una biblioteca en uso.");
                var root = Path.GetFullPath(e.Args[1]);
                if (e.Args[0] == "--audit-library-maps")
                {
                    var plan = MapLibraryRetention.Audit(root, DateTime.UtcNow, days: 14);
                    File.WriteAllText(e.Args[2], JsonSerializer.Serialize(RetentionSummary(plan)));
                    Shutdown(0);
                }
                else
                {
                    var report = MapLibraryRetention.RunConfigured(root, DateTime.UtcNow);
                    File.WriteAllText(e.Args[2], JsonSerializer.Serialize(RetentionSummary(report.Plan, report)));
                    Shutdown(report.Status == "Completed" && report.Errors.Count == 0 ? 0 : 1);
                }
            }
            catch (Exception ex)
            {
                File.WriteAllText(e.Args[2], JsonSerializer.Serialize(new { status = "Failed", error = ex.Message }));
                Shutdown(1);
            }
            return;
        }
        if (e.Args.Length == 4 && e.Args[0] == "--verify-library-map")
        {
            try
            {
                using var library = new AstriaLibraryService();
                library.LoadLibrary(e.Args[1]);
                var map = library.LoadMapDocument(int.Parse(e.Args[2]));
                var result = library.Render(map);
                using (result.Image)
                    File.WriteAllText(e.Args[3], System.Text.Json.JsonSerializer.Serialize(new {
                        success = true, mapId = map.Id, cells = map.Cells.Count,
                        rendered = result.Metrics.DrawOperations, missing = result.MissingGfx,
                        width = result.Image.Width, height = result.Image.Height }));
                Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText(e.Args[3], ex.ToString()); Shutdown(1); }
            return;
        }
        // Headless smoke check for the packaged runtime, including native image rendering.
        if (e.Args.Length == 3 && e.Args[0] == "--verify-scene20")
        {
            try
            {
                var scene = RufusMapEditor.LegacyCompatibility.Scene20.Scene20Session.Load(e.Args[1]);
                var result = RufusMapEditor.Rendering.Scene20MapRenderer.Render(e.Args[1], new RufusMapEditor.Rendering.MapRenderOptions());
                using (result.Image)
                    File.WriteAllText(e.Args[2], System.Text.Json.JsonSerializer.Serialize(new {
                        success = true, baseDirectory = AppContext.BaseDirectory,
                        pieces = scene.Document.Pieces.Count, rendered = result.Metrics.DrawOperations,
                        width = result.Image.Width, height = result.Image.Height }));
                Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText(e.Args[2], ex.ToString()); Shutdown(1); }
            return;
        }
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        // The policy is local and opt-in. Run before loading any map documents,
        // and never prune while another editor instance may hold unsaved work.
        RunConfiguredMapRetention();

        try
        {
            var settings = AppSettingsStore.Load();
            ThemeService.Initialize(settings.Theme, settings.UiScale);
            AdminShellTheme.Initialize();
        }
        catch
        {
            ThemeService.Initialize(ThemePreference.Dark, ThemeService.DefaultUiScale);
            AdminShellTheme.Initialize();
        }
        if (e.Args.Length == 2 && e.Args[0] == "--scene20")
        {
            var path = Path.GetFullPath(e.Args[1]);
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try
                {
                    var scene = new RufusMapEditor.App.Scene20Window { Owner = MainWindow };
                    scene.LoadScene(path); scene.Show();
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "No se pudo abrir la escena 2.0"); }
            }));
        }
    }

    private static bool OtherEditorIsRunning()
    {
        using var current = Process.GetCurrentProcess();
        var others = Process.GetProcessesByName(current.ProcessName);
        try { return others.Any(p => p.Id != current.Id); }
        finally { foreach (var process in others) process.Dispose(); }
    }

    private static object RetentionSummary(MapLibraryRetention.Plan? plan, MapLibraryRetention.Report? report = null) => new
    {
        status = report?.Status ?? "AuditOnly",
        days = plan?.Days,
        cutoffUtc = plan?.CutoffUtc,
        mapsRoot = plan?.MapsRoot,
        candidates = plan?.Candidates.Select(c => new {
            path = c.FullPath, latestModificationUtc = c.LatestModificationUtc,
            files = c.Entries.Count(e => !e.IsDirectory), logicalBytes = c.Bytes }),
        kept = plan?.Kept,
        rejected = plan?.Rejected,
        deleted = report?.Deleted,
        skipped = report?.Skipped,
        errors = report?.Errors,
        deletedLogicalBytes = report?.DeletedBytes ?? 0,
    };

    private static void RunConfiguredMapRetention()
    {
        try
        {
            if (OtherEditorIsRunning()) return;
            var library = RufusLibraryPaths.TryResolveEffectiveLibrary(out _);
            if (library is null) return;
            var report = MapLibraryRetention.RunConfigured(library, DateTime.UtcNow);
            if (report.Status is "NotConfigured" or "Disabled") return;
            File.WriteAllText(Path.Combine(library, "Maps", ".retention-last-run.json"),
                JsonSerializer.Serialize(RetentionSummary(report.Plan, report)));
        }
        catch (Exception ex) { LogCrash("Maps retention", ex); }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("UI", e.Exception);
        MessageBox.Show(
            e.Exception.Message + "\n\n" + e.Exception.StackTrace,
            "RUFUS ADMIN — error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogCrash("AppDomain", ex);
    }

    private static void LogCrash(string source, Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RufusMapEditor");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "admin-crash.log");
            File.AppendAllText(path,
                $"[{DateTime.Now:O}] {source}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Best-effort only.
        }
    }
}
