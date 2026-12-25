import AppKit
import AVFoundation
import UniformTypeIdentifiers

/// Selection → live recording → Stop → timed annotations → save-time quality / GIF / clipboard.
/// Keeping the frozen screenshot overlay out of this lifecycle ensures the recorded screen is live.
final class RecordingCoordinator {
    static let shared = RecordingCoordinator()
    private enum Phase { case starting, recording, stopping, editing, saving }
    private enum ExportFormat { case mp4, gif }

    private var phase: Phase?
    private var session: ScreenRecordingSession?
    private var recordingPanel: RecordingPanel?
    private var recordingOutline: RecordingOutlinePanel?
    private var clickHighlight: ClickHighlightOverlay?
    private var savePanel: NSSavePanel?
    private var exportPanel: RecordingExportPanel?
    private var editor: VideoEditorWindow?
    private var startTask: Task<Void, Never>?
    private var saveTask: Task<Void, Never>?
    private var exportTask: Task<Void, Error>?
    private var isTerminating = false

    private init() {}
    var isBusy: Bool { phase != nil }

    /// Recordings live only in a temporary folder until the user saves them.
    var unsavedWork: UnsavedWork? {
        guard let phase else { return nil }
        return .recording(canSave: phase == .editing)
    }

    func begin(display: CapturedDisplay, selection: CGRect) {
        guard !isBusy, !isTerminating else { return }
        let selection = selection.intersection(CGRect(origin: .zero, size: display.frame.size))
        guard selection.width >= 8, selection.height >= 8 else { return }
        do {
            let settings = Settings.shared
            let session = try ScreenRecordingSession(display: display, selection: selection,
                                                     is60FPS: settings.record60FPS)
            self.session = session
            phase = .starting
            session.onStarted = { [weak self, weak session] in
                guard let self, let session, self.session === session,
                      self.phase == .starting, !self.isTerminating else { return }
                self.phase = .recording
                self.recordingPanel?.started { [weak session] in session?.duration ?? 0 }
                Log.debug("Live recording started", Log.capture)
            }
            observeFinish(of: session)
            let panel = RecordingPanel(screen: display.screen, selection: selection) { [weak self] in self?.stop() }
            recordingPanel = panel
            let outline = RecordingOutlinePanel(screen: display.screen, selection: selection)
            recordingOutline = outline
            outline.orderFrontRegardless()
            panel.orderFrontRegardless()

            var exceptedIDs: Set<CGWindowID> = []
            if settings.highlightClicks {
                let highlight = ClickHighlightOverlay(screen: display.screen, selection: selection)
                highlight.start()
                clickHighlight = highlight
                exceptedIDs.insert(highlight.windowID)
            }

            let options = RecordingOptions(
                includeCursor: settings.captureCursor,
                recordMicrophone: settings.recordMicrophone,
                recordSystemAudio: settings.recordSystemAudio,
                record60FPS: settings.record60FPS,
                exceptingWindowIDs: exceptedIDs
            )
            startTask = Task {
                do {
                    try await session.start(displayID: display.displayID, selection: selection, options: options)
                } catch {
                    session.failed(error)
                }
            }
        } catch {
            OutputService.presentError(error.localizedDescription)
        }
    }

    private func observeFinish(of session: ScreenRecordingSession) {
        session.onFinished = { [weak self, weak session] result in
            guard let self, let session, self.session === session, !self.isTerminating else { return }
            self.finished(result, session: session)
        }
    }

    private func stop() {
        guard phase == .recording, let session else { return }
        phase = .stopping
        closeRecordingPanel()
        Task { await session.stop() }
    }

    private func finished(_ result: Result<URL, Error>, session: ScreenRecordingSession) {
        closeRecordingPanel()
        phase = .saving
        saveTask = Task { [weak self] in
            guard let self else { return }
            await self.startTask?.value
            await session.stop()
            guard !self.isTerminating else { return }
            // A stream can stop with an error after writing a complete movie, for
            // example when sharing ends from the menu bar. Keep anything playable.
            if let duration = await session.playableDuration() {
                if case .failure(let error) = result {
                    Log.capture.notice("Recording kept after error: \(error.localizedDescription, privacy: .public)")
                }
                self.presentEditor(source: session.sourceURL, size: session.size,
                                   duration: duration, is60FPS: session.is60FPS)
                return
            }
            switch result {
            case .success:
                OutputService.presentError(RecordingError.empty.localizedDescription)
            case .failure(let error):
                if error is CancellationError { break }
                if case CaptureError.permissionDenied = error {
                    ScreenRecordingPermission.request()
                    ScreenRecordingPermission.presentDeniedAlert()
                } else {
                    OutputService.presentError(error.localizedDescription)
                }
            }
            self.reset()
        }
    }

