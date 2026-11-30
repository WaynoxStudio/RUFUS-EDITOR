using System.Diagnostics;
using System.IO;

namespace RufusMapEditor.App.Services;

/// <summary>Local experimental 2.0-import publisher. SQL remains in MapPublishWorkflow.</summary>
public static class ImportedMapClientPublisher
{
    public static string ResolveClientClips(string? configured)
    {
        string ResolveOnUi()
        {
            string? Normalize(string? path)
            {
                if (string.IsNullOrWhiteSpace(path)) return null;
                foreach (var suffix in new[] { "", "clips", "retroclient/clips", "resources/app/retroclient/clips", "cliente/resources/app/retroclient/clips" })
                {
                    var candidate = Path.GetFullPath(Path.Combine(path, suffix));
                    if (File.Exists(Path.Combine(candidate, "objects.swf")) &&
                        File.Exists(Path.Combine(candidate, "ground.swf")))
                        return candidate;
                }
                return null;
            }
            string Save(string path)
            {
                var settings = AppSettingsStore.Load();
                ClipsRootConfiguration.SaveAndApply(settings, path);
                return path;
            }
            var selected = Normalize(configured);
            if (selected is not null) return selected;
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (!process.ProcessName.Contains("Dofus", StringComparison.OrdinalIgnoreCase)) continue;
                        var candidate = Normalize(Path.GetDirectoryName(process.MainModule?.FileName));
                        if (candidate is not null) roots.Add(candidate);
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
            foreach (var path in RufusMapEditor.LegacyCompatibility.VisualLibrary.ClipsRootPaths.DiscoverValidPaths())
            {
                var candidate = Normalize(path);
                if (candidate is not null) roots.Add(candidate);
            }
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            foreach (var name in new[] { "RufusRetro", "RUFUS RETRO", "RUFUS", "Jeifus Launchers/rufus" })
            {
                var candidate = Normalize(Path.Combine(desktop, name));
                if (candidate is not null) roots.Add(candidate);
            }
            if (roots.Count == 1) return Save(roots.Single());
            while (true)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = roots.Count > 1 ? "Elige el cliente RUFUS que recibirá los recursos" : "Localiza la carpeta del cliente RUFUS",
                    InitialDirectory = roots.FirstOrDefault() ?? desktop
                };
                if (dialog.ShowDialog() != true)
                    throw new OperationCanceledException("Selección del cliente cancelada.");
                selected = Normalize(dialog.FolderName);
                if (selected is not null) return Save(selected);
                System.Windows.MessageBox.Show("Selecciona la carpeta del cliente o su carpeta clips. Debe contener objects.swf y ground.swf.", "Cliente RUFUS");
            }
        }
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        return dispatcher is not null && !dispatcher.CheckAccess()
            ? dispatcher.Invoke(ResolveOnUi)
            : ResolveOnUi();
    }

    public static async Task<string> PublishAsync(int mapId, string library, string? configuredClips)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "tools", "MapClientPublish", "publish_import20.py");
        if (!File.Exists(script)) throw new FileNotFoundException("Falta la herramienta de publicación de mapas 2.0.", script);
        var start = new ProcessStartInfo(MapPublisherPython.Executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        MapPublisherPython.AddScriptBootstrap(start);
        foreach (var arg in new[] { script, "--map-id", mapId.ToString(System.Globalization.CultureInfo.InvariantCulture), "--library", library, "--clips", ResolveClientClips(configuredClips), "--publish" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el publicador de gráficos.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw new TimeoutException("La publicación gráfica no terminó. Revisa el informe de copias antes de reintentar."); }
        var text = await output; var errorText = await errors;
        if (process.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(text) ? errorText : text);
        return text;
    }
}
