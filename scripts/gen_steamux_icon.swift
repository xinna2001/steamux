import AppKit
import CoreGraphics
import Foundation

// Usage: swift gen_steamux_icon.swift <mode: ios-appdir | png-single> <out-path>
// Renders the SteaMux Spatial Obsidian icon (#162033 -> #0B101C -> #05070D) with
// 3D Titanium "S" emblem + Interlocking Cyan-Sapphire Liquid-Glass Wing (ARMux design family).
let args = CommandLine.arguments
let mode = args.count > 1 ? args[1] : "ios-appdir"
let outTarget = args.count > 2 ? args[2] : "."

func renderSteaMuxIconPng(size sz: Int, roundedMask: Bool) -> Data {
    let rep = NSBitmapImageRep(
        bitmapDataPlanes: nil,
        pixelsWide: sz,
        pixelsHigh: sz,
        bitsPerSample: 8,
        samplesPerPixel: 4,
        hasAlpha: true,
        isPlanar: false,
        colorSpaceName: .deviceRGB,
        bytesPerRow: 0,
        bitsPerPixel: 0
    )!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    let ctx = NSGraphicsContext.current!.cgContext
    let s = CGFloat(sz)
    let cs = CGColorSpaceCreateDeviceRGB()

    func pt(_ cx: CGFloat, _ cy: CGFloat) -> CGPoint {
        return CGPoint(x: s * cx, y: s * (1.0 - cy))
    }

    let fullRect = CGRect(x: 0, y: 0, width: s, height: s)
    if roundedMask {
        ctx.clear(fullRect)
        let radius = s * 0.225
        let clipPath = CGPath(roundedRect: fullRect, cornerWidth: radius, cornerHeight: radius, transform: nil)
        ctx.addPath(clipPath)
        ctx.clip()
    } else {
        ctx.setFillColor(CGColor(red: 11.0 / 255.0, green: 16.0 / 255.0, blue: 28.0 / 255.0, alpha: 1.0))
        ctx.fill(fullRect)
    }

    // 1. Spatial Obsidian-Sapphire Linear Gradient (#162033 -> #0B101C -> #05070D)
    let bgColors: [CGColor] = [
        CGColor(red: 22.0 / 255.0, green: 32.0 / 255.0, blue: 51.0 / 255.0, alpha: 1.0),
        CGColor(red: 11.0 / 255.0, green: 16.0 / 255.0, blue: 28.0 / 255.0, alpha: 1.0),
        CGColor(red: 5.0 / 255.0, green: 7.0 / 255.0, blue: 13.0 / 255.0, alpha: 1.0)
    ]
    let bgGrad = CGGradient(colorsSpace: cs, colors: bgColors as CFArray, locations: [0.0, 0.48, 1.0])!
    ctx.drawLinearGradient(bgGrad, start: pt(0.20, 0.0), end: pt(0.80, 1.0), options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])

    // 2. Subsurface Cyan & Indigo Glows
    let glow1Colors: [CGColor] = [
        CGColor(red: 45.0 / 255.0, green: 212.0 / 255.0, blue: 191.0 / 255.0, alpha: 0.40),
        CGColor(red: 14.0 / 255.0, green: 165.0 / 255.0, blue: 233.0 / 255.0, alpha: 0.18),
        CGColor(red: 0, green: 0, blue: 0, alpha: 0)
    ]
    let glow1Grad = CGGradient(colorsSpace: cs, colors: glow1Colors as CFArray, locations: [0.0, 0.55, 1.0])!
    ctx.drawRadialGradient(glow1Grad, startCenter: pt(0.45, 0.46), startRadius: 0, endCenter: pt(0.45, 0.46), endRadius: s * 0.44, options: [])

    let glow2Colors: [CGColor] = [
        CGColor(red: 99.0 / 255.0, green: 102.0 / 255.0, blue: 241.0 / 255.0, alpha: 0.36),
        CGColor(red: 0, green: 0, blue: 0, alpha: 0)
    ]
    let glow2Grad = CGGradient(colorsSpace: cs, colors: glow2Colors as CFArray, locations: [0.0, 1.0])!
    ctx.drawRadialGradient(glow2Grad, startCenter: pt(0.64, 0.58), startRadius: 0, endCenter: pt(0.64, 0.58), endRadius: s * 0.38, options: [])

    // 3. Sculpted Titanium "S" Curve
    let sCurve = CGMutablePath()
    sCurve.move(to: pt(0.68, 0.25))
    sCurve.addCurve(to: pt(0.32, 0.36), control1: pt(0.56, 0.15), control2: pt(0.31, 0.20))
    sCurve.addCurve(to: pt(0.69, 0.64), control1: pt(0.33, 0.52), control2: pt(0.69, 0.48))
    sCurve.addCurve(to: pt(0.31, 0.75), control1: pt(0.69, 0.80), control2: pt(0.44, 0.85))

    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -s * 0.018), blur: max(1.0, s * 0.032), color: CGColor(red: 0, green: 0, blue: 0, alpha: 0.70))
    ctx.beginTransparencyLayer(auxiliaryInfo: nil)
    ctx.saveGState()
    ctx.addPath(sCurve)
    ctx.setLineWidth(s * 0.115)
    ctx.setLineCap(.round)
    ctx.setLineJoin(.round)
    ctx.replacePathWithStrokedPath()
    ctx.clip()
    let titaniumColors: [CGColor] = [
        CGColor(red: 248.0 / 255.0, green: 250.0 / 255.0, blue: 252.0 / 255.0, alpha: 1.0),
        CGColor(red: 226.0 / 255.0, green: 232.0 / 255.0, blue: 240.0 / 255.0, alpha: 1.0),
        CGColor(red: 148.0 / 255.0, green: 163.0 / 255.0, blue: 184.0 / 255.0, alpha: 1.0),
        CGColor(red: 100.0 / 255.0, green: 116.0 / 255.0, blue: 139.0 / 255.0, alpha: 1.0)
    ]
    let titaniumGrad = CGGradient(colorsSpace: cs, colors: titaniumColors as CFArray, locations: [0.0, 0.38, 0.75, 1.0])!
    ctx.drawLinearGradient(titaniumGrad, start: pt(0.30, 0.18), end: pt(0.70, 0.82), options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
    ctx.restoreGState()
    ctx.endTransparencyLayer()
    ctx.restoreGState()

    // 4. Interlocking Cyan-Sapphire Liquid-Glass Wing Sweeping Across the "S" Waist
    let wing = CGMutablePath()
    wing.move(to: pt(0.15, 0.59))
    wing.addCurve(to: pt(0.86, 0.41), control1: pt(0.32, 0.46), control2: pt(0.60, 0.39))
    wing.addCurve(to: pt(0.83, 0.51), control1: pt(0.90, 0.42), control2: pt(0.89, 0.50))
    wing.addCurve(to: pt(0.19, 0.68), control1: pt(0.58, 0.55), control2: pt(0.34, 0.59))
    wing.addCurve(to: pt(0.15, 0.59), control1: pt(0.14, 0.70), control2: pt(0.12, 0.63))
    wing.closeSubpath()

    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -s * 0.014), blur: max(1.0, s * 0.026), color: CGColor(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0, alpha: 0.45))
    ctx.beginTransparencyLayer(auxiliaryInfo: nil)
    ctx.saveGState()
    ctx.addPath(wing)
    ctx.clip()
    let wingColors: [CGColor] = [
        CGColor(red: 20.0 / 255.0, green: 184.0 / 255.0, blue: 166.0 / 255.0, alpha: 0.90),
        CGColor(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0, alpha: 0.94),
        CGColor(red: 99.0 / 255.0, green: 102.0 / 255.0, blue: 241.0 / 255.0, alpha: 0.95),
        CGColor(red: 165.0 / 255.0, green: 243.0 / 255.0, blue: 252.0 / 255.0, alpha: 0.98)
    ]
    let wingGrad = CGGradient(colorsSpace: cs, colors: wingColors as CFArray, locations: [0.0, 0.46, 0.82, 1.0])!
    ctx.drawLinearGradient(wingGrad, start: pt(0.14, 0.65), end: pt(0.88, 0.42), options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
    ctx.restoreGState()
    ctx.endTransparencyLayer()
    ctx.restoreGState()

    NSGraphicsContext.restoreGraphicsState()
    return rep.representation(using: .png, properties: [:])!
}

