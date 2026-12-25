using System.Diagnostics;
using System.IO;
using System.Windows;
using Router.Core;

namespace Router.Desktop;

internal static class Program
{
    internal static string DataRoot { get; private set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisionRouter", "Simulator-v4");
    internal static bool Testing { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--engine", var pipe, var profile])
        {
            if (!Guid.TryParseExact(pipe, "N", out _)) return 2;
            if (profile == "test") UseTestFolder(pipe);
            return EngineHost.Run(pipe, DataRoot, Testing);
        }
        Testing = args is ["--verify", _];
        if (!Testing && args.Length != 0) return 2;
        using var single = new Mutex(true, @"Local\VisionRouter-0.4-" + (Testing ? Guid.NewGuid().ToString() : Environment.UserName), out var acquired);
        if (!acquired)
        {
            MessageBox.Show("仿真工作站已在运行。", "视觉分板工作站");
            return 1;
        }
        var name = Guid.NewGuid().ToString("N");
        if (Testing) UseTestFolder(name);
        try
        {
            Directory.CreateDirectory(DataRoot);
            var app = new Application();
            using var connection = new MachineLink(name, Testing);
            var shell = new MainWindow(connection);
            if (Testing) return DesktopCheck.Run(shell, args[1]);
            return app.Run(shell);
        }
        catch (Exception ex)
        {
            var error = Testing ? Path.Combine(args[1], "failure.txt") : Path.Combine(DataRoot, "startup-error.txt");
            try { File.WriteAllText(error, ex.ToString()); } catch { }
            if (!Testing) MessageBox.Show("工作站未能启动。\n" + ex.Message + "\n" + error, "视觉分板工作站");
            return 1;
        }
    }
    private static void UseTestFolder(string id)
    {
        Testing = true;
        DataRoot = Path.Combine(Path.GetTempPath(), "VisionRouter-check", id);
    }
}
