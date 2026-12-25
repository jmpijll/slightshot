import AppKit
import AVFoundation

// MARK: - History & Trim Controls

extension VideoEditorWindow {
    func rememberChange() {
        undoStates.append(edit)
        redoStates.removeAll()
    }

    func beginChange() { changeOrigin = edit }

    /// Timing edits record one Undo step, and only when a time actually changed,
    /// so a stationary click or an unchanged field keeps Redo available.
    func endChange() {
        guard let origin = changeOrigin else { return }
        changeOrigin = nil
        guard origin.timing != edit.timing else { return }
        undoStates.append(origin)
        redoStates.removeAll()
        undoButton?.isEnabled = true
        redoButton?.isEnabled = false
    }

    func recordChange(_ change: () -> Void) {
        beginChange()
        change()
        endChange()
    }

    func performUndo() {
        canvas.commitTextEntry()
        guard let previous = undoStates.popLast() else { return }
        redoStates.append(edit)
        restore(previous)
    }

    func performRedo() {
        guard let next = redoStates.popLast() else { return }
        undoStates.append(edit)
        restore(next)
    }

    /// A seek started for the replaced state may still be loading, so always
    /// replace it with one inside the restored trim.
    private func restore(_ state: VideoEdit) {
        edit = state
        refreshControls()
        scheduleSeek(edit.trim.clamp(canvas.time))
    }

