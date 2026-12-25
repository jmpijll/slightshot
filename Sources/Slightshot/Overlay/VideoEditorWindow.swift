import AppKit
import AVFoundation
import CoreImage

/// The recording stays owned by its coordinator until Save succeeds or Discard is confirmed.
final class VideoEditorWindow: NSWindow, NSWindowDelegate {
    var onSave: ((VideoEdit) -> Void)?
    var onSaveGIF: ((VideoEdit) -> Void)?
    var onCopy: ((VideoEdit) -> Void)?
    var onDiscard: (() -> Void)?
    let canvas: VideoCanvasView
    let duration: TimeInterval
    private let player: AVPlayer
    private let output: AVPlayerItemVideoOutput
    private let imageGenerator: VideoFrameGenerator
    private let context = CIContext()
    private let scrubber = NSSlider()
    private let clock = NSTextField(labelWithString: "")
    private let play = NSButton(title: "Play", target: nil, action: nil)
    let picker = NSPopUpButton()
    let fromField = NSTextField()
    let toField = NSTextField()
    let range = VideoRangeControl()
    let trimFromField = NSTextField()
    let trimToField = NSTextField()
    let trimLength = NSTextField(labelWithString: "")
    let trimControl = VideoRangeControl()
    var wholeTrimButton: NSButton?
    var wholeAnnotationButton: NSButton?
    let hint = NSTextField(labelWithString: "Pause to draw. Select a mark to set when it appears.")
    var toolButtons: [Tool: ToolbarButton] = [:]
    var undoButton: ToolbarButton?
    var redoButton: ToolbarButton?
    var deleteButton: NSButton?
    private var timer: Timer?
    private var seekTask: Task<Void, Never>?
    private var seekRevision = 0
    private var playbackRevision = 0
    private var isSeeking = false
    var edit: VideoEdit
    var undoStates: [VideoEdit] = []
    var redoStates: [VideoEdit] = []
    var changeOrigin: VideoEdit?
    var selectedID: UUID?

    var trim: VideoTrim { edit.trim }
    var currentTime: TimeInterval { canvas.time }