    private func presentEditor(source: URL, size: CGSize, duration: TimeInterval, is60FPS: Bool) {
        phase = .editing
        let window = VideoEditorWindow(source: source, duration: duration, sourceSize: size)
        window.onSave = { [weak self] edit in
            self?.beginExport(source: source, size: size, edit: edit, format: .mp4, is60FPS: is60FPS)
        }
        window.onSaveGIF = { [weak self] edit in
            self?.beginExport(source: source, size: size, edit: edit, format: .gif, is60FPS: is60FPS)
        }
        window.onCopy = { [weak self] edit in
            self?.beginCopy(source: source, size: size, edit: edit, is60FPS: is60FPS)
        }
        window.onDiscard = { [weak self] in
            guard let self, self.phase == .editing else { return }
            if self.shouldDiscard() { self.reset() }
        }
        editor = window
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    private func beginExport(source: URL, size: CGSize, edit: VideoEdit, format: ExportFormat, is60FPS: Bool) {
        guard phase == .editing, !isTerminating else { return }
        phase = .saving
        editor?.orderOut(nil)
        saveTask = Task {
            if await chooseDestination(source: source, size: size, edit: edit, format: format, is60FPS: is60FPS) {
                reset()
            } else if !isTerminating {
                phase = .editing
                editor?.makeKeyAndOrderFront(nil)
            }
        }
    }

    private func beginCopy(source: URL, size: CGSize, edit: VideoEdit, is60FPS: Bool) {
        guard phase == .editing, !isTerminating else { return }
        phase = .saving
        let quality = Settings.shared.recordingQuality
        let clipboardDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("Slightshot-Clipboard", isDirectory: true)
        try? FileManager.default.createDirectory(at: clipboardDir, withIntermediateDirectories: true)
        let destination = clipboardDir.appendingPathComponent(recordingFilename(size: size, ext: "mp4"))

        saveTask = Task { [weak self] in
            guard let self else { return }
            let progress = RecordingExportPanel(title: "Copying recording…") { [weak self] in
                self?.exportTask?.cancel()
            }
            self.exportPanel = progress
            progress.makeKeyAndOrderFront(nil)

            let onProgress: @Sendable (Double) -> Void = { [weak progress] fraction in
                Task { @MainActor [weak progress] in progress?.update(progress: fraction) }
            }
            let task = Task {
                try await RecordingExport.save(
                    source: source, to: destination, quality: quality,
                    annotations: edit.annotations, trim: edit.trim, allow60FPS: is60FPS,
                    onProgress: onProgress
                )
            }
            self.exportTask = task
            do {
                try await task.value
                self.closeExportPanel()
                OutputService.copyFileToClipboard(destination)
                OutputService.playShutter()
                self.phase = .editing
                self.editor?.hint.stringValue = "Copied clip to clipboard."
            } catch {
                self.closeExportPanel()
                self.phase = .editing
                if !(error is CancellationError), !self.isTerminating {
                    OutputService.presentError(error.localizedDescription)
                }
            }
        }
    }

    private func chooseDestination(
        source: URL, size: CGSize, edit: VideoEdit, format: ExportFormat, is60FPS: Bool
    ) async -> Bool {
        var proposedURL: URL?
        let ext = format == .gif ? "gif" : "mp4"
        let contentType: UTType = format == .gif ? .gif : .mpeg4Movie

        while !isTerminating, !Task.isCancelled {
            let panel = NSSavePanel()
            panel.title = format == .gif ? "Save GIF" : "Save recording"
            panel.prompt = "Save"
            panel.allowedContentTypes = [contentType]
            panel.canCreateDirectories = true
            panel.directoryURL = proposedURL?.deletingLastPathComponent() ?? Settings.shared.saveDirectory
            panel.nameFieldStringValue = proposedURL?.lastPathComponent ?? recordingFilename(size: size, ext: ext)
            let qualityView = RecordingQualityView(quality: Settings.shared.recordingQuality, sourceSize: size)
            panel.accessoryView = qualityView
            savePanel = panel
            NSApp.activate(ignoringOtherApps: true)
            let response = panel.runModal()
            savePanel = nil
            guard !isTerminating, !Task.isCancelled else { return false }
            guard response == .OK, let destination = panel.url else { return false }
            proposedURL = destination
            let quality = qualityView.quality
            Settings.shared.recordingQuality = quality

            let title = format == .gif ? "Saving GIF…" : "Saving recording…"
            let progress = RecordingExportPanel(title: title) { [weak self] in
                self?.exportTask?.cancel()
            }
            exportPanel = progress
            progress.makeKeyAndOrderFront(nil)

            let onProgress: @Sendable (Double) -> Void = { [weak progress] fraction in
                Task { @MainActor [weak progress] in progress?.update(progress: fraction) }
            }
            let task = Task {
                if format == .gif {
                    try await GifExport.save(
                        source: source, to: destination, quality: quality,
                        annotations: edit.annotations, trim: edit.trim, onProgress: onProgress
                    )
                } else {
                    try await RecordingExport.save(
                        source: source, to: destination, quality: quality,
                        annotations: edit.annotations, trim: edit.trim, allow60FPS: is60FPS,
                        onProgress: onProgress
                    )
                }
            }
            exportTask = task
            do {
                try await task.value
                closeExportPanel()
                Log.debug("Recording saved: \(destination.lastPathComponent), \(quality.title)", Log.output)
                if Settings.shared.showNotification {
                    let thumb = await firstFrameThumbnail(of: destination, isGIF: format == .gif)
                    SaveNotification.post(savedRecording: destination, thumbnail: thumb)
                }
                return true
            } catch {
                closeExportPanel()
                guard !isTerminating, !Task.isCancelled else { return false }
                if error is CancellationError { return false }
                let alert = NSAlert()
                alert.alertStyle = .warning
                alert.messageText = "The recording could not be saved"
                alert.informativeText = error.localizedDescription
                    + "\n\nYour recording and annotations are still available. Retry or return to the editor."
                alert.addButton(withTitle: "Try Again")
                alert.addButton(withTitle: "Back to Editor")
                if alert.runModal() == .alertSecondButtonReturn { return false }
            }
        }
        return false
    }

    private func firstFrameThumbnail(of url: URL, isGIF: Bool) async -> CGImage? {
        if isGIF {
            guard let source = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
            return CGImageSourceCreateImageAtIndex(source, 0, nil)
        }
        let generator = AVAssetImageGenerator(asset: AVURLAsset(url: url))
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: 640, height: 640)
        return try? await generator.image(at: .zero).image
    }

