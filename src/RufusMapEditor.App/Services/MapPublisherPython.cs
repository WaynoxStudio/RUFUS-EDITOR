using System.Diagnostics;
using System.IO;

namespace RufusMapEditor.App.Services;

internal static class MapPublisherPython
{
    internal static string Executable
    {
        get
        {
            var setting = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RufusMapEditor", "map-publisher-python.txt");
            if (!File.Exists(setting))
                return "python";
            var executable = File.ReadAllText(setting).Trim();
            if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
                throw new InvalidOperationException("La ruta de Python para el generador de mapas no es válida: " + setting);
            return executable;
        }
    }

    internal static void AddScriptBootstrap(ProcessStartInfo start)
    {
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("import pathlib,runpy,sys; sys.argv.pop(0); sys.path.insert(0,str(pathlib.Path(sys.argv[0]).parent)); runpy.run_path(sys.argv[0],run_name='__main__')");
    }
}
