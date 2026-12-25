using System.IO;
using System.Windows;

namespace Slightshot;

internal sealed class SmokeTestApp : App
{
    internal SmokeTestApp()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 1)
        {
            switch (e.Args[0])
            {
                case "--shortcut-smoke-test":
                    await RunAsync(e.Args, "shortcut-failure.txt", dir => ShortcutSmokeTest.RunAsync(dir));
                    return;
                case "--instance-smoke-test":
                    await RunAsync(e.Args, "instance-failure.txt", dir => InstanceSmokeTest.RunAsync(this, dir));
                    return;
                case "--clipboard-smoke-test":
                    await RunAsync(e.Args, "clipboard-failure.txt", dir => ClipboardEditorSmokeTest.RunAsync(dir));
                    return;
                case "--delayed-capture-smoke-test":
                    await RunAsync(e.Args, "delayed-capture-failure.txt", dir => DelayedCaptureSmokeTest.RunAsync(this, dir));
                    return;
                case "--video-editor-4k-benchmark":
                    await RunAsync(e.Args, "video-editor-4k-failure.txt", dir => VideoEditor4KBenchmark.RunAsync(dir));
                    return;
                case "--video-editor-smoke-test":
                    await RunAsync(e.Args, "video-editor-failure.txt", dir => VideoEditorSmokeTest.RunAsync(dir));
                    return;
                case "--recording-smoke-test":
                    await RunAsync(e.Args, "recording-failure.txt", dir => RecordingSmokeTest.RunAsync(dir));
                    return;
                case "--smoke-test":
                    await RunMainSmokeTestAsync(e.Args);
                    return;
            }
        }
        base.OnStartup(e);
    }

    private async Task RunAsync(string[] args, string failureFile, Func<string, Task> action)
    {
        string directory = Path.GetFullPath(args.Length > 1 ? args[1] : "artifacts");
        try { await action(directory); Shutdown(0); }
        catch (Exception ex)
        {
            try { Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory, failureFile), ex.ToString()); } catch (IOException) { }
            Shutdown(1);
        }
    }

    private async Task RunMainSmokeTestAsync(string[] args)
    {
        string directory = args.Length > 1 ? args[1] : "artifacts";
        try { await SmokeTest.RunAsync(directory); Shutdown(0); }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            try { Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory, "failure.txt"), ex.ToString()); } catch (IOException) { }
            Shutdown(1);
        }
    }
}

internal static class SmokeTestProgram
{
    [STAThread]
    private static int Main()
    {
        var app = new SmokeTestApp();
        return app.Run();
    }
}
