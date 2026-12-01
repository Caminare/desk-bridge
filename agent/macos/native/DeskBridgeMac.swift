// DeskBridge macOS capture shim (P2). ScreenCaptureKit is an Objective-C/Swift API with async callbacks, so this small
// library wraps one SCStream behind a blocking C interface that the .NET agent calls through P/Invoke:
//
//   db_capture_start  -> handle (or null and an error message)
//   db_capture_next   -> waits for a new frame and hands out its pixels, valid until the next call or stop
//   db_capture_stop   -> stops the stream and frees the handle
//
// Frames are 32-bit BGRA in sRGB, scaled by ScreenCaptureKit to the size asked for, optionally cropped to a source
// rectangle (in display points) and with or without the pointer drawn in.
//
// The same library also has the other macOS calls that need Core Foundation objects, which are awkward from C#:
// JPEG encoding (ImageIO), the keep-awake power assertion (IOKit) and the permission checks.

import ApplicationServices
import CoreGraphics
import CoreMedia
import CoreVideo
import Foundation
import ImageIO
import IOKit.pwr_mgt
import ScreenCaptureKit
import UniformTypeIdentifiers

private let statusFrame: Int32 = 0
private let statusNoChange: Int32 = 1
private let statusLost: Int32 = 2

@available(macOS 12.3, *)
private final class Capture: NSObject, SCStreamOutput, SCStreamDelegate {
    private let condition = NSCondition()
    private let queue = DispatchQueue(label: "deskbridge.capture")
    private var stream: SCStream?
    private var latest: CVPixelBuffer?
    private var latestSeq: UInt64 = 0
    private var handedSeq: UInt64 = 0
    private var held: CVPixelBuffer?
    private var lost = false

    func start(displayID: CGDirectDisplayID, width: Int, height: Int, source: CGRect?, showCursor: Bool, fps: Int) -> String? {
        var shareable: SCShareableContent?
        var failure: Error?
        let got = DispatchSemaphore(value: 0)
        SCShareableContent.getExcludingDesktopWindows(false, onScreenWindowsOnly: true) { content, error in
            shareable = content
            failure = error
            got.signal()
        }
        if got.wait(timeout: .now() + 10) == .timedOut { return "timed out listing displays" }
        guard let content = shareable else {
            return "screen recording is not allowed (\(failure?.localizedDescription ?? "no content"))"
        }
        guard let display = content.displays.first(where: { $0.displayID == displayID }) else {
            return "display \(displayID) not found"
        }

        let filter = SCContentFilter(display: display, excludingWindows: [])
        let config = SCStreamConfiguration()
        config.width = width
        config.height = height
        config.pixelFormat = kCVPixelFormatType_32BGRA
        config.colorSpaceName = CGColorSpace.sRGB
        config.minimumFrameInterval = CMTime(value: 1, timescale: CMTimeScale(max(1, fps)))
        config.queueDepth = 4
        config.showsCursor = showCursor
        config.scalesToFit = true
        if let source { config.sourceRect = source }

        let stream = SCStream(filter: filter, configuration: config, delegate: self)
        do {
            try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: queue)
        } catch {
            return "could not add the stream output: \(error.localizedDescription)"
        }
        var startError: Error?
        let started = DispatchSemaphore(value: 0)
        stream.startCapture { error in
            startError = error
            started.signal()
        }
        if started.wait(timeout: .now() + 10) == .timedOut { return "timed out starting capture" }
        if let startError { return "could not start capture: \(startError.localizedDescription)" }
        self.stream = stream
        return nil
    }

    func stop() {
        if let stream {
            let done = DispatchSemaphore(value: 0)
            stream.stopCapture { _ in done.signal() }
            _ = done.wait(timeout: .now() + 5)
        }
        stream = nil
        condition.lock()
        release()
        latest = nil
        condition.unlock()
    }

    /// Waits for a frame newer than the one handed out last, or returns the current one when forced.
    func next(timeoutMs: Int, force: Bool, base: UnsafeMutablePointer<UnsafeMutableRawPointer?>,
              width: UnsafeMutablePointer<Int32>, height: UnsafeMutablePointer<Int32>, stride: UnsafeMutablePointer<Int32>) -> Int32 {
        condition.lock()
        defer { condition.unlock() }
        release()
        let deadline = Date().addingTimeInterval(Double(max(0, timeoutMs)) / 1000)
        while !lost && latestSeq == handedSeq && !(force && latest != nil) {
            if !condition.wait(until: deadline) { break }
        }
        if lost { return statusLost }
        guard let buffer = latest, latestSeq != handedSeq || force else { return statusNoChange }
        CVPixelBufferLockBaseAddress(buffer, .readOnly)
        held = buffer
        handedSeq = latestSeq
        base.pointee = CVPixelBufferGetBaseAddress(buffer)
        width.pointee = Int32(CVPixelBufferGetWidth(buffer))
        height.pointee = Int32(CVPixelBufferGetHeight(buffer))
        stride.pointee = Int32(CVPixelBufferGetBytesPerRow(buffer))
        return statusFrame
    }

    private func release() {
        if let held { CVPixelBufferUnlockBaseAddress(held, .readOnly) }
        held = nil
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen, sampleBuffer.isValid,
              let attachments = CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, createIfNecessary: false) as? [[SCStreamFrameInfo: Any]],
              let info = attachments.first,
              let raw = info[.status] as? Int, let status = SCFrameStatus(rawValue: raw), status == .complete,
              let buffer = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
        condition.lock()
        latest = buffer
        latestSeq &+= 1
        condition.signal()
        condition.unlock()
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        condition.lock()
        lost = true
        condition.broadcast()
        condition.unlock()
    }
}

