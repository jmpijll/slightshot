import AppKit

// MARK: - Annotation creation, Text tool, Magnifier & Keyboard

extension OverlayView {
    struct TextEditSnapshot {
        let index: Int
        let original: Annotation
        let before: [Annotation]
    }

    func makeAnnotation(start: CGPoint, current: CGPoint, points: [CGPoint], constrained: Bool) -> Annotation? {
        guard let tool = activeTool else { return nil }
        let end = constrained ? axisLocked(from: start, to: current) : current
        let width = lineWidth * tool.widthMultiplier
        let rect = constrained
            ? CGRect(square: start, toward: current, within: selection ?? source.bounds)
            : CGRect(corner: start, corner: current)

        let shape: Annotation.Shape
        switch tool {
        case .pen, .marker: shape = .stroke(points: points)
        case .line: shape = .line(from: start, to: end)
        case .arrow: shape = .arrow(from: start, to: end)
        case .rectangle: shape = .rectangle(rect)
        case .ellipse: shape = .ellipse(rect)
        case .spotlight: shape = .spotlight(CGRect(corner: start, corner: current))
        case .blur: shape = .blur(CGRect(corner: start, corner: current))
        case .pixelate: shape = .pixelate(CGRect(corner: start, corner: current))
        case .step: shape = .step(number: Annotation.nextStepNumber(in: annotations), center: start)
        case .text, .select: return nil
        }
        return Annotation(shape: shape, color: color, lineWidth: width,
                          alpha: tool.strokeAlpha, fontSize: fontSize)
    }

    // MARK: - Text tool

    func beginTextEntry(at point: CGPoint) {
        guard let selection else { return }
        editingTextSnapshot = nil
        let entry = TextEntryView(origin: point, color: color, fontSize: fontSize,
                                  maxWidth: max(80, selection.maxX - point.x))
        entry.onCommit = { [weak self] text in self?.finishTextEntry(with: text) }
        entry.onCancel = { [weak self] in self?.cancelTextEntry() }
        addSubview(entry)
        textEntry = entry
        updateRedoAvailability()
        window?.makeFirstResponder(entry)
    }

    func beginEditingTextAnnotation(at index: Int) {
        guard let selection, annotations.indices.contains(index) else { return }
        let original = annotations[index]
        guard case .text(let existing, let glyphOrigin, let wrapWidth) = original.shape else { return }
        let before = annotations
        annotations.remove(at: index)
        selectedAnnotationID = nil
        editingTextSnapshot = TextEditSnapshot(index: index, original: original, before: before)

        let insetOrigin = CGPoint(x: max(selection.minX, glyphOrigin.x - 4),
                                  y: max(selection.minY, glyphOrigin.y - 3))
        let maxWidth = wrapWidth ?? max(80, selection.maxX - insetOrigin.x)
        let entry = TextEntryView(origin: insetOrigin, color: original.color,
                                  fontSize: original.fontSize, maxWidth: maxWidth)
        entry.string = existing
        entry.resizeToFit()
        entry.onCommit = { [weak self] text in self?.finishTextEntry(with: text) }
        entry.onCancel = { [weak self] in self?.cancelTextEntry() }
        addSubview(entry)
        textEntry = entry
        updateRedoAvailability()
        window?.makeFirstResponder(entry)
    }

    /// Commits any open text field. Called before every action so typed text is
    /// never silently lost.
    func commitTextEntry() {
        guard let entry = textEntry else { return }
        finishTextEntry(with: entry.string)
    }

    private func finishTextEntry(with text: String) {
        guard let entry = textEntry else { return }
        let entryColor = entry.textColor ?? color
        let entryFontSize = entry.font?.pointSize ?? fontSize
        let shape = Annotation.Shape.text(text, origin: entry.glyphOrigin, wrapWidth: entry.wrapWidth)
        entry.removeFromSuperview()
        textEntry = nil
        let editSnapshot = editingTextSnapshot
        editingTextSnapshot = nil
        updateRedoAvailability()
        window?.makeFirstResponder(self)

        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if let editSnapshot {
            if !trimmed.isEmpty {
                let updated = Annotation(shape: shape, color: entryColor,
                                         lineWidth: editSnapshot.original.lineWidth,
                                         alpha: editSnapshot.original.alpha,
                                         fontSize: entryFontSize)
                let insertAt = min(editSnapshot.index, annotations.count)
                annotations.insert(updated, at: insertAt)
            }
            recordMutation(from: editSnapshot.before)
            return
        }
        guard !trimmed.isEmpty else { return }
        commitAnnotation(Annotation(shape: shape, color: entryColor,
                                      lineWidth: lineWidth, alpha: 1, fontSize: entryFontSize))
    }

