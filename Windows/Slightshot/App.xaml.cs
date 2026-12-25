using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Slightshot.Core;

namespace Slightshot;

public partial class App : Application
{
    internal const string InstanceMutexName = "Local\\Slightshot";
    internal static readonly string DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Slightshot");
    internal static readonly string LogDirectory = Path.Combine(DataDirectory, "Logs");
    internal static readonly string ExportFoldersManifest = Path.Combine(DataDirectory, "export-folders.txt");

    private Settings settings = new();
    private TrayIcon? tray;
    private HotKeyService? hotKeys;
    private OutputService? output;
    private RecordingCoordinator? recording;
    private SettingsWindow? preferences;
    private OverlayCoordinator? overlays;
    private readonly List<PinnedScreenshotWindow> pinnedWindows = [];
    private Mutex? instance;
    private bool ownsInstance;
    private InstanceChannel? commands;
    private HotKey[] unavailable = [];
    private Action? balloonClicked;
    private bool reportingError;
    private bool started;
    private bool capturing;
    private bool quitting;
    private DelayedCaptureController? delayedCapture;
    private DelayedCapturePanel? countdownPanel;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            InstallErrorHandlers(LogDirectory, Error, () => started);
            bool known = LaunchArguments.TryParse(e.Args, out var command);
            instance = new Mutex(true, InstanceMutexName, out ownsInstance);
            if (!ownsInstance)
            {
                if (!known) { Shutdown(2); return; }
                bool forwarded = await InstanceChannel.SendAsync(InstancePipeName(), command ?? LaunchCommand.CaptureArea, TimeSpan.FromSeconds(5));
                if (!forwarded) Error("Slightshot is already running but did not respond. Use its icon in the notification area, or quit it and start Slightshot again.");
                Shutdown(forwarded ? 0 : 1);
                return;
            }
            if (!known)
            {
                Shutdown(2);
                return;
            }

