import AppKit

// MARK: - Annotation history

extension OverlayView {
    func undo() {
        if textEntry != nil { cancelTextEntry(); return }
        guard let previous = undoStack.popLast() else { return }
        redoStack.append(annotations)
        annotations = previous
        if let id = selectedAnnotationID, !annotations.contains(where: { $0.id == id }) {
            selectedAnnotationID = nil
        }
    }

    func redo() {
        guard textEntry == nil, canvas.liveAnnotation == nil,
              let next = redoStack.popLast() else { return }
        undoStack.append(annotations)
        annotations = next
        if let id = selectedAnnotationID, !annotations.contains(where: { $0.id == id }) {
            selectedAnnotationID = nil
        }
    }

    func updateRedoAvailability() {
        toolbars.setCanRedo(textEntry == nil && canvas.liveAnnotation == nil && !redoStack.isEmpty)
    }

    func commitAnnotation(_ annotation: Annotation) {
        undoStack.append(annotations)
        redoStack.removeAll()
        annotations.append(annotation)
    }

    func recordMutation(from previous: [Annotation]) {
        undoStack.append(previous)
        redoStack.removeAll()
    }

    func clearHistory() {
        undoStack.removeAll()
        redoStack.removeAll()
    }

    func deleteSelectedAnnotation() {
        guard textEntry == nil, let id = selectedAnnotationID,
              let index = annotations.firstIndex(where: { $0.id == id }) else { return }
        let previous = annotations
        annotations.remove(at: index)
        selectedAnnotationID = nil
        recordMutation(from: previous)
    }
}
