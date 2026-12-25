using Slightshot.Core;

internal static class V180FeatureChecks
{
    internal static int Run()
    {
        int checks = 0;
        void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("v1.8.0 check failed: " + message);
            checks++;
        }

        // 1. slightshot:// URL scheme parsing
        Require(LaunchArguments.TryParse(["slightshot://capture-area"], out var cmd1) && cmd1 == LaunchCommand.CaptureArea, "slightshot://capture-area parses");
        Require(LaunchArguments.TryParse(["SLIGHTSHOT://CAPTURE-FULL/"], out var cmd2) && cmd2 == LaunchCommand.SaveFullScreen, "uppercase slightshot://capture-full/ parses");
        Require(LaunchArguments.TryParse(["slightshot://copy-full"], out var cmd3) && cmd3 == LaunchCommand.CopyFullScreen, "slightshot://copy-full parses");
        foreach (string bad in new[] { "slightshot://unknown", "slightshot://capture-area/extra", "https://capture-area", "slightshot://" })
            Require(!LaunchArguments.TryParse([bad], out _), $"invalid URL {bad} rejected");

        // 2. New tools & shortcuts
        Require(ToolShortcuts.FromKeyChar('v') == Tool.Select, "V maps to Select");
        Require(ToolShortcuts.FromKeyChar('P') == Tool.Pen, "P maps to Pen");
        Require(ToolShortcuts.FromKeyChar('l') == Tool.Line, "L maps to Line");
        Require(ToolShortcuts.FromKeyChar('a') == Tool.Arrow, "A maps to Arrow");
        Require(ToolShortcuts.FromKeyChar('r') == Tool.Rectangle, "R maps to Rectangle");
        Require(ToolShortcuts.FromKeyChar('o') == Tool.Ellipse, "O maps to Ellipse");
        Require(ToolShortcuts.FromKeyChar('h') == Tool.Spotlight, "H maps to Spotlight");
        Require(ToolShortcuts.FromKeyChar('m') == Tool.Marker, "M maps to Marker");
        Require(ToolShortcuts.FromKeyChar('t') == Tool.Text, "T maps to Text");
        Require(ToolShortcuts.FromKeyChar('b') == Tool.Blur, "B maps to Blur");
        Require(ToolShortcuts.FromKeyChar('x') == Tool.Pixelate, "X maps to Pixelate");
        Require(ToolShortcuts.FromKeyChar('n') == Tool.Step, "N maps to Step");
        Require(ToolShortcuts.FromKeyChar('0') == Tool.Select, "0 maps to Select");
        Require(ToolShortcuts.FromKeyChar('1') == Tool.Pen, "1 maps to Pen");
        Require(ToolShortcuts.FromKeyChar('9') == Tool.Blur, "9 maps to Blur");
        Require(ToolShortcuts.FromKeyChar('z') == null, "unmapped key returns null");
        Require(AnnotationSizeScroll.Supports(Tool.Ellipse), "Ellipse supports wheel thickness adjustment");
        Require(!AnnotationSizeScroll.Supports(Tool.Select) && !AnnotationSizeScroll.Supports(Tool.Spotlight), "Select/Spotlight ignore wheel size");

        // 3. AnnotationGeometry hit-test & move for Ellipse, Spotlight, Rectangle, Arrow, Text, Step
        var ellipse = new Annotation(Tool.Ellipse, [new(100, 100), new(200, 160)], "#FF3B30", 3);
        Require(AnnotationGeometry.HitTest(ellipse, new(150, 100)), "hit-test detects ellipse top perimeter");
        Require(!AnnotationGeometry.HitTest(ellipse, new(150, 130)), "hit-test ignores hollow ellipse interior");
        var movedEllipse = AnnotationGeometry.MoveBy(ellipse, 20, -10);
        Require(movedEllipse.Points[0] == new PointD(120, 90) && movedEllipse.Points[1] == new PointD(220, 150), "MoveBy offsets all points");

        var spotlight = new Annotation(Tool.Spotlight, [new(50, 50), new(150, 120)], "#FF3B30", 3);
        Require(AnnotationGeometry.HitTest(spotlight, new(100, 85)), "hit-test detects spotlight interior");
        Require(!AnnotationGeometry.HitTest(spotlight, new(10, 10)), "hit-test rejects outside spotlight");

        var text = new Annotation(Tool.Text, [new(40, 40)], "#FFFFFF", 3, FontSize: 18, Text: "Hello", MaxWidth: 120);
        Require(AnnotationGeometry.HitTest(text, new(55, 48), measuredTextWidth: 60, measuredTextHeight: 24), "hit-test detects text box");
        Require(!AnnotationGeometry.HitTest(text, new(200, 200), measuredTextWidth: 60, measuredTextHeight: 24), "hit-test rejects outside text box");

        // 4. AnnotationHistory remove & replace undo/redo
        var history = new AnnotationHistory();
        history.Add(ellipse);
        history.Add(spotlight);
        history.Add(text);
        Require(history.RemoveAt(1) && history.Count == 2, "RemoveAt deletes selected annotation");
        Require(history.Undo() && history.Count == 3 && ReferenceEquals(history[1], spotlight), "Undo restores deleted annotation at original index");
        Require(history.Redo() && history.Count == 2, "Redo re-applies deletion");
        var beforeMove = history.Snapshot();
        history.PreviewReplaceAt(0, movedEllipse);
        history.CommitSnapshot(beforeMove);
        Require(ReferenceEquals(history[0], movedEllipse), "Committed move updates annotation");
        Require(history.Undo() && ReferenceEquals(history[0], ellipse), "Undo reverses move in one step");
        Require(history.Redo() && ReferenceEquals(history[0], movedEllipse), "Redo reapplies move");
        var editedText = text with { Text = "Updated" };
        Require(history.ReplaceAt(1, editedText) && history[1].Text == "Updated", "ReplaceAt edits text annotation");
        Require(history.Undo() && history[1].Text == "Hello", "Undo restores previous text");

