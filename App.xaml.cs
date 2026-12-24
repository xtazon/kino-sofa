using System.IO;
using System.Windows;

namespace KinoSofa;

public partial class App : Application
{
    private Mutex? _single;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetDllDirectory(string path);

    /// <summary>Folder for the library list, posters and browser cache. Movies are never copied here.</summary>
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("KINOSOFA_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KinoSofa");

    protected override void OnStartup(StartupEventArgs e)
    {
        // Program parts are never taken from the current folder, for example from a folder with downloaded movies.
        SetDllDirectory("");
        _single = new Mutex(true, "KinoSofa.SingleInstance", out var first);
        if (!first)
        {
            MessageBox.Show(Texts.Get("alreadyOpen"), "Kino Sofa");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            MessageBox.Show(Texts.Get("tryAgain"), "Kino Sofa");
            args.Handled = true;
        };

        Directory.CreateDirectory(DataDir);
        base.OnStartup(e);
        // Not with StartupUri: that makes the window even when the app is already open.
        new MainWindow().Show();
    }

    public static void Log(object message)
    {
        try { File.AppendAllText(Path.Combine(DataDir, "log.txt"), $"{DateTime.Now:s} {message}{Environment.NewLine}"); }
        catch (IOException) { }
    }
}
