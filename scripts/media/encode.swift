// Manual trailer export. Read only the Movie Maker frames and matching game
// mix from one local capture. Neither original files nor metadata are copied.
import AVFoundation
import CoreGraphics
import CoreVideo
import Darwin
import Foundation
import ImageIO
import UniformTypeIdentifiers

struct EncodeError: Error, CustomStringConvertible {
    let description: String
    init(_ message: String) { description = message }
}

struct Trailer {
    static let frames = 660
    static let fps: Int32 = 30
    static let sampleRate: Int32 = 48_000
    static let samples = AVAudioFrameCount(sampleRate / fps)
    static let length = CMTime(value: Int64(frames), timescale: fps)
    static let byteLimit = 70 * 1024 * 1024
    let folder: URL
    let output: URL

    init(_ args: [String]) throws {
        guard args.count == 5, args[1] == "--input", args[2].hasPrefix("/"),
              args[3] == "--output", args[4].hasPrefix("/"), args[4].hasSuffix(".mp4") else {
            throw EncodeError("Use --input /absolute/capture-folder --output /absolute/fresh.mp4")
        }
        folder = URL(fileURLWithPath: args[2], isDirectory: true)
        output = URL(fileURLWithPath: args[4], isDirectory: false)
        var info = stat()
        guard lstat(output.path, &info) == -1, errno == ENOENT else {
            throw EncodeError("Choose a fresh output file. Existing items will never be replaced.")
        }
        for directory in [folder, output.deletingLastPathComponent()] {
            let attributes = try FileManager.default.attributesOfItem(atPath: directory.path)
            guard attributes[.type] as? FileAttributeType == .typeDirectory else {
                throw EncodeError("Use local capture and output directories.")
            }
        }
    }

    private func size(_ file: URL, below limit: Int) throws -> Int {
        let attributes = try FileManager.default.attributesOfItem(atPath: file.path)
        guard attributes[.type] as? FileAttributeType == .typeRegular,
              let bytes = attributes[.size] as? Int, bytes > 0, bytes < limit else {
            throw EncodeError("Invalid media file or size limit exceeded.")
        }
        return bytes
    }

    private func frame(_ index: Int, expected: CGSize? = nil) throws -> CGImage {
        let file = folder.appendingPathComponent(String(format: "mix%08d.png", index))
        _ = try size(file, below: 20 * 1024 * 1024)
        guard let source = CGImageSourceCreateWithURL(file as CFURL, nil),
              CGImageSourceGetType(source) as String? == UTType.png.identifier,
              CGImageSourceGetCount(source) == 1,
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int,
              let height = properties[kCGImagePropertyPixelHeight] as? Int,
              (width == 2796 && height == 1290) || (width == 1920 && height == 1080) || (width == 1280 && height == 720),
              expected == nil || expected == CGSize(width: width, height: height),
              let image = CGImageSourceCreateImageAtIndex(source, 0, [kCGImageSourceShouldCacheImmediately: true] as CFDictionary),
              image.width == width, image.height == height,
              CGImageSourceGetStatusAtIndex(source, 0) == .statusComplete else {
            throw EncodeError("Invalid PNG or changed resolution at frame \(index).")
        }
        return image
    }

    private func draw(_ index: Int, from source: CGSize, to extent: CGSize, pool: CVPixelBufferPool) throws -> CVPixelBuffer {
        let image = try frame(index, expected: source)
        var result: CVPixelBuffer?
        guard CVPixelBufferPoolCreatePixelBuffer(kCFAllocatorDefault, pool, &result) == kCVReturnSuccess,
              let buffer = result, CVPixelBufferLockBaseAddress(buffer, []) == kCVReturnSuccess else {
            throw EncodeError("Cannot allocate the video frame.")
        }
        defer { CVPixelBufferUnlockBaseAddress(buffer, []) }
        let format = CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
        guard let pixels = CVPixelBufferGetBaseAddress(buffer), let space = CGColorSpace(name: CGColorSpace.sRGB),
              let canvas = CGContext(data: pixels, width: Int(extent.width), height: Int(extent.height), bitsPerComponent: 8,
                  bytesPerRow: CVPixelBufferGetBytesPerRow(buffer), space: space, bitmapInfo: format) else {
            throw EncodeError("Cannot create the video buffer.")
        }
        canvas.setBlendMode(.copy)
        canvas.interpolationQuality = .high
        canvas.draw(image, in: CGRect(origin: .zero, size: extent))
        return buffer
    }

    private func recording() throws -> AVAudioFile {
        let file = folder.appendingPathComponent("mix.wav")
        _ = try size(file, below: 16 * 1024 * 1024)
        let sound = try AVAudioFile(forReading: file, commonFormat: .pcmFormatFloat32, interleaved: true)
        let source = sound.fileFormat
        guard source.streamDescription.pointee.mFormatID == kAudioFormatLinearPCM,
              source.sampleRate == Double(Self.sampleRate), source.channelCount == 2,
              sound.length >= AVAudioFramePosition(Self.frames) * AVAudioFramePosition(Self.samples) else {
            throw EncodeError("The capture needs 22 seconds of 48 kHz stereo PCM.")
        }
        return sound
    }