    private func recordingFilename(size: CGSize, ext: String) -> String {
        let screenshotName = OutputService.filename(size: size)
        let name = screenshotName.hasPrefix("Screenshot ")
            ? "Recording " + screenshotName.dropFirst("Screenshot ".count)
            : "Recording " + screenshotName
        return "\(name).\(ext)"
    }

    private func shouldDiscard() -> Bool {
        let alert = NSAlert()
        alert.messageText = "Discard this recording?"
        alert.informativeText = "The recording and its annotations will be removed."
        alert.addButton(withTitle: "Keep Editing")
        alert.addButton(withTitle: "Discard Recording")
        return alert.runModal() == .alertSecondButtonReturn
    }

    private func closeRecordingPanel() {
        clickHighlight?.stop()
        clickHighlight = nil
        recordingOutline?.close()
        recordingOutline = nil
        recordingPanel?.close()
        recordingPanel = nil
    }

    private func closeExportPanel() {
        exportPanel?.close()
        exportPanel = nil
        exportTask = nil
    }

    private func reset() {
        closeRecordingPanel()
        closeExportPanel()
        editor?.delegate = nil
        editor?.close()
        editor = nil
        session?.cleanUp()
        session = nil
        startTask = nil
        saveTask = nil
        phase = nil
    }

    func saveBeforeQuitting() async -> Bool {
        guard phase == .editing, let editor else { return false }
        editor.saveRecording()
        await saveTask?.value
        return phase == nil
    }

    func discardForTermination() {
        isTerminating = true
        savePanel?.cancel(nil)
        startTask?.cancel()
        exportTask?.cancel()
        saveTask?.cancel()
        reset()
    }
}
