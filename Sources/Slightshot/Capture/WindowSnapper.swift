import AppKit
import CoreGraphics

/// A visible desktop window projected into one display's top-left point space.
nonisolated struct SnapWindow: Equatable, Sendable {
    let bounds: CGRect
    let ownerPID: pid_t
}

/// Discovers on-screen application windows for hover auto-snap during region capture.
nonisolated enum WindowSnapper {
    static let minimumSide: CGFloat = 24

    /// Returns on-screen normal-layer windows visible on `displayFrame`, ordered
    /// front-to-back, excluding the calling process and desktop/system chrome.
    static func windows(
        on displayFrame: CGRect,
        primaryScreenHeight: CGFloat,
        excludingPID: pid_t = ProcessInfo.processInfo.processIdentifier
    ) -> [SnapWindow] {
        guard let list = CGWindowListCopyWindowInfo(
            [.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID
        ) as? [[String: Any]] else { return [] }

        var results: [SnapWindow] = []
        for entry in list {
            guard let layer = entry[kCGWindowLayer as String] as? Int, layer == 0,
                  let pid = entry[kCGWindowOwnerPID as String] as? pid_t, pid != excludingPID,
                  let alpha = entry[kCGWindowAlpha as String] as? CGFloat, alpha > 0,
                  let boundsDict = entry[kCGWindowBounds as String] as? NSDictionary,
                  let globalBounds = CGRect(dictionaryRepresentation: boundsDict)
            else { continue }

            let ownerName = entry[kCGWindowOwnerName as String] as? String ?? ""
            if ownerName == "Window Server" || ownerName == "Dock" { continue }

            if let local = convertWindowBounds(globalBounds, displayFrame: displayFrame,
                                               primaryScreenHeight: primaryScreenHeight) {
                results.append(SnapWindow(bounds: local, ownerPID: pid))
            }
        }
        return results
    }

    /// Converts global CoreGraphics top-left bounds into display-local top-left bounds,
    /// clipping to the display and discarding tiny slivers.
    static func convertWindowBounds(
        _ globalBounds: CGRect,
        displayFrame: CGRect,
        primaryScreenHeight: CGFloat
    ) -> CGRect? {
        let displayTopInCG = primaryScreenHeight - displayFrame.maxY
        let local = CGRect(
            x: globalBounds.minX - displayFrame.minX,
            y: globalBounds.minY - displayTopInCG,
            width: globalBounds.width,
            height: globalBounds.height
        ).intersection(CGRect(origin: .zero, size: displayFrame.size))

        guard !local.isNull, local.width >= minimumSide, local.height >= minimumSide else { return nil }
        return local
    }

    /// Returns the frontmost window bounds containing `point`, if any.
    static func hitTest(_ point: CGPoint, in windows: [SnapWindow]) -> CGRect? {
        windows.first { $0.bounds.contains(point) }?.bounds
    }
}