let fm = FileManager.default
if mode == "ios-appdir" {
    try fm.createDirectory(atPath: outTarget, withIntermediateDirectories: true)
    let specs: [(String, Int)] = [
        ("AppIcon20x20@2x.png", 40),
        ("AppIcon20x20@3x.png", 60),
        ("AppIcon29x29@2x.png", 58),
        ("AppIcon29x29@3x.png", 87),
        ("AppIcon40x40@2x.png", 80),
        ("AppIcon40x40@3x.png", 120),
        ("AppIcon60x60@2x.png", 120),
        ("AppIcon60x60@3x.png", 180),
        ("AppIcon76x76@2x.png", 152),
        ("AppIcon83.5x83.5@2x.png", 167),
        ("AppIcon1024x1024.png", 1024)
    ]
    for (name, px) in specs {
        let data = renderSteaMuxIconPng(size: px, roundedMask: false)
        try data.write(to: URL(fileURLWithPath: (outTarget as NSString).appendingPathComponent(name)))
    }
    print("Generated iOS AppIcon set in \(outTarget)")
} else {
    let data = renderSteaMuxIconPng(size: 512, roundedMask: true)
    try data.write(to: URL(fileURLWithPath: outTarget))
    print("Generated SteaMux icon PNG at \(outTarget)")
}
