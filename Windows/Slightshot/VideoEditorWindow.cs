using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Slightshot.Core;

namespace Slightshot;

internal sealed class VideoEditorWindow : Window
{
    private readonly VideoFrameSource source;
    private readonly Settings settings;
    private readonly Func<VideoEdit, Task<bool>> saveMp4;
    private readonly Func<VideoEdit, Task<bool>>? saveGif;
    private readonly Func<VideoEdit, Task<bool>>? copyVideo;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer playback = new() { Interval = TimeSpan.FromMilliseconds(33) }; // 30 fps
    private readonly Stopwatch clock = new();
    private readonly Dictionary<Tool, ToolbarButton> tools = [];
    private readonly List<SwatchTile> swatchTiles = [];
    private readonly VideoAnnotationSurface surface;
    private readonly Canvas textOverlay;
    private readonly Canvas sizeChrome = new();
    private readonly AnnotationSizeIndicator sizeIndicator = new();
    private readonly Border viewport;
    private readonly Button play = new() { Content = "Play", Width = 65, Padding = new Thickness(10, 5, 10, 5) };
    private readonly Slider playhead;
    private readonly Slider thicknessSlider;
    private readonly TextBlock elapsed = new() { MinWidth = 130, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly ListBox marks = new() { MinHeight = 80, MaxHeight = 150, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly VideoRangeSlider range, trimRange;
    private readonly TextBox begin, end, trimStart, trimEnd;
    private readonly TextBlock trimLength = new() { MinWidth = 72, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button resetTrim;
    private readonly TextBlock beginLabel = new(), endLabel = new(), hint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel timing;
    private readonly Button delete, entire;
    private readonly ToolbarButton undo, redo;
    private readonly Button saveButton;
    private readonly Button? saveGifButton;
    private readonly Button? copyButton;
    private TextBox? textEntry;
    private PointD textOrigin;
    private double textMaxWidth;
    private bool updating, saving, closing, closeAfterSave, closeWhenSaveFinishes;
    private long seekVersion;
    private Task? previewTask;
    private TimeSpan playbackStart;
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal VideoAnnotationHistory History { get; }
    internal TimeSpan Position { get; private set; }
    internal TimeSpan? PreviewSourcePosition { get; private set; }
    internal Task Completion => completion.Task;
    internal VideoAnnotationSurface Surface => surface;

    internal VideoEditorWindow(
        VideoFrameSource source,
        Settings settings,
        Func<VideoEdit, Task<bool>> save,
        bool? forceDark = null,
        Func<VideoEdit, Task<bool>>? saveGif = null,
        Func<VideoEdit, Task<bool>>? copyVideo = null)
    {
        this.source = source; this.settings = settings; saveMp4 = save;
        this.saveGif = saveGif; this.copyVideo = copyVideo;
        History = new(source.Duration);
        surface = new VideoAnnotationSurface(History, settings, source.Width, source.Height);
        textOverlay = new Canvas { Width = source.Width, Height = source.Height, IsHitTestVisible = true };
        Title = "Edit recording"; Width = Math.Min(1080, SystemParameters.WorkArea.Width - 40); Height = Math.Min(730, SystemParameters.WorkArea.Height - 65); MinWidth = 760; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Appearance.ApplyWindowTheme(this, forceDark);
        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(228) });

        var rail = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        var icons = new StackPanel { Margin = new Thickness(4) };
        foreach (var tool in Enum.GetValues<Tool>())
        {
            var item = new ToolbarButton(Toolbar.IconForTool(tool), ToolShortcuts.ShortcutHint(tool), () => SelectTool(surface.ActiveTool == tool ? null : tool))
            {
                Margin = new Thickness(0, 0, 0, 2),
                Accent = settings.AnnotationColor
            };
            tools.Add(tool, item); icons.Children.Add(item);
        }
        undo = new ToolbarButton(ProductIcon.Undo, "Undo  Ctrl+Z", Undo) { Margin = new Thickness(0, 4, 0, 2) };
        redo = new ToolbarButton(ProductIcon.Redo, "Redo  Ctrl+Y / Ctrl+Shift+Z", Redo);
        icons.Children.Add(undo); icons.Children.Add(redo);
        var railScroll = new ScrollViewer { Content = new FrostedPanel(icons), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        rail.Children.Add(railScroll);
        root.Children.Add(rail);

        surface.AnnotationCreated = AddAnnotation; surface.SelectionRequested = SelectAnnotation;
        surface.TextRequested = BeginText; surface.PauseRequested = Pause;
        var canvasStack = new Grid { Width = source.Width, Height = source.Height };
        canvasStack.Children.Add(surface);
        canvasStack.Children.Add(textOverlay);
        var videoBox = new Viewbox { Stretch = Stretch.Uniform, Child = canvasStack };
        var videoContent = new Grid(); videoContent.Children.Add(videoBox); videoContent.Children.Add(sizeChrome);
        viewport = new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(6), Child = videoContent, ClipToBounds = true };
        surface.SizeChangedByWheel = (change, point) =>
        {
            if (!change.IsText && thicknessSlider != null) thicknessSlider.Value = settings.LineWidth;
            PersistStyle();
            sizeIndicator.Show(change, surface.TranslatePoint(point, sizeChrome), sizeChrome);
        };
        surface.PreviewMouseLeftButtonDown += (_, _) => sizeIndicator.Hide();
        surface.MouseMove += (_, e) => sizeIndicator.Move(surface.TranslatePoint(e.GetPosition(surface), sizeChrome), sizeChrome);
        surface.MouseLeave += (_, _) => sizeIndicator.Hide();
        Grid.SetColumn(viewport, 1); root.Children.Add(viewport);
        viewport.SizeChanged += (_, _) => surface.ViewScale = Math.Max(0.05, Math.Min(viewport.ActualWidth / source.Width, viewport.ActualHeight / source.Height));

        // Right inspector: Style (inline color swatches + thickness slider) + Annotations + Timing
        var inspector = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        inspector.Children.Add(new TextBlock { Text = "Style", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        for (int row = 0; row < 2; row++)
        {
            var swatchRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            for (int col = 0; col < 6; col++)
            {
                string hex = OverlayStyle.Swatches[row * 6 + col];
                var tile = new SwatchTile(hex, () => PickColor(hex))
                {
                    Picked = hex == settings.AnnotationColor,
                    Margin = new Thickness(0, 0, col == 5 ? 0 : 6, 0)
                };
                swatchTiles.Add(tile);
                swatchRow.Children.Add(tile);
            }
            inspector.Children.Add(swatchRow);
        }
        var thicknessRow = new Grid { Margin = new Thickness(0, 4, 0, 12) };
        thicknessRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        thicknessRow.ColumnDefinitions.Add(new ColumnDefinition());
        thicknessRow.Children.Add(new TextBlock { Text = "Size", FontSize = 11, Foreground = (Brush)Resources["SecondaryBrush"], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        thicknessSlider = new Slider { Minimum = 1, Maximum = 12, Value = settings.LineWidth, TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(thicknessSlider, "Annotation thickness");
        thicknessSlider.ValueChanged += (_, _) =>
        {
            if (updating) return;
            settings.LineWidth = thicknessSlider.Value;
            PersistStyle();
        };
        Grid.SetColumn(thicknessSlider, 1); thicknessRow.Children.Add(thicknessSlider);
        inspector.Children.Add(thicknessRow);

        inspector.Children.Add(new TextBlock { Text = "Annotations", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        AutomationProperties.SetName(marks, "Recording annotations");
        marks.SelectionChanged += (_, _) => { if (!updating && marks.SelectedItem is ListBoxItem { Tag: Guid id }) { CommitText(); History.Select(id); UpdateControls(); surface.Refresh(); } };
        inspector.Children.Add(marks);
        hint.Text = "Pause the video and draw with the screenshot tools. Every new annotation starts out visible for the whole clip.";
        hint.Foreground = (Brush)Resources["SecondaryBrush"]; hint.Margin = new Thickness(0, 10, 0, 10); inspector.Children.Add(hint);
        timing = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        timing.Children.Add(new TextBlock { Text = "Visible during", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        var labels = new Grid();
        beginLabel.HorizontalAlignment = HorizontalAlignment.Left; endLabel.HorizontalAlignment = HorizontalAlignment.Right;
        labels.Children.Add(beginLabel); labels.Children.Add(endLabel); timing.Children.Add(labels);
        range = new VideoRangeSlider(source.Duration, History.MinimumDuration, "Annotation");
        range.EditBeginning += () => { Pause(); History.BeginTimingEdit(); };
        range.RangeChanged += (start, finish) => { History.PreviewTiming(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(finish)); UpdateControls(false); surface.Refresh(); };
        range.EditCompleted += () => { History.CommitTimingEdit(); UpdateControls(); };
        timing.Children.Add(range);
        var exact = new Grid(); exact.ColumnDefinitions.Add(new ColumnDefinition()); exact.ColumnDefinitions.Add(new ColumnDefinition());
        begin = TimeField("Annotation start time in seconds"); end = TimeField("Annotation end time in seconds");
        begin.Margin = new Thickness(0, 0, 6, 0); end.Margin = new Thickness(6, 0, 0, 0);
        exact.Children.Add(begin); Grid.SetColumn(end, 1); exact.Children.Add(end); timing.Children.Add(exact);
        timing.Children.Add(new TextBlock { Text = "Exact time in seconds", FontSize = 11, Foreground = (Brush)Resources["SecondaryBrush"], Margin = new Thickness(0, 5, 0, 0) });
        begin.LostKeyboardFocus += (_, _) => ChangeTiming(true); end.LostKeyboardFocus += (_, _) => ChangeTiming(false);
        begin.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { ChangeTiming(true); e.Handled = true; } };
        end.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { ChangeTiming(false); e.Handled = true; } };
        entire = new Button { Content = "Whole clip", Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 10, 0, 6) };
        entire.Click += (_, _) => { Pause(); History.SetTiming(TimeSpan.Zero, source.Duration); UpdateControls(); surface.Refresh(); };
        delete = new Button { Content = "Delete annotation", Padding = new Thickness(9, 5, 9, 5) };
        delete.Click += (_, _) => DeleteSelected(); timing.Children.Add(entire); timing.Children.Add(delete); inspector.Children.Add(timing);
        var inspectorScroll = new ScrollViewer { Content = inspector, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumn(inspectorScroll, 2); root.Children.Add(inspectorScroll);

        var footer = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.Children.Add(new TextBlock { Text = "Trim", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        trimRange = new VideoRangeSlider(source.Duration, History.MinimumDuration, "Trim", "#FFCC00", step: 0.01) { Margin = new Thickness(14, 0, 0, 6) };
        trimRange.EditBeginning += () => { Pause(); History.BeginTrimEdit(); };
        trimRange.RangeChanged += async (start, finish) =>
        {
            try
            {
                var previous = History.Trim;
                if (start == previous.Start.TotalSeconds && finish == previous.End.TotalSeconds) return;
                History.PreviewTrim(start == previous.Start.TotalSeconds ? previous.Start : TimeSpan.FromTicks((long)Math.Round(start * TimeSpan.TicksPerSecond)), finish == previous.End.TotalSeconds ? previous.End : TimeSpan.FromTicks((long)Math.Round(finish * TimeSpan.TicksPerSecond)));
                UpdateControls(false);
                await SeekAsync(History.Trim.Start != previous.Start ? History.Trim.Start : History.Trim.End);
            }
            catch (Exception ex) { App.LogError(App.LogDirectory, "Video trim drag", ex); }
        };
        trimRange.EditCompleted += () => { History.CommitTimingEdit(); UpdateControls(); };
        Grid.SetColumn(trimRange, 1); footer.Children.Add(trimRange);
        trimStart = TimeField("Trim start time in seconds"); trimEnd = TimeField("Trim end time in seconds");
        trimStart.Width = trimEnd.Width = 60;
        trimStart.LostKeyboardFocus += (_, _) => ChangeTrim(true); trimEnd.LostKeyboardFocus += (_, _) => ChangeTrim(false);
        trimStart.PreviewKeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Tab) { ChangeTrim(true); e.Handled = e.Key == Key.Enter; } };
        trimEnd.PreviewKeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Tab) { ChangeTrim(false); e.Handled = e.Key == Key.Enter; } };
        resetTrim = new Button { Content = "Keep whole recording", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(12, 0, 0, 0) };
        resetTrim.Click += (_, _) => { Pause(); History.SetTrim(TimeSpan.Zero, source.Duration); UpdateControls(); };
        var trimFields = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
        trimFields.Children.Add(new TextBlock { Text = "keep", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) });
        trimFields.Children.Add(trimStart);
        trimFields.Children.Add(new TextBlock { Text = "to", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) });
        trimFields.Children.Add(trimEnd);
        trimFields.Children.Add(new TextBlock { Text = "s ·", VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Resources["SecondaryBrush"], Margin = new Thickness(5, 0, 0, 0) });
        trimFields.Children.Add(trimLength); trimFields.Children.Add(resetTrim);
        Grid.SetColumn(trimFields, 2); Grid.SetColumnSpan(trimFields, 2); footer.Children.Add(trimFields);

        Grid.SetRow(play, 1);
        play.Click += (_, _) => { CommitText(); if (clock.IsRunning) Pause(); else Play(); }; footer.Children.Add(play);
        playhead = RangeSlider("Recording playhead"); playhead.Margin = new Thickness(14, 0, 0, 0);
        playhead.ValueChanged += async (_, _) =>
        {
            if (updating) return;
            try { Pause(); await SeekAsync(TimeSpan.FromSeconds(playhead.Value)); }
            catch (Exception ex) { App.LogError(App.LogDirectory, "Video playhead seek", ex); }
        };
        Grid.SetColumn(playhead, 1); Grid.SetRow(playhead, 1); footer.Children.Add(playhead);
        Grid.SetColumn(elapsed, 2); Grid.SetRow(elapsed, 1); footer.Children.Add(elapsed);

        var outputActions = new StackPanel { Orientation = Orientation.Horizontal };
        var discard = new Button { Content = "Discard…", Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(10, 0, 0, 0) };
        discard.Click += (_, _) => Close();
        outputActions.Children.Add(discard);

        if (copyVideo != null)
        {
            copyButton = new Button { Content = "Copy", ToolTip = "Copy video to clipboard  Ctrl+C", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) };
            copyButton.Click += async (_, _) => await RunExportSafeAsync(copyVideo, closeOnSuccess: false, "Copy recording");
            outputActions.Children.Add(copyButton);
        }
        if (saveGif != null)
        {
            saveGifButton = new Button { Content = "Save GIF…", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) };
            saveGifButton.Click += async (_, _) => await RunExportSafeAsync(saveGif, closeOnSuccess: false, "Save GIF");
            outputActions.Children.Add(saveGifButton);
        }

        saveButton = new Button { Content = "Save MP4…", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
        saveButton.Click += async (_, _) => await RunExportSafeAsync(saveMp4, closeOnSuccess: true, "Save recording");
        outputActions.Children.Add(saveButton);

        Grid.SetColumn(outputActions, 3); Grid.SetRow(outputActions, 1); footer.Children.Add(outputActions);
        Grid.SetRow(footer, 1); Grid.SetColumnSpan(footer, 3); root.Children.Add(footer); Content = root;

        playback.Tick += async (_, _) =>
        {
            if (closing || saving || !clock.IsRunning) return;
            try
            {
                var next = playbackStart + clock.Elapsed;
                if (next >= History.Trim.End) { Pause(); await SeekAsync(History.Trim.End); }
                else if (previewTask?.IsCompleted != false) await SeekAsync(next);
            }
            catch (Exception ex) { Pause(); App.LogError(App.LogDirectory, "Video playback tick", ex); }
        };

        PreviewKeyDown += HandleKey;
        Closing += (_, e) =>
        {
            if (saving) { e.Cancel = true; return; }
            if (!closeAfterSave && !closing && MessageBox.Show(this, "Discard this recording?", "Edit recording", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            closing = true; Pause(); lifetime.Cancel();
        };
        Closed += async (_, _) =>
        {
            try { if (previewTask != null) await previewTask; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { App.LogError(App.LogDirectory, "Video editor close", ex); }
            finally { await Task.Run(source.Dispose); lifetime.Dispose(); completion.TrySetResult(); }
        };
        SelectTool(Tool.Select);
        UpdateControls();
    }

    internal Task InitializeAsync() => SeekAsync(TimeSpan.Zero);

    internal async Task SeekAsync(TimeSpan position)
    {
        if (closing) return;
        Position = History.Trim.Clamp(position); seekVersion++;
        UpdatePlayhead();
        if (previewTask?.IsCompleted != false) previewTask = DecodeLatestAsync();
        await previewTask;
    }

    private async Task DecodeLatestAsync()
    {
        while (!closing)
        {
            long request = seekVersion; var target = Position; var trim = History.Trim;
            try
            {
                int previewWidth = Math.Min(1280, Math.Max(1, (int)Math.Ceiling(source.Width * surface.ViewScale * VisualTreeHelper.GetDpi(surface).DpiScaleX)));
                var frame = target == trim.End ? target - TimeSpan.FromTicks(1) : target;
                var image = await source.GetFrameAsync(frame, lifetime.Token, previewWidth, trim.End);
                if (closing) return;
                if (request != seekVersion) continue;
                if (History.Trim.Clamp(target) != target || frame >= History.Trim.End) { Position = History.Trim.Clamp(target); seekVersion++; UpdatePlayhead(); continue; }
                surface.Position = target; surface.SetFrame(image); PreviewSourcePosition = frame; return;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                Pause(); hint.Text = "Could not preview this frame. Your recording is still available. " + error.Message;
                return;
            }
        }
    }

    internal void AddAnnotation(Annotation annotation)
    {
        CommitText(); History.Add(annotation); UpdateControls(); surface.Refresh();
    }
    internal void SelectAnnotation(Guid? id) { CommitText(); History.Select(id); SelectTool(Tool.Select); UpdateControls(); surface.Refresh(); }
    internal void SetSelectedTiming(TimeSpan start, TimeSpan finish) { History.SetTiming(start, finish); UpdateControls(); surface.Refresh(); }
    internal void Undo() { CommitText(); var trim = History.Trim; History.Undo(); UpdateControls(); surface.Refresh(); if (History.Trim != trim) { Pause(); _ = SeekAsync(Position); } }
    internal void Redo() { CommitText(); var trim = History.Trim; History.Redo(); UpdateControls(); surface.Refresh(); if (History.Trim != trim) { Pause(); _ = SeekAsync(Position); } }

    private void ChangeTrim(bool startChanged)
    {
        var field = startChanged ? trimStart : trimEnd; var trim = History.Trim;
        if (updating || field.Text == Seconds(startChanged ? trim.Start : trim.End)) return;
        if (!TrySeconds(field.Text, out double seconds)) { UpdateControls(); return; }
        Pause(); if (startChanged) History.SetTrimStart(seconds); else History.SetTrimEnd(seconds);
        UpdateControls(); _ = SeekAsync(startChanged ? History.Trim.Start : History.Trim.End);
    }

    private void DeleteSelected() { CommitText(); History.DeleteSelected(); UpdateControls(); surface.Refresh(); }

    private void ChangeTiming(bool startChanged)
    {
        if (updating || History.Selected is not { } item || (startChanged ? begin : end).Text == Seconds(startChanged ? item.Begin : item.End)) return;
        Pause(); double minimum = History.MinimumDuration.TotalSeconds;
        if (!TrySeconds((startChanged ? begin : end).Text, out double seconds)) { UpdateControls(); return; }
        var start = startChanged ? TimeSpan.FromSeconds(Math.Clamp(seconds, 0, item.End.TotalSeconds - minimum)) : item.Begin;
        var finish = startChanged ? item.End : TimeSpan.FromSeconds(Math.Clamp(seconds, item.Begin.TotalSeconds + minimum, source.Duration.TotalSeconds));
        History.SetTiming(start, finish); UpdateControls(); surface.Refresh();
    }

    private void SelectTool(Tool? tool)
    {
        surface.ResetSizeScroll(); sizeIndicator.Hide();
        CommitText(); Pause(); surface.CancelGesture();
        surface.ActiveTool = tool;
        surface.Cursor = tool is null or Tool.Select ? Cursors.Arrow : tool == Tool.Text ? Cursors.IBeam : Cursors.Cross;
        foreach (var pair in tools) { pair.Value.Selected = pair.Key == tool; pair.Value.InvalidateVisual(); }
    }

    private void PickColor(string hex)
    {
        settings.AnnotationColor = hex;
        foreach (var button in tools.Values) { button.Accent = hex; button.InvalidateVisual(); }
        foreach (var tile in swatchTiles) { tile.Picked = tile.Hex == hex; tile.InvalidateVisual(); }
        if (textEntry != null)
        {
            var brush = AnnotationRenderer.Brush(hex);
            textEntry.Foreground = brush;
            textEntry.CaretBrush = brush;
        }
        PersistStyle();
    }

    private void PersistStyle()
    {
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.LogError(App.LogDirectory, "Saving video editor style", ex); }
    }

    // Inline text entry directly over the video canvas (no modal dialog).
    private void BeginText(PointD point)
    {
        CommitText();
        double scale = Math.Max(0.05, surface.ViewScale);
        double fontSize = settings.FontSize / scale;
        textOrigin = new(point.X + 4 / scale, point.Y + 3 / scale);
        textMaxWidth = Math.Max(80 / scale, source.Width - textOrigin.X - 4 / scale);
        var brush = AnnotationRenderer.Brush(settings.AnnotationColor);
        textEntry = new InlineVideoTextBox
        {
            MinWidth = 80 / scale,
            MaxWidth = textMaxWidth + 8 / scale,
            MinHeight = fontSize * 1.5,
            FontFamily = new FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold,
            FontSize = fontSize,
            Foreground = brush,
            CaretBrush = brush,
            Background = AnnotationRenderer.Brush("#000000", 0.35),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4 / scale, 3 / scale, 4 / scale, 3 / scale),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap
        };
        textEntry.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { CancelText(); e.Handled = true; }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { CommitText(); e.Handled = true; }
        };
        Canvas.SetLeft(textEntry, point.X);
        Canvas.SetTop(textEntry, point.Y);
        textOverlay.Children.Add(textEntry);
        textEntry.Focus();
    }

    private void CancelText()
    {
        if (textEntry is not { } entry) return;
        textOverlay.Children.Remove(entry);
        textEntry = null;
        surface.Focus();
    }

    private void CommitText()
    {
        if (textEntry is not { } entry) return;
        string text = entry.Text;
        double fontSize = entry.FontSize;
        textOverlay.Children.Remove(entry);
        textEntry = null;
        if (string.IsNullOrWhiteSpace(text)) return;
        double scale = Math.Max(0.05, surface.ViewScale);
        History.Add(new(Tool.Text, [textOrigin], settings.AnnotationColor, settings.LineWidth / scale, fontSize, text, MaxWidth: textMaxWidth));
        UpdateControls(); surface.Refresh();
    }

    internal void Play()
    {
        if (saving || closing) return;
        if (Position < History.Trim.Start || Position >= History.Trim.End) { Position = History.Trim.Start; seekVersion++; }
        playbackStart = Position; clock.Restart(); playback.Start(); play.Content = "Pause";
    }

    internal void Pause() { clock.Stop(); playback.Stop(); play.Content = "Play"; }

    internal async Task PrepareExportAsync()
    {
        Pause();
        if (previewTask != null) await previewTask;
        await source.SuspendPreviewAsync(lifetime.Token);
    }

    private async Task RunExportSafeAsync(Func<VideoEdit, Task<bool>> exporter, bool closeOnSuccess, string errorTitle)
    {
        if (saving || closing) return;
        ChangeTrim(true); ChangeTrim(false); ChangeTiming(true); ChangeTiming(false);
        Pause(); CommitText(); surface.CancelGesture(); History.CommitTimingEdit();
        saving = true; IsEnabled = false;
        bool completed = false;
        try
        {
            await PrepareExportAsync();
            completed = await exporter(new VideoEdit(History.ExportSnapshot(), History.Trim));
        }
        catch (Exception error)
        {
            App.LogError(App.LogDirectory, errorTitle, error);
            if (!closing) MessageBox.Show(this, "The recording could not be exported.\n\n" + error.Message, errorTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { saving = false; IsEnabled = true; }
        if ((completed && closeOnSuccess) || closeWhenSaveFinishes) { closeAfterSave = true; Close(); }
        else if (!closing) { Activate(); Focus(); }
    }

    private void UpdateControls(bool rebuildList = true)
    {
        updating = true;
        try
        {
            if (rebuildList)
            {
                marks.Items.Clear();
                for (int index = 0; index < History.Items.Count; index++)
                {
                    var item = History.Items[index]; string label = item.Annotation.Tool == Tool.Text ? item.Annotation.Text.Replace('\n', ' ') : item.Annotation.Tool.ToString();
                    if (History.Trim.Clip([item]).Length == 0) label += " (trimmed out)";
                    var row = new ListBoxItem { Content = $"{index + 1}. {label}", Tag = item.Id, ToolTip = $"{Time(item.Begin)} – {Time(item.End)}", Padding = new Thickness(5, 6, 5, 6), Foreground = Foreground };
                    marks.Items.Add(row); if (item.Id == History.SelectedId) marks.SelectedItem = row;
                }
            }
            var selected = History.Selected;
            timing.Visibility = selected != null ? Visibility.Visible : Visibility.Collapsed;
            if (selected != null)
            {
                range.SetRange(selected.Begin.TotalSeconds, selected.End.TotalSeconds);
                begin.Text = selected.Begin.TotalSeconds.ToString("0.00", CultureInfo.CurrentCulture); end.Text = selected.End.TotalSeconds.ToString("0.00", CultureInfo.CurrentCulture);
                beginLabel.Text = "From  " + Time(selected.Begin); endLabel.Text = "Until  " + Time(selected.End);
                hint.Text = "Drag the two handles to set when the selected annotation appears. Its position stays fixed.";
            }
            else hint.Text = "Pause the video and draw with the screenshot tools. Every new annotation starts out visible for the whole clip.";
            var trim = History.Trim;
            trimRange.SetRange(trim.Start.TotalSeconds, trim.End.TotalSeconds);
            trimStart.Text = Seconds(trim.Start); trimEnd.Text = Seconds(trim.End);
            trimLength.Text = trim.Length.TotalSeconds.ToString("0.00", CultureInfo.CurrentCulture) + " s kept";
            range.SetKept(trim.Start.TotalSeconds, trim.End.TotalSeconds);
            resetTrim.IsEnabled = trim != VideoTrim.Whole(source.Duration);
            undo.IsEnabled = History.CanUndo; redo.IsEnabled = History.CanRedo;
            delete.IsEnabled = entire.IsEnabled = selected != null;
            thicknessSlider.Value = settings.LineWidth;
        }
        finally { updating = false; }
        UpdatePlayhead();
    }

    private void UpdatePlayhead()
    {
        bool previous = updating; updating = true;
        playhead.Value = Position.TotalSeconds; elapsed.Text = $"{Time(Position)} / {Time(source.Duration)}"; updating = previous;
    }

    private static TextBox TimeField(string label)
    {
        var field = new TextBox { Padding = new Thickness(6, 4, 6, 4), MinWidth = 60 };
        AutomationProperties.SetName(field, label); return field;
    }

    private Slider RangeSlider(string label)
    {
        var slider = new Slider { Minimum = 0, Maximum = source.Duration.TotalSeconds, SmallChange = 1.0 / 30, LargeChange = 1, TickFrequency = 1.0 / 30, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Margin = new Thickness(0, 2, 0, 10) };
        AutomationProperties.SetName(slider, label); return slider;
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (saving) return;
        var modifiers = Keyboard.Modifiers;
        if ((modifiers & ModifierKeys.Control) != 0 && e.Key == Key.S) { _ = RunExportSafeAsync(saveMp4, closeOnSuccess: true, "Save recording"); e.Handled = true; return; }
        if (textEntry != null || e.OriginalSource is TextBox) return;
        if ((modifiers & ModifierKeys.Control) != 0 && e.Key == Key.C && copyVideo != null) { _ = RunExportSafeAsync(copyVideo, closeOnSuccess: false, "Copy recording"); e.Handled = true; }
        else if ((modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Z) { if ((modifiers & ModifierKeys.Shift) != 0) Redo(); else Undo(); e.Handled = true; }
        else if ((modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Y) { Redo(); e.Handled = true; }
        else if (e.Key == Key.Delete || e.Key == Key.Back) { DeleteSelected(); e.Handled = true; }
        else if (e.Key == Key.Space && e.OriginalSource is not Slider and not Button) { if (clock.IsRunning) Pause(); else Play(); e.Handled = true; }
        else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (modifiers == ModifierKeys.None && TryKeyToChar(e.Key, out char keyChar) && ToolShortcuts.FromKeyChar(keyChar) is { } tool)
        {
            SelectTool(surface.ActiveTool == tool ? Tool.Select : tool);
            e.Handled = true;
        }
    }

    private static bool TryKeyToChar(Key key, out char ch)
    {
        if (key is >= Key.A and <= Key.Z) { ch = (char)('A' + (key - Key.A)); return true; }
        if (key is >= Key.D0 and <= Key.D9) { ch = (char)('0' + (key - Key.D0)); return true; }
        ch = '\0';
        return false;
    }

    internal void CloseFixture() { closeAfterSave = true; Close(); }
    internal void CloseForShutdown() { closeAfterSave = true; if (saving) closeWhenSaveFinishes = true; else Close(); }
    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.00", CultureInfo.CurrentCulture);
    private static bool TrySeconds(string text, out double seconds)
        => (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out seconds) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) && double.IsFinite(seconds);
    private static string Time(TimeSpan time) => $"{(int)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds / 100}";

    private sealed class SwatchTile : Button
    {
        public string Hex { get; }
        public bool Picked { get; set; }
        public SwatchTile(string hex, Action click)
        {
            Hex = hex; Width = Height = 22; ToolTip = hex; OverridesDefaultStyle = true; FocusVisualStyle = null;
            AutomationProperties.SetName(this, hex); Click += (_, _) => click();
            IsKeyboardFocusWithinChanged += (_, _) => InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 22, 22));
            dc.DrawEllipse(AnnotationRenderer.Brush(Hex), new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.35), 1), new(11, 11), 8, 8);
            if (Picked || IsKeyboardFocused) dc.DrawEllipse(null, new Pen(Brushes.White, 1.5), new(11, 11), 10, 10);
        }
    }

    private sealed class InlineVideoTextBox : TextBox
    {
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var pen = new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.8), Math.Max(1, FontSize / 16)) { DashStyle = new DashStyle([3.0, 3.0], 0) };
            dc.DrawRectangle(null, pen, new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1)));
        }
    }
}