    func makeTrimControls() -> NSView {
        for field in [trimFromField, trimToField] {
            configureTimeField(field, action: #selector(trimTimeChanged(_:)))
        }
        trimFromField.setAccessibilityLabel("Trim start in seconds")
        trimToField.setAccessibilityLabel("Trim end in seconds")
        trimLength.font = .monospacedDigitSystemFont(ofSize: 12, weight: .regular)
        trimLength.textColor = .secondaryLabelColor
        let whole = NSButton(title: "Keep whole recording", target: self, action: #selector(keepWholeRecording))
        wholeTrimButton = whole
        trimControl.duration = duration
        trimControl.tint = .systemYellow
        trimControl.isEnabled = true
        trimControl.onBeginChange = { [weak self] in
            guard let self else { return }
            self.canvas.commitTextEntry()
            self.pause()
            self.beginChange()
        }
        trimControl.onChange = { [weak self] start, end in
            guard let self, start != self.edit.trim.start || end != self.edit.trim.end else { return }
            let edge: VideoTrim.Edge = self.trimControl.draggingStart ? .start : .end
            self.moveTrim(edge, to: edge == .start ? start : end)
        }
        trimControl.onEndChange = { [weak self] in self?.endChange() }
        trimControl.toolTip = "Drag the yellow handles to choose which part of the recording Save keeps."
        trimControl.setAccessibilityLabel("Kept part of the recording")
        trimControl.heightAnchor.constraint(equalToConstant: 36).isActive = true
        let row = NSStackView(views: [NSTextField(labelWithString: "Trim: keep"), trimFromField,
            NSTextField(labelWithString: "to"), trimToField, NSTextField(labelWithString: "seconds"),
            trimLength, whole])
        row.spacing = 8
        return row
    }

    @objc func trimTimeChanged(_ sender: NSTextField) {
        let text = sender.stringValue
        canvas.commitTextEntry()
        let edge: VideoTrim.Edge = sender === trimFromField ? .start : .end
        let committed = edge == .start ? edit.trim.start : edit.trim.end
        guard let time = VideoTimeText.edited(text, committed: committed) else { refreshControls(); return }
        pause()
        recordChange { moveTrim(edge, to: time) }
    }

    @objc func keepWholeRecording() {
        canvas.commitTextEntry()
        guard !edit.trim.isWhole(of: duration) else { return }
        pause()
        recordChange { setTrim(.whole(duration)) }
    }

    private func moveTrim(_ edge: VideoTrim.Edge, to time: TimeInterval) {
        setTrim(edit.trim.moving(edge, to: (time * 100).rounded() / 100, recording: duration))
    }

    private func setTrim(_ trim: VideoTrim) {
        let previous = edit.trim
        edit.trim = trim
        refreshControls()
        if trim.start != previous.start {
            scheduleSeek(trim.start)
        } else if trim.end != previous.end {
            scheduleSeek(trim.clamp(trim.end))
        }
    }

    func add(_ annotation: Annotation) {
        rememberChange()
        edit.annotations.append(VideoAnnotation(annotation: annotation, start: 0, end: duration))
        selectedID = annotation.id
        refreshControls()
    }

    func select(_ id: UUID?) { canvas.commitTextEntry(); selectedID = id; refreshControls() }

    @objc func pickAnnotation() {
        let index = picker.indexOfSelectedItem
        guard edit.annotations.indices.contains(index) else { return }
        select(edit.annotations[index].id)
    }

    @objc func timeChanged(_ sender: NSTextField) {
        let text = sender.stringValue
        canvas.commitTextEntry()
        guard let selected = edit.annotations.first(where: { $0.id == selectedID }) else { return }
        let committed = sender === fromField ? selected.start : selected.end
        guard let time = VideoTimeText.edited(text, committed: committed) else { refreshControls(); return }
        recordChange {
            updateRange(start: sender === fromField ? time : selected.start,
                        end: sender === toField ? time : selected.end)
        }
    }

    func updateRange(start: TimeInterval, end: TimeInterval) {
        guard let index = edit.annotations.firstIndex(where: { $0.id == selectedID }) else { return }
        let gap = min(1.0 / 30, duration)
        let safeStart = min(max(0, start), max(0, duration - gap))
        let safeEnd = min(duration, max(safeStart + gap, end))
        edit.annotations[index].setRange(start: safeStart, end: safeEnd, duration: duration)
        refreshControls()
    }

    @objc func wholeVideo() {
        canvas.commitTextEntry()
        guard selectedID != nil else { return }
        recordChange { updateRange(start: 0, end: duration) }
    }

    @objc func deleteAnnotation() {
        canvas.commitTextEntry()
        guard selectedID != nil else { return }
        rememberChange()
        edit.annotations.removeAll { $0.id == selectedID }
        selectedID = edit.annotations.last?.id
        refreshControls()
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if firstResponder is NSTextView { return super.performKeyEquivalent(with: event) }
        if event.type == .keyDown {
            let mods = event.modifierFlags.intersection([.command, .option, .control, .shift])
            if mods == [], event.keyCode == 49 {
                togglePlayback()
                return true
            }
            if mods.contains(.command), let chars = event.charactersIgnoringModifiers?.lowercased() {
                if chars == "z" {
                    if mods.contains(.shift) { performRedo() } else { performUndo() }
                    return true
                }
                if chars == "c" {
                    copyRecording()
                    return true
                }
            }
        }
        return super.performKeyEquivalent(with: event)
    }

    override func keyDown(with event: NSEvent) {
        switch event.keyCode {
        case 49: togglePlayback()
        case 51, 117: deleteAnnotation()
        case 53: selectTool()
        default:
            if event.modifierFlags.isDisjoint(with: [.command, .option, .control]),
               let key = event.charactersIgnoringModifiers,
               let tool = Tool.from(shortcutKey: key) {
                canvas.commitTextEntry()
                setTool(tool == .select ? nil : tool)
                return
            }
            super.keyDown(with: event)
        }
    }
}

/// Caches one `AVAssetImageGenerator` for the lifetime of a `VideoEditorWindow`
/// so scrubbing never re-opens the asset or rebuilds decoder state.
nonisolated final class VideoFrameGenerator: @unchecked Sendable {
    private let generator: AVAssetImageGenerator

    init(asset: AVURLAsset) {
        let gen = AVAssetImageGenerator(asset: asset)
        gen.appliesPreferredTrackTransform = true
        gen.maximumSize = CGSize(width: 960, height: 960)
        gen.requestedTimeToleranceBefore = .zero
        gen.requestedTimeToleranceAfter = .zero
        generator = gen
    }

    func image(at time: CMTime) async throws -> CGImage {
        try await withCheckedThrowingContinuation { continuation in
            generator.generateCGImageAsynchronously(for: time) { image, _, error in
                if let image {
                    continuation.resume(returning: image)
                } else {
                    continuation.resume(throwing: error ?? RecordingError.failed("Frame unavailable."))
                }
            }
        }
    }

    func cancelAll() {
        generator.cancelAllCGImageGeneration()
    }
}