    func cancelTextEntry() {
        textEntry?.removeFromSuperview()
        textEntry = nil
        if let editSnapshot = editingTextSnapshot {
            editingTextSnapshot = nil
            annotations = editSnapshot.before
        }
        updateRedoAvailability()
        window?.makeFirstResponder(self)
    }

    // MARK: - Magnifier

    func updateMagnifier(at point: CGPoint) {
        guard Settings.shared.showMagnifier, selection == nil || isDraggingSelection else {
            hideMagnifier()
            return
        }

        let loupe: MagnifierView
        if let existing = magnifier {
            loupe = existing
        } else {
            loupe = MagnifierView(source: source)
            loupe.accentColor = color
            addSubview(loupe)
            magnifier = loupe
        }

        loupe.move(to: point)
        loupe.setFrameOrigin(MagnifierView.origin(following: point, in: bounds))
    }

    var isDraggingSelection: Bool {
        switch drag {
        case .newSelection, .resizeSelection: true
        default: false
        }
    }

    func hideMagnifier() {
        magnifier?.removeFromSuperview()
        magnifier = nil
    }

    // MARK: - Keyboard

    /// Every view in the window sees key equivalents before the Edit menu, so the
    /// overlay keeps ⌘A, ⌘C, ⌘X and ⌘Z unless a text view, not a control, has focus.
    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if !(window?.firstResponder is NSText), performCommandShortcut(event) { return true }
        return super.performKeyEquivalent(with: event)
    }

    func performCommandShortcut(_ event: NSEvent) -> Bool {
        guard event.type == .keyDown, event.modifierFlags.contains(.command),
              let characters = event.charactersIgnoringModifiers?.lowercased() else { return false }
        switch (characters, event.modifierFlags.contains(.shift)) {
        case ("a", _): selectAll()
        case ("c", _): perform(.copy)
        case ("s", let shift): perform(shift ? .saveAs : .save)
        case ("p", let shift): perform(shift ? .pin : .print)
        case ("t", true): performOCR()
        case ("z", let shift): if shift { redo() } else { undo() }
        case ("x", _): cancel()
        default: return false
        }
        return true
    }

    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 { cancel(); return }  // Escape
        if performCommandShortcut(event) { return }

        let shift = event.modifierFlags.contains(.shift)
        let hasModifier = !event.modifierFlags.isDisjoint(with: [.command, .option, .control])

        switch event.keyCode {
        case 36, 76:  // Return / Enter
            performDefaultAction()
            return
        case 49 where !hasModifier && selection == nil:  // Space snaps to hovered window
            if let snapRect = canvas.snapRect {
                canvas.showHint = false
                selection = snapRect
                hideMagnifier()
                layoutToolbars()
                toolbars.restoreRememberedTool()
            }
            return
        case 51 where !hasModifier, 117 where !hasModifier:  // Delete / Forward Delete
            deleteSelectedAnnotation()
            return
        case 123: nudge(dx: shift ? -10 : -1, dy: 0); return
        case 124: nudge(dx: shift ? 10 : 1, dy: 0); return
        case 126: nudge(dx: 0, dy: shift ? -10 : -1); return
        case 125: nudge(dx: 0, dy: shift ? 10 : 1); return
        default: break
        }

        guard !hasModifier, let key = event.charactersIgnoringModifiers?.lowercased() else { return }
        if key == "c" {
            copyPixelHexColor()
        } else if selection != nil, let tool = Tool.from(shortcutKey: key) {
            toolbars.select(tool)
        }
    }

    /// AppKit can deliver Escape as a cancel *command* rather than a raw key,
    /// for example while an input method is active. Handling both means Esc
    /// always closes the overlay.
    override func cancelOperation(_ sender: Any?) {
        cancel()
    }

    func cancel() {
        if textEntry != nil { commitTextEntry(); return }
        delegate?.overlayDidCancel(self)
    }

    private func nudge(dx: CGFloat, dy: CGFloat) {
        guard let current = selection else { return }
        var origin = CGPoint(x: current.minX + dx, y: current.minY + dy)
        origin.x = min(max(0, origin.x), source.size.width - current.width)
        origin.y = min(max(0, origin.y), source.size.height - current.height)
        selection = CGRect(origin: origin, size: current.size)
    }

    func selectAll() {
        clearHistory()
        canvas.showHint = false
        selection = source.bounds
    }
}