    init(source: URL, duration: TimeInterval, sourceSize: CGSize) {
        self.duration = duration
        edit = VideoEdit(trim: .whole(duration))
        canvas = VideoCanvasView(sourceSize: sourceSize)
        canvas.color = Settings.shared.annotationColor
        canvas.lineWidth = Settings.shared.lineWidth
        canvas.fontSize = Settings.shared.fontSize

        let asset = AVURLAsset(url: source)
        imageGenerator = VideoFrameGenerator(asset: asset)

        let item = AVPlayerItem(asset: asset)
        output = AVPlayerItemVideoOutput(pixelBufferAttributes: [
            kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
        ])
        output.suppressesPlayerRendering = true
        item.add(output)
        player = AVPlayer(playerItem: item)
        player.isMuted = true

        super.init(contentRect: CGRect(x: 0, y: 0, width: 1040, height: 760),
            styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        title = "Edit Recording"
        isReleasedWhenClosed = false
        minSize = CGSize(width: 720, height: 540)
        delegate = self
        buildContent()
        canvas.onPause = { [weak self] in self?.pause() }
        canvas.onCommit = { [weak self] annotation in self?.add(annotation) }
        canvas.onSelect = { [weak self] id in self?.select(id) }
        canvas.onFontSizeChange = { size in Settings.shared.fontSize = Double(size) }
        refreshControls()
        center()
        scheduleSeek(0)
    }

    private func buildContent() {
        guard let host = contentView else { return }
        let tools = makeTools()
        let transport = NSStackView(views: [play, scrubber, clock])
        transport.spacing = 12
        play.target = self
        play.action = #selector(togglePlayback)
        play.widthAnchor.constraint(equalToConstant: 64).isActive = true
        scrubber.minValue = 0
        scrubber.maxValue = duration
        scrubber.isContinuous = true
        scrubber.target = self
        scrubber.action = #selector(scrub)
        scrubber.setAccessibilityLabel("Video playhead")
        clock.font = .monospacedDigitSystemFont(ofSize: 12, weight: .regular)
        clock.widthAnchor.constraint(equalToConstant: 120).isActive = true
        let trimControls = makeTrimControls()
        let annotationControls = makeAnnotationControls()
        range.duration = duration
        range.onBeginChange = { [weak self] in
            guard let self else { return }
            self.canvas.commitTextEntry()
            self.pause()
            self.beginChange()
        }
        range.onChange = { [weak self] start, end in self?.updateRange(start: start, end: end) }
        range.onEndChange = { [weak self] in self?.endChange() }
        range.toolTip = "Drag the left and right handles to choose when the selected annotation appears."
        range.heightAnchor.constraint(equalToConstant: 36).isActive = true
        hint.font = .systemFont(ofSize: 12)
        hint.textColor = .secondaryLabelColor
        let copyButton = NSButton(title: "Copy", target: self, action: #selector(copyRecording))
        copyButton.bezelStyle = .rounded
        copyButton.toolTip = "Copy clip to clipboard  ⌘C"
        let saveGIF = NSButton(title: "Save GIF…", target: self, action: #selector(saveGIFRecording))
        saveGIF.bezelStyle = .rounded
        let save = NSButton(title: "Save MP4…", target: self, action: #selector(saveRecording))
        save.bezelStyle = .rounded
        save.keyEquivalent = "s"
        save.keyEquivalentModifierMask = .command
        let discard = NSButton(title: "Discard…", target: self, action: #selector(discardRecording))
        discard.bezelStyle = .rounded
        let spacer = NSView()
        let footer = NSStackView(views: [hint, spacer, discard, copyButton, saveGIF, save])
        footer.spacing = 10
        let column = NSStackView(views: [tools, canvas, transport, trimControls, trimControl,
                                         annotationControls, range, footer])
        column.orientation = .vertical
        column.alignment = .leading
        column.spacing = 12
        column.translatesAutoresizingMaskIntoConstraints = false
        host.addSubview(column)
        NSLayoutConstraint.activate([
            column.leadingAnchor.constraint(equalTo: host.leadingAnchor, constant: 20),
            column.trailingAnchor.constraint(equalTo: host.trailingAnchor, constant: -20),
            column.topAnchor.constraint(equalTo: host.topAnchor, constant: 16),
            column.bottomAnchor.constraint(equalTo: host.bottomAnchor, constant: -16),
            canvas.widthAnchor.constraint(equalTo: column.widthAnchor),
            canvas.heightAnchor.constraint(greaterThanOrEqualToConstant: 240),
            transport.widthAnchor.constraint(equalTo: column.widthAnchor),
            trimControl.widthAnchor.constraint(equalTo: column.widthAnchor),
            range.widthAnchor.constraint(equalTo: column.widthAnchor),
            footer.widthAnchor.constraint(equalTo: column.widthAnchor),
        ])
    }

    private func makeTools() -> NSView {
        var buttons: [NSView] = []
        for tool in Tool.allCases {
            let button = ToolbarButton(icon: tool.icon, tooltip: tool.tooltip,
                                       accessibilityLabel: tool.title) { [weak self] in
                self?.canvas.commitTextEntry()
                self?.setTool(tool == .select ? nil : tool)
            }
            button.accentColor = canvas.color
            buttons.append(button)
            toolButtons[tool] = button
        }
        toolButtons[.select]?.isSelectedItem = true
        let undo = ToolbarButton(icon: .undo, tooltip: "Undo (⌘Z)") { [weak self] in self?.performUndo() }
        let redo = ToolbarButton(icon: .redo, tooltip: "Redo (⇧⌘Z)") { [weak self] in self?.performRedo() }
        undoButton = undo
        redoButton = redo
        buttons += [ToolbarPanel.separator(orientation: .horizontal), undo, redo]
        let bar = ToolbarPanel(orientation: .horizontal, views: buttons)
        let color = NSColorWell()
        color.color = canvas.color
        color.target = self
        color.action = #selector(colorChanged)
        color.setAccessibilityLabel("Annotation colour")
        color.widthAnchor.constraint(equalToConstant: 40).isActive = true
        let thickness = NSSlider(value: Double(canvas.lineWidth), minValue: 1, maxValue: 12,
                                 target: self, action: #selector(widthChanged))
        thickness.setAccessibilityLabel("Annotation thickness")
        thickness.widthAnchor.constraint(equalToConstant: 80).isActive = true
        canvas.onWidthChange = { [weak thickness] width in
            thickness?.doubleValue = Double(width)
            Settings.shared.lineWidth = Double(width)
        }
        let row = NSStackView(views: [bar, color, thickness])
        row.spacing = 10
        return row
    }

    private func makeAnnotationControls() -> NSView {
        picker.target = self
        picker.action = #selector(pickAnnotation)
        picker.setAccessibilityLabel("Selected annotation")
        picker.widthAnchor.constraint(equalToConstant: 210).isActive = true
        for field in [fromField, toField] { configureTimeField(field, action: #selector(timeChanged(_:))) }
        fromField.setAccessibilityLabel("Annotation start in seconds")
        toField.setAccessibilityLabel("Annotation end in seconds")
        let whole = NSButton(title: "Whole video", target: self, action: #selector(wholeVideo))
        wholeAnnotationButton = whole
        let delete = NSButton(title: "Delete", target: self, action: #selector(deleteAnnotation))
        deleteButton = delete
        let row = NSStackView(views: [picker, NSTextField(labelWithString: "From"), fromField,
            NSTextField(labelWithString: "to"), toField, NSTextField(labelWithString: "seconds"), whole, delete])
        row.spacing = 8
        return row
    }

    func configureTimeField(_ field: NSTextField, action: Selector) {
        field.target = self
        field.action = action
        field.cell?.sendsActionOnEndEditing = true
        field.widthAnchor.constraint(equalToConstant: 70).isActive = true
    }

    func setTool(_ tool: Tool?) {
        pause()
        canvas.resetSizeScroll()
        canvas.tool = tool
        let highlighted = tool ?? .select
        for (value, button) in toolButtons { button.isSelectedItem = value == highlighted }
        makeFirstResponder(canvas)
    }

    @objc func selectTool() { canvas.commitTextEntry(); setTool(nil) }

    @objc private func colorChanged(_ sender: NSColorWell) {
        canvas.color = sender.color
        Settings.shared.annotationColor = sender.color
        for button in toolButtons.values { button.accentColor = sender.color }
    }

    @objc private func widthChanged(_ sender: NSSlider) {
        canvas.lineWidth = sender.doubleValue
        Settings.shared.lineWidth = sender.doubleValue
    }

    @objc private func scrub() {
        canvas.commitTextEntry()
        pause()
        let time = edit.trim.clamp(scrubber.doubleValue)
        scrubber.doubleValue = time
        scheduleSeek(time)
    }

    @objc func togglePlayback() {
        canvas.commitTextEntry()
        if player.rate > 0 { pause(); return }
        let trim = edit.trim
        if scrubber.doubleValue >= trim.end - 0.05 || scrubber.doubleValue < trim.start {
            let revision = playbackRevision
            seekTask?.cancel()
            seekTask = Task { [weak self] in
                guard let self else { return }
                await self.performSeek(to: trim.start)
                guard !Task.isCancelled, revision == self.playbackRevision else { return }
                self.startPlayback()
            }
        } else {
            startPlayback()
        }
    }

    private func startPlayback() {
        player.play()
        play.title = "Pause"
        startPlaybackTimer()
    }

    private func startPlaybackTimer() {
        guard timer == nil else { return }
        let tick = Timer(timeInterval: 1.0 / 30, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.renderPlayback() }
        }
        timer = tick
        RunLoop.main.add(tick, forMode: .common)
    }

    private func stopPlaybackTimer() {
        timer?.invalidate()
        timer = nil
    }

    func pause() {
        playbackRevision += 1
        player.pause()
        play.title = "Play"
        stopPlaybackTimer()
    }

    func scheduleSeek(_ time: TimeInterval) {
        seekTask?.cancel()
        seekTask = Task { [weak self] in await self?.performSeek(to: time) }
    }

    func seek(to time: TimeInterval) async {
        seekTask?.cancel()
        seekTask = nil
        pause()
        await performSeek(to: time)
    }

    private func performSeek(to time: TimeInterval) async {
        guard !Task.isCancelled else { return }
        seekRevision += 1
        let revision = seekRevision
        isSeeking = true
        defer { if revision == seekRevision { isSeeking = false } }
        let target = min(max(0, time), max(0, duration - 1.0 / 600))
        let cmTime = CMTime(seconds: target, preferredTimescale: 600)
        _ = await player.seek(to: cmTime, toleranceBefore: .zero, toleranceAfter: .zero)
        do {
            let frame = try await imageGenerator.image(at: cmTime)
            // A trim change while this frame loads schedules its own seek.
            guard !Task.isCancelled, revision == seekRevision, edit.trim.clamp(target) == target else { return }
            canvas.showFrame(frame, at: target)
            updatePlayhead(target)
        } catch {
            guard !Task.isCancelled, revision == seekRevision else { return }
            hint.stringValue = "The video preview could not be loaded. You can retry or save the recording."
        }
    }

    private func renderPlayback() {
        guard !isSeeking else { return }
        guard player.rate > 0 else {
            pause()
            updatePlayhead(min(edit.trim.end, player.currentTime().seconds))
            return
        }
        let time = player.currentTime()
        guard time.seconds.isFinite else { return }
        if output.hasNewPixelBuffer(forItemTime: time),
           let pixelBuffer = output.copyPixelBuffer(forItemTime: time, itemTimeForDisplay: nil) {
            let image = CIImage(cvPixelBuffer: pixelBuffer)
            let scale = min(1, 960 / max(1, image.extent.width))
            let small = image.transformed(by: CGAffineTransform(scaleX: scale, y: scale))
            if let frame = context.createCGImage(small, from: small.extent) {
                canvas.showFrame(frame, at: time.seconds)
            }
        }
        updatePlayhead(time.seconds)
        if time.seconds >= edit.trim.end - 0.03 { pause() }
    }

    private func updatePlayhead(_ time: TimeInterval) {
        scrubber.doubleValue = time
        clock.stringValue = String(format: "%.2f / %.2f s", time, duration)
        for control in [range, trimControl] {
            control.playhead = time
            control.needsDisplay = true
        }
    }

    func refreshControls() {
        let annotations = edit.annotations
        let trim = edit.trim
        if let id = selectedID, !annotations.contains(where: { $0.id == id }) { selectedID = annotations.last?.id }
        picker.removeAllItems()
        for (index, value) in annotations.enumerated() {
            let removed = value.trimmed(to: trim) == nil ? " (trimmed out)" : ""
            picker.addItem(withTitle: "\(index + 1). \(value.annotation.videoToolTitle)\(removed)")
        }
        if annotations.isEmpty { picker.addItem(withTitle: "No annotations yet") }
        let selected = annotations.first { $0.id == selectedID }
        if let index = annotations.firstIndex(where: { $0.id == selectedID }) { picker.selectItem(at: index) }
        picker.isEnabled = !annotations.isEmpty
        fromField.isEnabled = selected != nil
        toField.isEnabled = selected != nil
        wholeAnnotationButton?.isEnabled = selected != nil
        deleteButton?.isEnabled = selected != nil
        fromField.stringValue = VideoTimeText.string(selected?.start ?? 0)
        toField.stringValue = VideoTimeText.string(selected?.end ?? duration)
        range.isEnabled = selected != nil
        range.start = selected?.start ?? 0
        range.end = selected?.end ?? duration
        range.kept = trim
        trimFromField.stringValue = VideoTimeText.string(trim.start)
        trimToField.stringValue = VideoTimeText.string(trim.end)
        trimLength.stringValue = String(format: "%.2f s kept", trim.duration)
        trimControl.start = trim.start
        trimControl.end = trim.end
        wholeTrimButton?.isEnabled = !trim.isWhole(of: duration)
        player.currentItem?.forwardPlaybackEndTime = trim.isWhole(of: duration)
            ? .invalid : CMTime(seconds: trim.end, preferredTimescale: 600)
        undoButton?.isEnabled = !undoStates.isEmpty
        redoButton?.isEnabled = !redoStates.isEmpty
        canvas.annotations = annotations
        canvas.selectedID = selectedID
        canvas.refresh()
    }

    @objc func saveRecording() {
        prepareForExport()
        onSave?(edit)
    }

    @objc func saveGIFRecording() {
        prepareForExport()
        onSaveGIF?(edit)
    }

    @objc func copyRecording() {
        prepareForExport()
        onCopy?(edit)
    }

    private func prepareForExport() {
        canvas.commitTextEntry()
        commitTimeField()
        pause()
    }

    /// Save, including the quit prompt's Save, includes a time typed without Return.
    private func commitTimeField() {
        guard let editor = firstResponder as? NSTextView, editor.isFieldEditor,
              let field = editor.delegate as? NSTextField,
              [fromField, toField, trimFromField, trimToField].contains(field) else { return }
        makeFirstResponder(nil)
    }

    @objc private func discardRecording() { pause(); onDiscard?() }

    func windowShouldClose(_ sender: NSWindow) -> Bool { discardRecording(); return false }

    override func close() {
        pause()
        seekTask?.cancel()
        imageGenerator.cancelAll()
        player.replaceCurrentItem(with: nil)
        super.close()
    }
}

private extension Annotation {
    var videoToolTitle: String {
        switch shape {
        case .stroke: "Drawing"
        case .line: "Line"
        case .arrow: "Arrow"
        case .rectangle: "Rectangle"
        case .ellipse: "Ellipse"
        case .spotlight: "Spotlight"
        case .text: "Text"
        case .blur: "Blur"
        case .pixelate: "Pixelate"
        case .step: "Numbered step"
        }
    }
}