    // One video frame shares a clock with exactly 1,600 stereo samples. Core
    // Media copies each block before the buffer is reused. Keep recorded silence.
    private func audioFrame(_ index: Int, _ sound: AVAudioFile, _ pcm: AVAudioPCMBuffer) throws -> CMSampleBuffer {
        try sound.read(into: pcm, frameCount: Self.samples)
        let time = CMTime(value: Int64(index), timescale: Self.fps)
        var block: CMSampleBuffer?
        guard pcm.frameLength == Self.samples,
              CMAudioSampleBufferCreateWithPacketDescriptions(allocator: kCFAllocatorDefault,
                  dataBuffer: nil, dataReady: false, makeDataReadyCallback: nil, refcon: nil,
                  formatDescription: pcm.format.formatDescription, sampleCount: Int(Self.samples),
                  presentationTimeStamp: time, packetDescriptions: nil, sampleBufferOut: &block) == noErr,
              let sample = block,
              CMSampleBufferSetDataBufferFromAudioBufferList(sample, blockBufferAllocator: kCFAllocatorDefault,
                  blockBufferMemoryAllocator: kCFAllocatorDefault, flags: 0, bufferList: pcm.audioBufferList) == noErr,
              CMSampleBufferSetDataReady(sample) == noErr else {
            throw EncodeError("Invalid PCM at frame \(index).")
        }
        return sample
    }

