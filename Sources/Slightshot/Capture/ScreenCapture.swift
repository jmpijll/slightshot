import AppKit
import ScreenCaptureKit

/// One display's frozen pixels plus everything needed to map between the
/// screen's point coordinates and the image's pixel coordinates.
struct CapturedDisplay {
    let screen: NSScreen
    let displayID: CGDirectDisplayID
    let image: CGImage
    /// Pixels per point for this display.
    let scale: CGFloat

    /// The display's frame in Cocoa global coordinates (origin bottom-left).
    var frame: CGRect { screen.frame }

    var source: EditorImageSource { EditorImageSource(image: image, scale: scale, size: frame.size) }

    /// Converts a rect in top-left-origin view points to image pixels.
    func pixelRect(for rect: CGRect) -> CGRect {
        CGRect(x: rect.minX * scale, y: rect.minY * scale,
               width: rect.width * scale, height: rect.height * scale).pixelAligned
    }
}

nonisolated enum CaptureError: LocalizedError {
    case permissionDenied
    case noDisplays
    case failed(String)

    var errorDescription: String? {
        switch self {
        case .permissionDenied:
            "Slightshot needs Screen Recording permission to take screenshots."
        case .noDisplays:
            "No displays were available to capture."
        case .failed(let reason):
            "The screen could not be captured: \(reason)"
        }
    }
}

enum ScreenCapture {
    /// Captures every active display at native resolution, serially.
    static func captureAllDisplays() async throws -> [CapturedDisplay] {
        guard ScreenRecordingPermission.isGranted else { throw CaptureError.permissionDenied }

        let content: SCShareableContent
        do {
            content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        } catch {
            throw CaptureError.failed(error.localizedDescription)
        }
        guard !content.displays.isEmpty else { throw CaptureError.noDisplays }

        let ownApps = ownApplications(in: content)
        let includeCursor = Settings.shared.captureCursor

        // Captured serially: a screenshot is a few milliseconds and everything
        // here (NSScreen, SCDisplay, CGImage) is main-actor bound anyway.
        var results: [CapturedDisplay] = []
        for display in content.displays {
            guard let screen = NSScreen.screen(for: display.displayID) else { continue }
            let scale = Settings.shared.retinaScale ? screen.backingScaleFactor : 1
            let filter = SCContentFilter(display: display, excludingApplications: ownApps, exceptingWindows: [])
            let config = makeConfiguration(display: display, screen: screen, scale: scale,
                                           includeCursor: includeCursor)
            do {
                let image = try await SCScreenshotManager.captureImage(
                    contentFilter: filter, configuration: config
                )
                results.append(CapturedDisplay(screen: screen, displayID: display.displayID,
                                               image: image, scale: scale))
            } catch {
                let reason = error.localizedDescription
                Log.capture.error("Display \(display.displayID) failed: \(reason, privacy: .public)")
            }
        }

        guard !results.isEmpty else { throw CaptureError.noDisplays }
        return results
    }

    /// Captures only the display currently under the mouse pointer.
    ///
    /// Avoids `captureAllDisplays().first(where:)`, which captures every display
    /// at full resolution and discards all but one. Capturing only the selected
    /// display saves time and memory for ⌘⇧8.
    static func captureActiveDisplay() async throws -> CapturedDisplay {
        guard ScreenRecordingPermission.isGranted else { throw CaptureError.permissionDenied }

        let content: SCShareableContent
        do {
            content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        } catch {
            throw CaptureError.failed(error.localizedDescription)
        }

        let mouse = NSEvent.mouseLocation
        let activeScreen = NSScreen.screen(containing: mouse)
        let target = activeScreen.flatMap { screen in
            content.displays.first { $0.displayID == screen.displayID }
        } ?? content.displays.first

        guard let display = target, let screen = NSScreen.screen(for: display.displayID) else {
            throw CaptureError.noDisplays
        }

        let ownApps = ownApplications(in: content)
        let scale = Settings.shared.retinaScale ? screen.backingScaleFactor : 1
        let filter = SCContentFilter(display: display, excludingApplications: ownApps, exceptingWindows: [])
        let config = makeConfiguration(display: display, screen: screen, scale: scale,
                                       includeCursor: Settings.shared.captureCursor)

        do {
            let image = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
            return CapturedDisplay(screen: screen, displayID: display.displayID, image: image, scale: scale)
        } catch {
            throw CaptureError.failed(error.localizedDescription)
        }
    }

    private static func ownApplications(in content: SCShareableContent) -> [SCRunningApplication] {
        let pid = ProcessInfo.processInfo.processIdentifier
        return content.applications.filter { $0.processID == pid }
    }

    private static func makeConfiguration(
        display: SCDisplay, screen: NSScreen, scale: CGFloat, includeCursor: Bool
    ) -> SCStreamConfiguration {
        let config = SCStreamConfiguration()
        config.width = Int((CGFloat(display.width) * scale).rounded())
        config.height = Int((CGFloat(display.height) * scale).rounded())
        config.showsCursor = includeCursor
        config.captureResolution = .best
        config.scalesToFit = false
        // Preserve Display P3 (or the display's native named RGB space) when available.
        if let cgSpace = screen.colorSpace?.cgColorSpace, cgSpace.model == .rgb, let name = cgSpace.name {
            config.colorSpaceName = name
        } else {
            config.colorSpaceName = CGColorSpace.sRGB
        }
        config.ignoreShadowsDisplay = true
        return config
    }
}

extension NSScreen {
    static func screen(for displayID: CGDirectDisplayID) -> NSScreen? {
        screens.first { $0.displayID == displayID }
    }

    /// Finds the screen containing `point`, including points on the right or
    /// bottom edge where `CGRect.contains` returns `false`.
    static func screen(containing point: CGPoint) -> NSScreen? {
        if let exact = screens.first(where: { $0.frame.contains(point) }) { return exact }
        if let edge = screens.first(where: {
            point.x >= $0.frame.minX && point.x <= $0.frame.maxX
                && point.y >= $0.frame.minY && point.y <= $0.frame.maxY
        }) { return edge }
        return screens.min { distanceSquared(from: point, to: $0.frame) < distanceSquared(from: point, to: $1.frame) }
            ?? NSScreen.main
    }

    private static func distanceSquared(from point: CGPoint, to rect: CGRect) -> CGFloat {
        let clampedX = min(max(point.x, rect.minX), rect.maxX)
        let clampedY = min(max(point.y, rect.minY), rect.maxY)
        let dx = point.x - clampedX
        let dy = point.y - clampedY
        return dx * dx + dy * dy
    }

    var displayID: CGDirectDisplayID {
        deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID ?? 0
    }
}
