import AppKit
import SwiftUI
import XCTest
@testable import ArenaBridge

@MainActor
final class LayoutTests: XCTestCase {
    func testMainSettingsAndDictationWindows() throws {
        _ = NSApplication.shared
        try inspect(ConnectionView(session: SessionModel(), version: "0.1.3", checksUpdatesAutomatically: false), "main", 640, 480)
        try inspect(ConnectionView(session: SessionModel(), version: "0.1.3", checksUpdatesAutomatically: false), "main-small", 540, 420)
        try inspect(ComponentsView(), "settings", 520, 220)
        try inspect(VoiceSetupView(), "voice", 495, 360)
        try inspect(VoiceSetupView(), "voice-small", 350, 230, checkScroll: true)
    }

    private func inspect<V: View>(_ root: V, _ name: String, _ width: CGFloat,
                                 _ height: CGFloat, checkScroll: Bool = false) throws {
        let bounds = NSRect(x: 0, y: 0, width: width, height: height)
        let window = NSWindow(contentRect: bounds, styleMask: [.titled, .resizable],
                              backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }
        let view = NSHostingView(rootView: root.background(Color(nsColor: .windowBackgroundColor)))
        window.contentView = view
        window.setContentSize(bounds.size)
        window.orderFrontRegardless()
        RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.3))
        view.layoutSubtreeIfNeeded()
        XCTAssertEqual(view.bounds.size, bounds.size)
        if checkScroll {
            let scroll = try XCTUnwrap(firstScrollView(in: view))
            let document = try XCTUnwrap(scroll.documentView)
            XCTAssertGreaterThan(document.bounds.height, scroll.contentView.bounds.height)
            let bottom = document.bounds.maxY - scroll.contentView.bounds.height
            scroll.contentView.scroll(to: NSPoint(x: 0, y: bottom))
            scroll.reflectScrolledClipView(scroll.contentView)
            XCTAssertEqual(scroll.contentView.bounds.maxY, document.bounds.maxY, accuracy: 1)
            RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.2))
        }
        guard let directory = ProcessInfo.processInfo.environment["ARENA_UI_PREVIEWS"] else { return }
        let destination = URL(fileURLWithPath: directory, isDirectory: true)
        try FileManager.default.createDirectory(at: destination, withIntermediateDirectories: true)
        let image = try XCTUnwrap(view.bitmapImageRepForCachingDisplay(in: view.bounds))
        view.cacheDisplay(in: view.bounds, to: image)
        let data = try XCTUnwrap(image.representation(using: .png, properties: [:]))
        try data.write(to: destination.appendingPathComponent(name + ".png"))
    }

    private func firstScrollView(in view: NSView) -> NSScrollView? {
        if let scroll = view as? NSScrollView { return scroll }
        for child in view.subviews {
            if let scroll = firstScrollView(in: child) { return scroll }
        }
        return nil
    }
}