            bool firstRun = !Directory.Exists(DataDirectory);
            settings = Settings.Load(out string? settingsNotice);
            output = new OutputService(settings, (title, body) => ShowBalloon(title, body, TrayBalloonIcon.None));
            recording = new RecordingCoordinator(settings, (title, body) => ShowBalloon(title, body, TrayBalloonIcon.Info));
            SessionEnding += (_, args) => args.Cancel = recording.KeepForSessionEnd();
            tray = new TrayIcon(
                "Slightshot",
                CreateCaptureMenu,
                () => Dispatcher.InvokeAsync(BeginCapture),
                () =>
                {
                    var clicked = balloonClicked;
                    balloonClicked = null;
                    if (clicked != null) Dispatcher.InvokeAsync(clicked);
                });
            overlays = new OverlayCoordinator(settings, output.Perform, SaveCaptureSettings, StartRecording, ShowPinnedWindow);
            ConfigureDelayedCapture();
            hotKeys = new HotKeyService(id => Dispatcher.InvokeAsync(() =>
            {
                if (id == 1) BeginCapture();
                else FullScreen(id == 2 ? CaptureAction.Save : CaptureAction.Copy);
            }));
            UpdateSettings();
            commands = new InstanceChannel(InstancePipeName(), IsSameSessionClient, received => Dispatcher.InvokeAsync(() => Run(received)));
            if (settingsNotice != null) ShowBalloon("Settings reset", settingsNotice, TrayBalloonIcon.Warning);
            else if (firstRun && unavailable.Length == 0)
                ShowBalloon("Slightshot is running", settings.CaptureAreaHotKey.IsEmpty
                    ? "Double-click the Slightshot icon in the notification area to capture an area."
                    : $"Press {settings.CaptureAreaHotKey} to capture an area, or use the Slightshot icon in the notification area.", TrayBalloonIcon.Info);
            started = true;
            ExportStagingCleanup.Sweep(ExportFoldersManifest, settings.SaveDirectory, DateTime.UtcNow);
            recording.Recover();
            if (command is { } initial) _ = Dispatcher.InvokeAsync(() => Run(initial));
        }
        catch (Exception ex)
        {
            LogError(LogDirectory, "Startup", ex);
            Error($"Slightshot could not start.\n\n{ex.Message}");
            Shutdown(1);
        }
    }

    internal static string InstancePipeName()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        return $"Slightshot-{identity.User?.Value}-{process.SessionId}";
    }

    // The pipe admits only this user; also refuse that user's processes in other logon sessions.
    internal static bool IsSameSessionClient(NamedPipeServerStream pipe)
    {
        using var process = Process.GetCurrentProcess();
        return GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session) && session == (uint)process.SessionId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint session);

    private void Run(LaunchCommand command)
    {
        if (command == LaunchCommand.CaptureArea) BeginCapture();
        else FullScreen(command == LaunchCommand.SaveFullScreen ? CaptureAction.Save : CaptureAction.Copy);
    }

    private HotKey[] ApplyShortcutsNow()
    {
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LogError(LogDirectory, "Saving settings", ex); }
        unavailable = hotKeys?.Register(settings) ?? [];
        return unavailable;
    }

    private void UpdateSettings()
    {
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error($"Could not save settings.\n\n{ex.Message}"); }
        unavailable = hotKeys!.Register(settings);
        if (unavailable.Length > 0)
            ShowBalloon("Shortcut unavailable", $"Already in use or invalid: {string.Join(", ", unavailable)}."
                + (unavailable.Any(key => key.IsPrintScreen) && HotKeyService.WindowsUsesPrintScreen() ? " Windows is using Print Screen to open screen capture." : "")
                + " Click to choose another shortcut in Settings.", TrayBalloonIcon.Warning, ShowSettings);
    }

    private void ShowBalloon(string title, string body, TrayBalloonIcon icon, Action? clicked = null)
    {
        balloonClicked = clicked;
        tray?.ShowBalloon(title, body, icon);
    }

    internal void InstallErrorHandlers(string logDirectory, Action<string> report, Func<bool> canRecover)
    {
        DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            string? log = LogError(logDirectory, "UI thread", e.Exception);
            bool recover = canRecover();
            if (recover)
            {
                try { delayedCapture?.Cancel(); Dismiss(); }
                catch (Exception ex) { LogError(logDirectory, "Closing the capture after an error", ex); }
                capturing = false;
            }
            if (!reportingError)
            {
                reportingError = true;
                string details = log == null ? "" : $"\n\nDetails were saved to {log}.";
                try { report((recover ? "Slightshot ran into a problem and closed the capture. It is still running in the notification area." : "Slightshot ran into a problem and could not start.") + details); }
                finally { reportingError = false; }
            }
            if (!recover) Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogError(logDirectory, "Unhandled exception",
            e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, e) => { LogError(logDirectory, "Unobserved task exception", e.Exception); e.SetObserved(); };
    }

    internal static string? LogError(string directory, string source, Exception error)
    {
        try { return ErrorLog.Append(directory, source, error, DateTimeOffset.Now); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal ContextMenu CreateCaptureMenu()
    {
        var menu = new ContextMenu();
        Add(menu, FormatMenuLabel("Capture Area", settings.CaptureAreaHotKey), BeginCapture);
        Add(menu, "Capture Area in 5 Seconds", () => delayedCapture?.Start());
        Add(menu, FormatMenuLabel("Capture Full Screen", settings.SaveFullScreenHotKey), () => FullScreen(CaptureAction.Save));
        Add(menu, FormatMenuLabel("Copy Full Screen", settings.CopyFullScreenHotKey), () => FullScreen(CaptureAction.Copy));
        Add(menu, "Edit Image from Clipboard", EditClipboard);
        menu.Items.Add(new Separator());
        Add(menu, "Open Screenshots Folder", () => { try { Directory.CreateDirectory(settings.SaveDirectory); Open(settings.SaveDirectory); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error(ex.Message); } });
        menu.Items.Add(new Separator());
        Add(menu, "Settings…", ShowSettings);
        Add(menu, "Check for Updates…", () => _ = CheckForUpdatesSafeAsync());
        Add(menu, "About Slightshot", () => MessageBox.Show(AppInfo.AboutText, "About Slightshot", MessageBoxButton.OK));
        menu.Items.Add(new Separator());
        Add(menu, "Quit Slightshot", Quit);
        return menu;
    }

    internal static string FormatMenuLabel(string label, HotKey hotKey)
        => hotKey.IsEmpty ? label : $"{label}    {hotKey}";

    private async Task CheckForUpdatesSafeAsync()
    {
        try { await UpdateCheck.RunAsync(preferences); }
        catch (Exception ex) { LogError(LogDirectory, "Update check", ex); }
    }

    private void Add(ContextMenu menu, string label, Action action)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_, _) => Dispatcher.InvokeAsync(action);
        menu.Items.Add(item);
    }

    private void BeginCapture()
    {
        delayedCapture?.Cancel();
        if (capturing || overlays?.IsBusy == true || recording?.IsBusy == true || quitting) return;
        capturing = true;
        try
        {
            if (preferences is { IsVisible: true })
            {
                preferences.Hide();
                NativeMethods.DwmFlush();
            }
            var displays = ScreenCapture.CaptureAll(settings.CaptureCursor);
            var detected = new Dictionary<CapturedDisplay, List<DetectedWindow>>();
            foreach (var display in displays)
                detected[display] = WindowEnumerator.CaptureForDisplay(display);
            var active = ScreenCapture.UnderPointer(displays);
            overlays!.Present(displays, active, detected);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or OutOfMemoryException) { Dismiss(); Error(ex.Message); }
        finally { capturing = false; }
    }

    private void EditClipboard()
    {
        delayedCapture?.Cancel();
        if (capturing || overlays?.IsBusy == true || recording?.IsBusy == true || quitting) return;
        capturing = true;
        try
        {
            var bitmap = ClipboardImage.Read();
            if (bitmap == null) { Error("The clipboard does not contain an image. Copy an image and try again."); return; }
            if (preferences is { IsVisible: true })
            {
                preferences.Hide();
                NativeMethods.DwmFlush();
            }
            overlays!.PresentClipboardImage(bitmap);
        }
        catch (Exception ex) when (ex is ExternalException or IOException or InvalidOperationException or ArgumentException or NotSupportedException or OutOfMemoryException) { Dismiss(); Error(ex.Message); }
        finally { capturing = false; }
    }

    private void ShowPinnedWindow(BitmapSource bitmap, Rect? anchorRect)
    {
        var pinned = new PinnedScreenshotWindow(bitmap, output!.Perform, anchorRect);
        pinnedWindows.Add(pinned);
        pinned.Closed += (_, _) => pinnedWindows.Remove(pinned);
        pinned.Show();
    }

    private void StartRecording(CapturedDisplay display, RectD selection)
    {
        try { foreach (var window in overlays!.Windows) RecordingWindowExclusion.Exclude(window); }
        catch (System.ComponentModel.Win32Exception error) { Dismiss(); Error(error.Message); return; }
        Dismiss(); recording!.Begin(display, selection);
    }

    private void Dismiss() => overlays?.Dismiss();

    private void SaveCaptureSettings()
    {
        try { settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error(ex.Message); }
    }

    private void FullScreen(CaptureAction action)
    {
        delayedCapture?.Cancel();
        if (capturing || overlays?.IsBusy == true || recording?.IsBusy == true || quitting) return;
        capturing = true;
        try
        {
            if (preferences is { IsVisible: true })
            {
                preferences.Hide();
                NativeMethods.DwmFlush();
            }
            var display = ScreenCapture.UnderPointer(ScreenCapture.CaptureAll(settings.CaptureCursor));
            var bitmap = AnnotationRenderer.Flatten(display, new RectD(0, 0, display.Width, display.Height), [], settings.NativeResolution);
            output!.Perform(action, bitmap);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or OutOfMemoryException) { Error(ex.Message); }
        finally { capturing = false; }
    }

    private void ShowSettings()
    {
        if (overlays?.IsDelivering == true || recording?.IsBusy == true || quitting) return;
        if (overlays?.IsBusy == true) Dismiss();
        if (preferences == null)
        {
            preferences = new SettingsWindow(settings, null, unavailable, ApplyShortcutsNow);
            preferences.Closed += (_, _) => { preferences = null; UpdateSettings(); };
        }
        preferences.Show(); preferences.Activate();
    }

    internal static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    private async void Quit()
    {
        if (quitting) return;
        try
        {
            var prompt = QuitGuard.Evaluate(overlays?.HasUnsavedAnnotations == true, recording?.IsBusy == true);
            if (prompt == QuitPromptKind.UnsavedScreenshot)
            {
                var resolution = PromptUnsavedScreenshot();
                if (resolution == QuitResolution.Cancel) return;
                if (resolution == QuitResolution.CopyAndQuit) overlays?.TryExportAnnotated(CaptureAction.Copy);
                else if (resolution == QuitResolution.SaveAndQuit && overlays?.TryExportAnnotated(CaptureAction.Save) != true) return;
            }
            else if (prompt == QuitPromptKind.UnsavedRecording)
            {
                var choice = MessageBox.Show(
                    "An active recording or unsaved video editor is open.\n\nDiscard the recording and quit Slightshot?",
                    "Quit Slightshot",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (choice != MessageBoxResult.Yes) return;
            }

            quitting = true;
            Dismiss();
            delayedCapture?.Cancel();
            foreach (var pinned in pinnedWindows.ToArray()) pinned.Close();
            if (recording != null) await recording.ShutdownAsync();
            Shutdown();
        }
        catch (Exception ex)
        {
            LogError(LogDirectory, "Quit", ex);
            Shutdown();
        }
    }

    private static QuitResolution PromptUnsavedScreenshot()
    {
        var result = QuitResolution.Cancel;
        var dialog = new Window
        {
            Title = "Quit Slightshot",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Topmost = true
        };
        Appearance.ApplyWindowTheme(dialog);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = "You have unsaved annotations on the current screenshot.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        void AddChoice(string text, QuitResolution resolution, bool isCancel = false, bool isDefault = false)
        {
            var btn = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0), IsCancel = isCancel, IsDefault = isDefault };
            btn.Click += (_, _) => { result = resolution; dialog.Close(); };
            buttons.Children.Add(btn);
        }
        AddChoice("Cancel", QuitResolution.Cancel, isCancel: true);
        AddChoice("Discard", QuitResolution.DiscardAndQuit);
        AddChoice("Copy", QuitResolution.CopyAndQuit);
        AddChoice("Save", QuitResolution.SaveAndQuit, isDefault: true);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        dialog.ShowDialog();
        return result;
    }

    private static void Error(string text) => MessageBox.Show(text, "Slightshot", MessageBoxButton.OK, MessageBoxImage.Warning);

    protected override void OnExit(ExitEventArgs e)
    {
        delayedCapture?.Cancel();
        commands?.Dispose(); hotKeys?.Dispose(); tray?.Dispose();
        if (ownsInstance) instance?.ReleaseMutex(); instance?.Dispose();
        base.OnExit(e);
    }

    private void ConfigureDelayedCapture()
    {
        delayedCapture = new DelayedCaptureController(() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency,
            ScheduleCountdown, () => capturing || overlays?.IsBusy == true || recording?.IsBusy == true || quitting,
            seconds =>
            {
                if (countdownPanel == null)
                {
                    countdownPanel = new DelayedCapturePanel(() => delayedCapture?.Cancel());
                    countdownPanel.Show();
                }
                countdownPanel.Update(seconds);
            }, () =>
            {
                if (countdownPanel == null) return;
                countdownPanel.Close(); countdownPanel = null;
                NativeMethods.DwmFlush();
            }, () =>
            {
                tray?.CloseMenu();
                NativeMethods.DwmFlush();
                BeginCapture();
            });
    }

    private Action ScheduleCountdown(double seconds, Action callback)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); callback(); };
        timer.Start();
        return timer.Stop;
    }
}