private func copyError(_ message: String, _ out: UnsafeMutablePointer<CChar>?, _ length: Int32) {
    guard let out, length > 0 else { return }
    let bytes = Array(message.utf8.prefix(Int(length) - 1))
    for (i, b) in bytes.enumerated() { out[i] = CChar(bitPattern: b) }
    out[bytes.count] = 0
}

/// 1 when ScreenCaptureKit exists on this macOS (12.3 or later).
@_cdecl("db_capture_supported")
public func db_capture_supported() -> Int32 {
    if #available(macOS 12.3, *) { return 1 }
    return 0
}

/// Starts capturing a display. srcW <= 0 captures the whole display; otherwise (srcX, srcY, srcW, srcH) is the part of
/// it to capture, in points. Returns null and writes a message to error on failure.
@_cdecl("db_capture_start")
public func db_capture_start(_ displayID: UInt32, _ width: Int32, _ height: Int32,
                             _ srcX: Double, _ srcY: Double, _ srcW: Double, _ srcH: Double,
                             _ showCursor: Int32, _ fps: Int32,
                             _ error: UnsafeMutablePointer<CChar>?, _ errorLength: Int32) -> UnsafeMutableRawPointer? {
    guard #available(macOS 12.3, *) else {
        copyError("ScreenCaptureKit needs macOS 12.3 or later", error, errorLength)
        return nil
    }
    let capture = Capture()
    let source = srcW > 0 && srcH > 0 ? CGRect(x: srcX, y: srcY, width: srcW, height: srcH) : nil
    if let message = capture.start(displayID: displayID, width: Int(width), height: Int(height), source: source,
                                   showCursor: showCursor != 0, fps: Int(fps)) {
        copyError(message, error, errorLength)
        return nil
    }
    return Unmanaged.passRetained(capture).toOpaque()
}

/// Waits up to timeoutMs for a new frame. Returns 0 with the frame's pixels (valid until the next call or stop),
/// 1 when nothing changed, 2 when the stream stopped (display gone, permission revoked).
@_cdecl("db_capture_next")
public func db_capture_next(_ handle: UnsafeMutableRawPointer, _ timeoutMs: Int32, _ force: Int32,
                            _ base: UnsafeMutablePointer<UnsafeMutableRawPointer?>,
                            _ width: UnsafeMutablePointer<Int32>, _ height: UnsafeMutablePointer<Int32>,
                            _ stride: UnsafeMutablePointer<Int32>) -> Int32 {
    guard #available(macOS 12.3, *) else { return statusLost }
    let capture = Unmanaged<Capture>.fromOpaque(handle).takeUnretainedValue()
    return capture.next(timeoutMs: Int(timeoutMs), force: force != 0, base: base, width: width, height: height, stride: stride)
}