    private func encode(_ destination: URL, from source: CGSize, to extent: CGSize) async throws {
        let sound = try recording()
        guard let pcm = AVAudioPCMBuffer(pcmFormat: sound.processingFormat, frameCapacity: Self.samples) else {
            throw EncodeError("Cannot allocate game audio.")
        }
        let writer = try AVAssetWriter(outputURL: destination, fileType: .mp4)
        writer.metadata = []
        writer.shouldOptimizeForNetworkUse = true
        let width = Int(extent.width), height = Int(extent.height)
        let compression: [String: Any] = [
            AVVideoAverageBitRateKey: 11_000_000,
            AVVideoMaxKeyFrameIntervalKey: 30, AVVideoExpectedSourceFrameRateKey: 30,
            AVVideoAllowFrameReorderingKey: false, AVVideoProfileLevelKey: AVVideoProfileLevelH264High40
        ]
        let video = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: width, AVVideoHeightKey: height,
            AVVideoCompressionPropertiesKey: compression,
            AVVideoColorPropertiesKey: [
                AVVideoColorPrimariesKey: AVVideoColorPrimaries_ITU_R_709_2,
                AVVideoTransferFunctionKey: AVVideoTransferFunction_ITU_R_709_2,
                AVVideoYCbCrMatrixKey: AVVideoYCbCrMatrix_ITU_R_709_2
            ]
        ])
        let audio = AVAssetWriterInput(mediaType: .audio, outputSettings: [
            AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: Self.sampleRate,
            AVNumberOfChannelsKey: 2, AVEncoderBitRateKey: 256_000
        ], sourceFormatHint: pcm.format.formatDescription)
        let images = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: video, sourcePixelBufferAttributes: [
            kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
            kCVPixelBufferWidthKey as String: width, kCVPixelBufferHeightKey as String: height,
            kCVPixelBufferCGBitmapContextCompatibilityKey as String: true,
            kCVPixelBufferIOSurfacePropertiesKey as String: [:] as NSDictionary
        ])
        for input in [video, audio] {
            input.metadata = []
            guard writer.canAdd(input) else { throw EncodeError("The H.264/AAC encoder is unavailable.") }
            writer.add(input)
        }
        guard writer.startWriting() else { throw EncodeError("Cannot start the H.264/AAC encoder.") }
        defer { if writer.status == .writing { writer.cancelWriting() } }
        writer.startSession(atSourceTime: .zero)
        guard let pool = images.pixelBufferPool else { throw EncodeError("No video buffer pool.") }

        // AVFoundation applies backpressure independently on each track.
        // Feed whichever input is ready, preferring the one behind.
        var picture = 0, mix = 0
        var deadline = ProcessInfo.processInfo.systemUptime + 20
        while picture < Self.frames || mix < Self.frames {
            guard writer.status == .writing else { throw EncodeError("Encoding failed.") }
            let readyVideo = picture < Self.frames && video.isReadyForMoreMediaData
            let readyAudio = mix < Self.frames && audio.isReadyForMoreMediaData
            if readyVideo && (!readyAudio || picture <= mix) {
                try autoreleasepool {
                    let buffer = try draw(picture, from: source, to: extent, pool: pool)
                    let time = CMTime(value: Int64(picture), timescale: Self.fps)
                    guard images.append(buffer, withPresentationTime: time) else {
                        throw EncodeError("The encoder rejected video frame \(picture).")
                    }
                }
                picture += 1
                if picture == Self.frames { video.markAsFinished() }
            } else if readyAudio {
                try autoreleasepool {
                    guard audio.append(try audioFrame(mix, sound, pcm)) else {
                        throw EncodeError("The encoder rejected audio frame \(mix).")
                    }
                }
                mix += 1
                if mix == Self.frames { audio.markAsFinished() }
            } else {
                guard ProcessInfo.processInfo.systemUptime < deadline else { throw EncodeError("Encoding stalled.") }
                try await Task.sleep(nanoseconds: 2_000_000)
                continue
            }
            deadline = ProcessInfo.processInfo.systemUptime + 20
        }
        writer.endSession(atSourceTime: Self.length)
        await writer.finishWriting()
        guard writer.status == .completed else { throw EncodeError("The MP4 could not be finalized.") }
    }

    private func verify(_ movie: URL, _ extent: CGSize) async throws -> Int {
        let bytes = try size(movie, below: Self.byteLimit)
        let asset = AVURLAsset(url: movie)
        let tracks = try await asset.load(.tracks)
        guard tracks.count == 2, let video = tracks.first(where: { $0.mediaType == .video }),
              let audio = tracks.first(where: { $0.mediaType == .audio }),
              let image = try await video.load(.formatDescriptions).first,
              let sound = try await audio.load(.formatDescriptions).first,
              CMFormatDescriptionGetMediaSubType(image) == kCMVideoCodecType_H264,
              CMFormatDescriptionGetMediaSubType(sound) == kAudioFormatMPEG4AAC,
              let stream = CMAudioFormatDescriptionGetStreamBasicDescription(sound)?.pointee,
              stream.mChannelsPerFrame == 2, stream.mSampleRate == Double(Self.sampleRate),
              try await video.load(.naturalSize) == extent,
              abs(try await video.load(.nominalFrameRate) - Float(Self.fps)) < 0.01,
              abs(try await asset.load(.duration).seconds - Self.length.seconds) < 0.03,
              abs(try await audio.load(.timeRange).duration.seconds - Self.length.seconds) < 0.03 else {
            throw EncodeError("Incorrect tracks, codecs, dimensions, frame rate or duration.")
        }
        let reader = try AVAssetReader(asset: asset)
        let frames = AVAssetReaderTrackOutput(track: video, outputSettings: [
            kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
        ])
        frames.alwaysCopiesSampleData = false
        guard reader.canAdd(frames) else { throw EncodeError("Cannot verify the video track.") }
        reader.add(frames)
        guard reader.startReading() else { throw EncodeError("Cannot decode the trailer.") }
        for index in 0..<Self.frames {
            try autoreleasepool {
                guard let frame = frames.copyNextSampleBuffer(),
                      let buffer = CMSampleBufferGetImageBuffer(frame),
                      CVPixelBufferGetWidth(buffer) == Int(extent.width),
                      CVPixelBufferGetHeight(buffer) == Int(extent.height),
                      abs(CMSampleBufferGetPresentationTimeStamp(frame).seconds - Double(index)/Double(Self.fps)) < 0.002
                else { throw EncodeError("Invalid decoded sample at frame \(index).") }
            }
        }
        guard frames.copyNextSampleBuffer() == nil, reader.status == .completed else {
            throw EncodeError("The trailer contains unexpected video frames.")
        }
        return bytes
    }

    func run() async throws {
        let source = try autoreleasepool { () throws -> CGSize in
            let first = try frame(0)
            return CGSize(width: first.width, height: first.height)
        }
        // The entire phone viewport fits the preview, including its controls.
        // The exact scaled height is 885.84, rounded to the nearest even pixel.
        let extent = source.width == 2796 ? CGSize(width: 1920, height: 886) : source
        let partial = output.deletingLastPathComponent().appendingPathComponent(".\(UUID().uuidString).mp4")
        defer { try? FileManager.default.removeItem(at: partial) }
        try await encode(partial, from: source, to: extent)
        let bytes = try await verify(partial, extent)
        // Publish the verified file atomically. Even a concurrent export to
        // the same name must leave an existing destination untouched.
        guard renamex_np(partial.path, output.path, UInt32(RENAME_EXCL)) == 0 else {
            throw EncodeError("Cannot save the trailer to a fresh destination.")
        }
        print("ENCODE_PASS \(Int(extent.width))x\(Int(extent.height)) frames=660 fps=30 seconds=22 video=h264 audio=aac bytes=\(bytes)")
    }
}

do {
    try await Trailer(CommandLine.arguments).run()
} catch {
    let reason = (error as? EncodeError)?.description ?? "Unable to process the local capture."
    FileHandle.standardError.write(Data("Trailer encoding failed. \(reason)\n".utf8))
    exit(1)
}
