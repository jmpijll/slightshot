import AppKit

// MARK: - Actions, OCR, Color Picker, Scroll Sizing & Toolbar Delegate

extension OverlayView {
    func performDefaultAction() {
        switch Settings.shared.defaultAction {
        case .copy: perform(.copy)
        case .save: perform(.save)
        case .stayOpen: break
        }
    }

    func perform(_ action: CaptureAction) {
        commitTextEntry()
        guard let selection, selection.width > 0, selection.height > 0 else { return }
        hideMagnifier()
        selectedAnnotationID = nil
        guard var image = Renderer.flatten(image: source.image, scale: source.scale,
                                           selection: selection,
                                           annotations: annotations) else {
            OutputService.presentError("Slightshot could not render the selection.")
            return
        }
        if toolbars.backdropEnabled,
           let styled = BackdropRenderer.apply(to: image, scale: source.scale) {
            image = styled
        }
        delegate?.overlay(self, didComplete: action, image: image)
    }

    func performOCR() {
        commitTextEntry()
        guard let selection, selection.width > 0, selection.height > 0 else { return }
        guard let image = Renderer.flatten(image: source.image, scale: source.scale,
                                           selection: selection,
                                           annotations: annotations) else {
            OutputService.presentError("Slightshot could not render the selection.")
            return
        }
        let host = toolbarHost ?? self
        toast.show("Recognizing text…", in: host, duration: .seconds(5))
        Task { [weak self] in
            do {
                let text = try await OCRService.recognizeText(in: image)
                guard let self else { return }
                let host = self.toolbarHost ?? self
                if text.isEmpty {
                    self.toast.show("No text found", in: host)
                } else {
                    OutputService.copyToClipboard(text: text)
                    OutputService.playShutter()
                    self.toast.show("Copied text to clipboard", in: host)
                }
            } catch {
                guard let self else { return }
                self.toast.show("Text recognition failed", in: self.toolbarHost ?? self)
            }
        }
    }

    func copyPixelHexColor() {
        let picked = magnifier?.currentColor ?? lastPointerLocation.flatMap { source.color(at: $0) }
        guard let picked else { return }
        let hex = picked.hexString
        OutputService.copyToClipboard(text: hex)
        toast.show("Copied \(hex)", swatchColor: picked, in: toolbarHost ?? self)
    }

    func prepareClipboardEditor(toolbarHost: NSView) {
        self.toolbarHost = toolbarHost
        selectAll()
    }

    func layoutToolbars() {
        let host = toolbarHost ?? self
        let rect = selection.map { convert($0, to: host) }
        toolbars.layout(around: rect, in: host.bounds, visible: drag.isNotNewSelection)
    }

    func moveSizeIndicator(at point: CGPoint) {
        let host = toolbarHost ?? self
        sizeIndicator.move(to: convert(point, to: host), in: host)
    }

    override func scrollWheel(with event: NSEvent) {
        if !handleSizeScroll(event) { super.scrollWheel(with: event) }
    }

    /// The clipboard scroll view also routes here before scrolling its viewport.
    func handleSizeScroll(_ event: NSEvent, at location: CGPoint? = nil) -> Bool {
        let point = location ?? self.location(of: event)
        guard let selection, selection.contains(point), let tool = activeTool,
              AnnotationSizeScroll.supports(tool), textEntry == nil,
              !isDraggingSelection else { sizeScroll.reset(); return false }
        if case .moveSelection = drag { sizeScroll.reset(); return false }
        guard event.scrollingDeltaY != 0 else { return false }
        // Momentum must not keep changing the style after the fingers leave the trackpad.
        guard event.momentumPhase.isEmpty else { return true }
        if event.phase.contains(.began) { sizeScroll.reset() }
        let delta = event.scrollingDeltaY * (event.isDirectionInvertedFromDevice ? -1 : 1)
        if let change = sizeScroll.adjust(tool: tool, width: lineWidth, fontSize: fontSize,
                                          delta: delta, precise: event.hasPreciseScrollingDeltas) {
            if change.isText {
                fontSize = change.value
                Settings.shared.fontSize = Double(change.value)
            } else {
                lineWidth = change.value
                toolbars.setLineWidth(change.value)
                if var live = canvas.liveAnnotation {
                    live.lineWidth = change.value * tool.widthMultiplier
                    canvas.liveAnnotation = live
                }
            }
            let host = toolbarHost ?? self
            sizeIndicator.show(change, at: convert(point, to: host), in: host)
        }
        return true
    }
}

// MARK: - ToolbarControllerDelegate

extension OverlayView: ToolbarControllerDelegate {
    func toolbarDidChangeTool(_ tool: Tool?) {
        sizeScroll.reset()
        sizeIndicator.hide()
        commitTextEntry()
        hideMagnifier()
        if tool != .select { selectedAnnotationID = nil }
    }

    func toolbarDidChangeColor(_ newColor: NSColor) {
        color = newColor
        magnifier?.accentColor = newColor
        if let entry = textEntry {
            entry.textColor = newColor
            entry.insertionPointColor = newColor
            entry.needsDisplay = true
        }
    }

    func toolbarDidChangeLineWidth(_ width: CGFloat) { lineWidth = width }

    func toolbarDidToggleBackdrop(_ enabled: Bool) {
        toast.show(enabled ? "Backdrop on" : "Backdrop off", in: toolbarHost ?? self, duration: .seconds(1))
    }

    func toolbarDidRequestOCR() { performOCR() }

    func toolbarDidRequestUndo() { undo() }

    func toolbarDidRequestRedo() { redo() }

    func toolbarDidRequest(_ action: CaptureAction) { perform(action) }

    func toolbarDidRequestRecording() {
        guard capturedDisplay != nil, let selection, selection.width >= 8, selection.height >= 8 else { return }
        delegate?.overlay(self, didRequestRecording: selection)
    }

    func toolbarDidRequestClose() { delegate?.overlayDidCancel(self) }
}
