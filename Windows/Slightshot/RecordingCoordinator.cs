using System.IO;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Slightshot.Core;

namespace Slightshot;

internal sealed class RecordingCoordinator(Settings settings, Action<string, string>? notify = null)
{
    private const string UnsavedReason = "An unsaved recording is open in Slightshot.";
    private static readonly TimeSpan FinalizeTimeout = TimeSpan.FromSeconds(3);
    private RecordingSession? session;
    private RecordingDirectory? files;
    private RecordingPanel? recordingPanel;
    private RecordingOutline? recordingOutline;
    private RecordingSaveWindow? saveWindow;
    private RecordingProgressWindow? progressWindow;
    private VideoEditorWindow? editorWindow;
    private CancellationTokenSource? exportCancellation;
    private Task? work;
    private bool terminating, keepWhenFinished;
    internal bool IsBusy => files != null;

    internal void Begin(CapturedDisplay display, RectD selection)
    {
        if (IsBusy || terminating) return;
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new NotSupportedException("Screen recording requires Windows 10 version 2004 or later so Slightshot can exclude its controls from the video.");
            session = RecordingSession.Create(display, selection, settings.CaptureCursor, settings.NativeResolution);
            RecordingSession current = session;
            files = current.Files;
            current.Started += () => Application.Current.Dispatcher.InvokeAsync(() => { if (session == current && !terminating) recordingPanel?.Started(() => current.Duration); });
            recordingPanel = new RecordingPanel(display, selection, () => { CloseRecordingControls(); current.Stop(); });
            recordingOutline = new RecordingOutline(display, current.Bounds);
            recordingOutline.Show();
            recordingPanel.Show();
            BlockShutdown(recordingPanel);
            work = CompleteAsync(current);
        }
        catch (Exception error)
        {
            CloseRecordingControls();
            session?.Dispose(); session = null; files = null;
            if (!terminating) MessageBox.Show($"Slightshot could not start recording.\n\n{error.Message}", "Slightshot", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void Recover(Func<RecordingDirectory, bool>? reopen = null)
    {
        var kept = RecordingDirectory.Sweep();
        if (kept.Count > 0) work = RecoverAsync(kept, reopen ?? AskToReopen);
    }

    internal bool KeepForSessionEnd()
    {
        if (files == null || terminating) return false;
        if (session is { } current)
        {
            try
            {
                if (current.TryGetRunTask() is { IsCompleted: false } recording)
                {
                    CloseRecordingControls(); current.Stop();
                    if (!recording.Wait(FinalizeTimeout)) { keepWhenFinished = true; return true; }
                }
            }
            catch (ObjectDisposedException) { return false; }
            catch (AggregateException) { return false; }
        }
        Keep(files);
        return true;
    }

    private static void Keep(RecordingDirectory recording)
    {
        try { recording.Keep(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine("Could not keep recording for next launch: " + error.Message); }
    }

    private async Task CompleteAsync(RecordingSession current)
    {
        try
        {
            await current.RunAsync();
            if (keepWhenFinished) Keep(current.Files);
            CloseRecordingControls();
            if (!terminating) await EditAsync(current.Files);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!terminating) MessageBox.Show($"Slightshot could not record the screen.\n\n{error.Message}", "Slightshot", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            CloseRecordingControls();
            current.Dispose(); if (session == current) session = null;
            Release();
        }
    }

    private async Task RecoverAsync(List<RecordingDirectory> kept, Func<RecordingDirectory, bool> reopen)
    {
        foreach (var recording in kept)
        {
            if (terminating) continue;
            files = recording;
            bool keep = false;
            VideoFrameSource? source = null;
            try
            {
                source = await OpenPlayableAsync(recording.SourcePath);
                keep = terminating;
                if (source == null || keep || !reopen(recording)) continue;
                keep = terminating;
                if (keep) continue;
                VideoFrameSource opened = source; source = null;
                await EditAsync(recording, opened);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!terminating) MessageBox.Show($"Slightshot could not reopen the unsaved recording.\n\n{error.Message}", "Slightshot", MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally
            {
                source?.Dispose();
                if (!keep) recording.Dispose();
                Release();
            }
        }
    }

    private static bool AskToReopen(RecordingDirectory recording) => MessageBox.Show(
        $"Slightshot kept an unsaved recording when Windows ended your session on {recording.KeptAt:g}.\n\nOpen it in the editor now? Choose No to delete it.",
        "Slightshot", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private static async Task<VideoFrameSource?> OpenPlayableAsync(string path)
    {
        VideoFrameSource? source = null;
        try
        {
            source = await VideoFrameSource.OpenAsync(path);
            await source.GetFrameAsync(TimeSpan.Zero);
            return source;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine("Kept recording is not playable: " + error.Message);
            source?.Dispose(); return null;
        }
    }

    private async Task EditAsync(RecordingDirectory recording, VideoFrameSource? opened = null)
    {
        var source = opened ?? await VideoFrameSource.OpenAsync(recording.SourcePath);
        if (terminating) { source.Dispose(); return; }
        try
        {
            editorWindow = new VideoEditorWindow(
                source,
                settings,
                edit => ChooseDestinationAsync(recording.SourcePath, source.Width, source.Height, edit),
                saveGif: edit => SaveGifAsync(recording.SourcePath, source.Width, source.Height, edit),
                copyVideo: edit => CopyVideoAsync(recording.SourcePath, source.Width, source.Height, edit));
        }
        catch { source.Dispose(); throw; }
        editorWindow.Show();
        BlockShutdown(editorWindow);
        await editorWindow.InitializeAsync();
        await editorWindow.Completion;
        editorWindow = null;
    }

    private async Task<bool> ChooseDestinationAsync(string sourcePath, int width, int height, VideoEdit edit)
    {
        if (terminating) return false;
        saveWindow = new RecordingSaveWindow(settings, width, height, null) { Owner = editorWindow };
        bool accepted = saveWindow.ShowDialog() == true;
        if (!accepted || terminating) { saveWindow = null; return false; }
        string proposed = saveWindow.Destination;
        RecordingQuality quality = saveWindow.Quality;
        saveWindow = null;
        settings.RecordingQuality = quality;
        exportCancellation = new CancellationTokenSource();
        progressWindow = new RecordingProgressWindow(() => exportCancellation?.Cancel(), "Saving MP4…") { Owner = editorWindow };
        RecordingProgressWindow currentProgress = progressWindow;
        var progress = new Progress<double>(value => { if (progressWindow == currentProgress) currentProgress.Update(value); });
        progressWindow.Show();
        try
        {
            try { settings.Save(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine("Could not persist recording quality: " + error.Message); }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(proposed))!);
            await VideoAnnotationExport.SaveAsync(sourcePath, proposed, quality, width, height, edit.Annotations, exportCancellation.Token, progress, trim: edit.Trim);
            if (settings.ShowNotification) notify?.Invoke("Recording saved", proposed);
            if (settings.PlaySound) System.Media.SystemSounds.Asterisk.Play();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            if (!terminating) MessageBox.Show(editorWindow, $"The recording could not be saved.\n\n{error.Message}\n\nYour recording and annotations are still available. Choose Save MP4 to try another location or quality.", "Save recording", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            progressWindow?.Close(); progressWindow = null;
            exportCancellation?.Dispose(); exportCancellation = null;
        }
    }

    private async Task<bool> SaveGifAsync(string sourcePath, int width, int height, VideoEdit edit)
    {
        if (terminating) return false;
        string defaultName = OutputNaming.FileName(settings.FilenameTemplate == "Screenshot {date} at {time}" ? "Recording {date} at {time}" : settings.FilenameTemplate, DateTimeOffset.Now, width, height);
        var dialog = new SaveFileDialog
        {
            Title = "Save GIF",
            FileName = defaultName + ".gif",
            InitialDirectory = settings.SaveDirectory,
            DefaultExt = "gif",
            Filter = "Animated GIF (*.gif)|*.gif",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(editorWindow) != true || terminating) return false;
        string destination = dialog.FileName;
        exportCancellation = new CancellationTokenSource();
        progressWindow = new RecordingProgressWindow(() => exportCancellation?.Cancel(), "Saving GIF…") { Owner = editorWindow };
        RecordingProgressWindow currentProgress = progressWindow;
        var progress = new Progress<double>(value => { if (progressWindow == currentProgress) currentProgress.Update(value); });
        progressWindow.Show();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            await GifExport.SaveAsync(sourcePath, destination, edit.Annotations, exportCancellation.Token, progress, trim: edit.Trim);
            if (settings.ShowNotification) notify?.Invoke("GIF saved", destination);
            if (settings.PlaySound) System.Media.SystemSounds.Asterisk.Play();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            if (!terminating) MessageBox.Show(editorWindow, $"The GIF could not be saved.\n\n{error.Message}", "Save GIF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            progressWindow?.Close(); progressWindow = null;
            exportCancellation?.Dispose(); exportCancellation = null;
        }
    }

    private async Task<bool> CopyVideoAsync(string sourcePath, int width, int height, VideoEdit edit)
    {
        if (terminating) return false;
        string clipDir = Path.Combine(Path.GetTempPath(), "Slightshot-Clipboard");
        Directory.CreateDirectory(clipDir);
        string fileName = OutputNaming.FileName("Recording {date} at {time}", DateTimeOffset.Now, width, height) + ".mp4";
        string destination = Path.Combine(clipDir, fileName);
        exportCancellation = new CancellationTokenSource();
        progressWindow = new RecordingProgressWindow(() => exportCancellation?.Cancel(), "Preparing video for clipboard…") { Owner = editorWindow };
        RecordingProgressWindow currentProgress = progressWindow;
        var progress = new Progress<double>(value => { if (progressWindow == currentProgress) currentProgress.Update(value); });
        progressWindow.Show();
        try
        {
            await VideoAnnotationExport.SaveAsync(sourcePath, destination, settings.RecordingQuality, width, height, edit.Annotations, exportCancellation.Token, progress, trim: edit.Trim);
            ClipboardHelper.SetFileDropWithRetry(destination);
            notify?.Invoke("Video copied to clipboard", "Paste directly into Slack, Discord, Teams or GitHub.");
            if (settings.PlaySound) System.Media.SystemSounds.Asterisk.Play();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            if (!terminating) MessageBox.Show(editorWindow, $"Could not copy the video.\n\n{error.Message}", "Copy recording", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            progressWindow?.Close(); progressWindow = null;
            exportCancellation?.Dispose(); exportCancellation = null;
        }
    }

    internal async Task ShutdownAsync()
    {
        terminating = true;
        CloseRecordingControls();
        try { saveWindow?.Close(); } catch (InvalidOperationException) { }
        exportCancellation?.Cancel();
        session?.Abort();
        editorWindow?.CloseForShutdown();
        if (work != null)
        {
            // Bound wait so an orphaned modal dialog cannot hang app shutdown indefinitely.
            await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(5)));
        }
    }

    private static void BlockShutdown(Window window)
    {
        if (!RecordingNative.ShutdownBlockReasonCreate(new WindowInteropHelper(window).Handle, UnsavedReason))
            System.Diagnostics.Debug.WriteLine("Could not register shutdown block reason.");
    }

    private void Release()
    {
        progressWindow?.Close(); progressWindow = null;
        exportCancellation?.Dispose(); exportCancellation = null;
        files = null; keepWhenFinished = false;
    }

    private void CloseRecordingControls()
    {
        recordingOutline?.Close(); recordingOutline = null;
        recordingPanel?.Close(); recordingPanel = null;
    }
}
