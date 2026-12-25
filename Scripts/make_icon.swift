#!/usr/bin/env swift
// Renders Slightshot's app icon into an .iconset directory.
// Usage: swift Scripts/make_icon.swift <output.iconset>

import AppKit
import Foundation

let repoRoot = URL(fileURLWithPath: #filePath)
    .deletingLastPathComponent()
    .deletingLastPathComponent()

let outputPath = CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "AppIcon.iconset"
let outputURL = URL(fileURLWithPath: outputPath)
try? FileManager.default.createDirectory(at: outputURL, withIntermediateDirectories: true)

// One mark supplies the app icon, menu-bar template and README header.
let corners: [[CGPoint]] = [
    [CGPoint(x: 290, y: 450), CGPoint(x: 290, y: 290), CGPoint(x: 450, y: 290)],
    [CGPoint(x: 574, y: 734), CGPoint(x: 734, y: 734), CGPoint(x: 734, y: 574)],
    [CGPoint(x: 290, y: 574), CGPoint(x: 290, y: 734), CGPoint(x: 450, y: 734)],
]
let arrow: [[CGPoint]] = [
    [CGPoint(x: 452, y: 572), CGPoint(x: 734, y: 290)],
    [CGPoint(x: 568, y: 290), CGPoint(x: 734, y: 290), CGPoint(x: 734, y: 456)],
]
let cream = NSColor(srgbRed: 0.94, green: 0.95, blue: 0.91, alpha: 1)
let apricot = NSColor(srgbRed: 0.96, green: 0.65, blue: 0.49, alpha: 1)

func stroke(_ lines: [[CGPoint]], colour: NSColor) {
    let path = NSBezierPath()
    path.lineWidth = 58
    path.lineCapStyle = .round
    path.lineJoinStyle = .round
    for points in lines {
        path.move(to: points[0])
        for point in points.dropFirst() { path.line(to: point) }
    }
    colour.setStroke()
    path.stroke()
}

func drawIcon(side: CGFloat, template: Bool = false) {
    let ctx = NSGraphicsContext.current!.cgContext
    ctx.saveGState()
    defer { ctx.restoreGState() }
    ctx.translateBy(x: 0, y: side)
    ctx.scaleBy(x: side / 1024, y: -side / 1024)
    if template {
        ctx.translateBy(x: -400, y: -400)
        ctx.scaleBy(x: 1.78, y: 1.78)
    } else {
        let plate = NSBezierPath(roundedRect: CGRect(x: 100, y: 100, width: 824, height: 824),
                                 xRadius: 185, yRadius: 185)
        NSGradient(colors: [
            NSColor(srgbRed: 0.23, green: 0.36, blue: 0.32, alpha: 1),
            NSColor(srgbRed: 0.10, green: 0.19, blue: 0.17, alpha: 1),
        ])!.draw(in: plate, angle: 90)
    }
    stroke(corners, colour: template ? .black : cream)
    stroke(arrow, colour: template ? .black : apricot)
}

func writePNG(side: Int, to url: URL, template: Bool = false) throws {
    guard let rep = NSBitmapImageRep(
        bitmapDataPlanes: nil, pixelsWide: side, pixelsHigh: side,
        bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
        colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0
    ) else { throw NSError(domain: "icon", code: 1) }

    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    drawIcon(side: CGFloat(side), template: template)
    NSGraphicsContext.restoreGraphicsState()

    guard let data = rep.representation(using: .png, properties: [:]) else {
        throw NSError(domain: "icon", code: 2)
    }
    try data.write(to: url)
}

let variants: [(name: String, side: Int)] = [
    ("icon_16x16", 16), ("icon_16x16@2x", 32),
    ("icon_32x32", 32), ("icon_32x32@2x", 64),
    ("icon_128x128", 128), ("icon_128x128@2x", 256),
    ("icon_256x256", 256), ("icon_256x256@2x", 512),
    ("icon_512x512", 512), ("icon_512x512@2x", 1024),
]

for variant in variants {
    try writePNG(side: variant.side, to: outputURL.appendingPathComponent("\(variant.name).png"))
}
print("Wrote \(variants.count) images to \(outputURL.path)")

try writePNG(side: 256, to: repoRoot.appendingPathComponent("docs/icon.png"))
try writePNG(side: 36, to: repoRoot.appendingPathComponent("Resources/MenuBarTemplate.png"), template: true)