        // 5. RasterEffects zero-size & non-positive guard
        byte[] empty = [];
        RasterEffects.Blur(empty, 0, 0, 8);
        RasterEffects.Blur(empty, 0, 10, 8);
        RasterEffects.Blur(empty, 10, 0, 8);
        RasterEffects.Blur(empty, -4, 10, 8);
        RasterEffects.Pixelate(empty, 0, 0, 12);
        RasterEffects.Pixelate(empty, -2, 5, 12);
        checks++;

        // 6. Multi-threaded + SIMD large-frame (720p) BgraToNv12 and Nv12ToBgra parity with scalar
        const int w = 1280, h = 720;
        var rng = new Random(180);
        byte[] bgra = new byte[w * h * 4];
        rng.NextBytes(bgra);
        byte[] nv12Simd = new byte[w * h * 3 / 2], nv12Scalar = new byte[w * h * 3 / 2];
        BgraToNv12.Convert(bgra, nv12Simd, w, h, true);
        BgraToNv12.Convert(bgra, nv12Scalar, w, h, false);
        Require(nv12Simd.SequenceEqual(nv12Scalar), "720p parallel SIMD BgraToNv12 matches scalar byte-for-byte");

        byte[] decodedSimd = new byte[w * h * 4], decodedScalar = new byte[w * h * 4];
        Nv12ToBgra.Convert(nv12Simd.AsSpan(0, w * h), nv12Simd.AsSpan(w * h), decodedSimd, w, h, w, Nv12Matrix.Bt709, false, true);
        Nv12ToBgra.Convert(nv12Simd.AsSpan(0, w * h), nv12Simd.AsSpan(w * h), decodedScalar, w, h, w, Nv12Matrix.Bt709, false, false);
        Require(decodedSimd.SequenceEqual(decodedScalar), "720p parallel SIMD Nv12ToBgra matches scalar byte-for-byte");

        // 7. QuitGuard logic
        Require(QuitGuard.Evaluate(false, false) == QuitPromptKind.None, "clean app quits without prompt");
        Require(QuitGuard.Evaluate(true, false) == QuitPromptKind.UnsavedScreenshot, "annotated overlay triggers screenshot quit prompt");
        Require(QuitGuard.Evaluate(false, true) == QuitPromptKind.UnsavedRecording, "recording/video editor triggers recording quit prompt");
        Require(QuitGuard.Evaluate(true, true) == QuitPromptKind.UnsavedRecording, "recording takes precedence over overlay");

        // 8. ExportStagingCleanup & reserved names
        Require(OutputNaming.IsReservedDeviceName("CON") && OutputNaming.IsReservedDeviceName("nul.mp4") && OutputNaming.IsReservedDeviceName("COM1.gif"), "reserved device names detected");
        Require(!OutputNaming.IsReservedDeviceName("recording.mp4") && !OutputNaming.IsReservedDeviceName("console.mp4"), "normal names allowed");

        string tempRoot = Path.Combine(Path.GetTempPath(), "slightshot-staging-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            string customDir = Path.Combine(tempRoot, "custom");
            string defaultDir = Path.Combine(tempRoot, "default");
            string manifest = Path.Combine(tempRoot, "export-folders.txt");
            Directory.CreateDirectory(customDir);
            Directory.CreateDirectory(defaultDir);
            string oldMp4 = Path.Combine(customDir, ".slightshot-abandoned.mp4");
            string oldGif = Path.Combine(defaultDir, ".slightshot-abandoned.gif");
            string freshMp4 = Path.Combine(customDir, ".slightshot-active.mp4");
            string normalMp4 = Path.Combine(customDir, "Recording.mp4");
            File.WriteAllBytes(oldMp4, [1]);
            File.WriteAllBytes(oldGif, [2]);
            File.WriteAllBytes(freshMp4, [3]);
            File.WriteAllBytes(normalMp4, [4]);
            DateTime now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(oldMp4, now - TimeSpan.FromMinutes(10));
            File.SetLastWriteTimeUtc(oldGif, now - TimeSpan.FromMinutes(10));
            File.SetLastWriteTimeUtc(freshMp4, now - TimeSpan.FromSeconds(10));
            ExportStagingCleanup.RememberFolder(manifest, customDir);
            int removed = ExportStagingCleanup.Sweep(manifest, defaultDir, now);
            Require(removed == 2, $"abandoned staging sweep removed 2 files (got {removed})");
            Require(!File.Exists(oldMp4) && !File.Exists(oldGif), "abandoned staging files deleted");
            Require(File.Exists(freshMp4) && File.Exists(normalMp4), "fresh staging and user files preserved");
        }
        finally { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }

        Console.WriteLine($"v1.8.0 checks passed ({checks}); BgraToNv12 SIMD={BgraToNv12.IsSimdSupported}, Nv12ToBgra SIMD={Nv12ToBgra.IsSimdSupported}.");
        return checks;
    }
}
