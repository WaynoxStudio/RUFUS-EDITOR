using System.IO;
using System.Windows;
using System.Windows.Threading;
using RufusMapEditor.Admin.Services;
using RufusMapEditor.App.Services;

namespace RufusMapEditor.Admin;

public partial class App : Application
{
    private void App_OnStartup(object sender, StartupEventArgs e)
    {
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