/// Stops the stream and frees the handle.
@_cdecl("db_capture_stop")
public func db_capture_stop(_ handle: UnsafeMutableRawPointer) {
    guard #available(macOS 12.3, *) else { return }
    let capture = Unmanaged<Capture>.fromOpaque(handle).takeRetainedValue()
    capture.stop()
}

// MARK: - JPEG

/// Encodes a BGRA image (alpha ignored) as a JPEG at quality 0...1. Returns the length and sets out to a malloc'd
/// buffer the caller frees with db_free, or returns -1 on failure.
@_cdecl("db_jpeg_encode")
public func db_jpeg_encode(_ base: UnsafeRawPointer, _ width: Int32, _ height: Int32, _ stride: Int32, _ quality: Double,
                           _ out: UnsafeMutablePointer<UnsafeMutableRawPointer?>) -> Int32 {
    out.pointee = nil
    guard width > 0, height > 0, stride >= width * 4,
          let provider = CGDataProvider(dataInfo: nil, data: base, size: Int(stride) * Int(height), releaseData: { _, _, _ in }),
          let space = CGColorSpace(name: CGColorSpace.sRGB),
          let image = CGImage(width: Int(width), height: Int(height), bitsPerComponent: 8, bitsPerPixel: 32,
                              bytesPerRow: Int(stride), space: space,
                              bitmapInfo: CGBitmapInfo(rawValue: CGBitmapInfo.byteOrder32Little.rawValue | CGImageAlphaInfo.noneSkipFirst.rawValue),
                              provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent) else { return -1 }
    let data = NSMutableData()
    guard let destination = CGImageDestinationCreateWithData(data as CFMutableData, UTType.jpeg.identifier as CFString, 1, nil) else { return -1 }
    let options: [CFString: Any] = [kCGImageDestinationLossyCompressionQuality: max(0, min(1, quality))]
    CGImageDestinationAddImage(destination, image, options as CFDictionary)
    guard CGImageDestinationFinalize(destination), data.length > 0, let copy = malloc(data.length) else { return -1 }
    memcpy(copy, data.bytes, data.length)
    out.pointee = copy
    return Int32(data.length)
}

/// Frees a buffer returned by db_jpeg_encode.
@_cdecl("db_free")
public func db_free(_ pointer: UnsafeMutableRawPointer?) {
    free(pointer)
}

// MARK: - Keep awake

private var powerAssertion: IOPMAssertionID = 0
private let powerLock = NSLock()

/// Keeps the display (and so the system) awake while held. Returns 1 on success.
@_cdecl("db_power_hold")
public func db_power_hold(_ held: Int32) -> Int32 {
    powerLock.lock()
    defer { powerLock.unlock() }
    if held != 0 {
        if powerAssertion != 0 { return 1 }
        var id: IOPMAssertionID = 0
        let result = IOPMAssertionCreateWithName(kIOPMAssertionTypePreventUserIdleDisplaySleep as CFString,
                                                 IOPMAssertionLevel(kIOPMAssertionLevelOn),
                                                 "DeskBridge agent: keep awake is on" as CFString, &id)
        guard result == kIOReturnSuccess else { return 0 }
        powerAssertion = id
        return 1
    }
    if powerAssertion != 0 {
        IOPMAssertionRelease(powerAssertion)
        powerAssertion = 0
    }
    return 1
}

/// Tells macOS the user is active, which resets the idle timer behind the screen saver and the idle lock.
@_cdecl("db_user_activity")
public func db_user_activity() {
    var id: IOPMAssertionID = 0
    _ = IOPMAssertionDeclareUserActivity("DeskBridge agent: keep awake is on" as CFString, kIOPMUserActiveLocal, &id)
}

// MARK: - Permissions

/// 1 when this process may post input events (Accessibility). prompt != 0 shows the system prompt if not.
@_cdecl("db_accessibility_trusted")
public func db_accessibility_trusted(_ prompt: Int32) -> Int32 {
    let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
    return AXIsProcessTrustedWithOptions([key: prompt != 0] as CFDictionary) ? 1 : 0
}

/// 1 when this process may record the screen. request != 0 asks for it (the system shows its prompt once).
@_cdecl("db_screen_capture_access")
public func db_screen_capture_access(_ request: Int32) -> Int32 {
    if CGPreflightScreenCaptureAccess() { return 1 }
    return request != 0 && CGRequestScreenCaptureAccess() ? 1 : 0
}
