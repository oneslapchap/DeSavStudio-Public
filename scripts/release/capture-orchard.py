#!/usr/bin/env python3
"""Replay the embedded Orchard build in a disposable project. Native output is always new."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import sys
import subprocess
import tempfile

sys.dont_write_bytecode = True
from candidate import capture_inputs

ROOT = Path(__file__).resolve().parents[2]
GODOT = Path("/Applications/Godot.app/Contents/MacOS/Godot")
SWIFTC = Path("/usr/bin/swiftc")
SHOTS = {"in-flight.png": 202, "won.png": 264}

# This fixed Swift source is compiled before opening a native window. It has
# no command-line interface, file picker, screen capture or microphone access.
ENCODER = r'''// Fixed native encoder. Only the numbered Orchard frames enter this track.
import AVFoundation
import CoreVideo
import CoreGraphics
import Foundation
import ImageIO

struct CaptureError: Error, CustomStringConvertible {
    let description: String
    init(_ message: String) { description = message }
}

@main struct OrchardEncoder {
    static let width = 900, height = 640, count = 265
    static let fps: Int32 = 25
    static let size = CGSize(width: width, height: height)
    static let directory = URL(fileURLWithPath: FileManager.default.currentDirectoryPath)
    static let raw = directory.appendingPathComponent("picture.mp4")
    static let movie = directory.appendingPathComponent("media/gameplay.mp4")
    static let attributes: [String: Any] = [
        kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
        kCVPixelBufferWidthKey as String: width,
        kCVPixelBufferHeightKey as String: height,
        kCVPixelBufferCGBitmapContextCompatibilityKey as String: true,
        kCVPixelBufferIOSurfacePropertiesKey as String: [:] as NSDictionary
    ]

    static func fill(_ buffer: CVPixelBuffer, index: Int) throws {
        let path = directory.appendingPathComponent(String(format: "game/frames/frame-%03d.png", index))
        guard let source = CGImageSourceCreateWithURL(path as CFURL, nil),
              CGImageSourceGetCount(source) == 1,
              let image = CGImageSourceCreateImageAtIndex(source, 0, nil),
              image.width == width && image.height == height,
              CVPixelBufferLockBaseAddress(buffer, []) == kCVReturnSuccess else {
            throw CaptureError("Invalid Orchard image at frame \(index).")
        }
        defer { CVPixelBufferUnlockBaseAddress(buffer, []) }
        let format = CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
        guard let pixels = CVPixelBufferGetBaseAddress(buffer), let space = CGColorSpace(name: CGColorSpace.sRGB),
              let canvas = CGContext(data: pixels, width: width, height: height, bitsPerComponent: 8,
                  bytesPerRow: CVPixelBufferGetBytesPerRow(buffer), space: space, bitmapInfo: format) else {
            throw CaptureError("Cannot create the video buffer.")
        }
        canvas.draw(image, in: CGRect(origin: .zero, size: size))
    }

    static func encode() async throws {
        guard !FileManager.default.fileExists(atPath: movie.path) else {
            throw CaptureError("Refusing to overwrite an existing clip.")
        }
        let writer = try AVAssetWriter(outputURL: raw, fileType: .mp4)
        let settings: [String: Any] = [
            AVVideoCodecKey: AVVideoCodecType.h264,
            AVVideoWidthKey: width, AVVideoHeightKey: height,
            AVVideoCompressionPropertiesKey: [
                AVVideoAverageBitRateKey: 5_000_000, AVVideoMaxKeyFrameIntervalKey: 25,
                AVVideoExpectedSourceFrameRateKey: fps, AVVideoAllowFrameReorderingKey: false
            ] as [String: Any]
        ]
        let video = AVAssetWriterInput(mediaType: .video, outputSettings: settings)
        video.expectsMediaDataInRealTime = false
        let adaptor = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: video,
            sourcePixelBufferAttributes: attributes)
        guard writer.canAdd(video) else { throw CaptureError("No compatible H.264 video writer.") }
        writer.add(video)
        guard writer.startWriting() else { throw writer.error ?? CaptureError("Video writer failed.") }
        writer.startSession(atSourceTime: .zero)
        guard let pool = adaptor.pixelBufferPool else { throw CaptureError("No video buffer pool.") }
        for i in 0..<count {
            let deadline = Date().addingTimeInterval(15)
            while !video.isReadyForMoreMediaData {
                guard writer.status == .writing && Date() < deadline else {
                    throw writer.error ?? CaptureError("Video writer stalled.")
                }
                try await Task.sleep(nanoseconds: 3_000_000)
            }
            try autoreleasepool {
                var buffer: CVPixelBuffer?
                guard CVPixelBufferPoolCreatePixelBuffer(kCFAllocatorDefault, pool, &buffer) == kCVReturnSuccess,
                      let buffer = buffer else { throw CaptureError("Cannot allocate a video frame.") }
                try fill(buffer, index: i)
                guard adaptor.append(buffer, withPresentationTime: CMTime(value: Int64(i), timescale: fps)) else {
                    throw writer.error ?? CaptureError("Video writer rejected frame \(i).")
                }
            }
        }
        writer.endSession(atSourceTime: CMTime(value: Int64(count), timescale: fps))
        video.markAsFinished()
        await writer.finishWriting()
        guard writer.status == .completed else { throw writer.error ?? CaptureError("Video did not finish.") }
    }

    static func pixels(_ name: String) throws -> Data {
        let path = directory.appendingPathComponent(name)
        guard let source = CGImageSourceCreateWithURL(path as CFURL, nil),
              let image = CGImageSourceCreateImageAtIndex(source, 0, nil),
              image.width == width && image.height == height,
              let bytes = image.dataProvider?.data else {
            throw CaptureError("Invalid comparison frame.")
        }
        return bytes as Data
    }

    static func offsetFrames() throws -> Int64 {
        // Compare decoded pixels. Movie Maker and Image.save_png can use
        // different compression and metadata for identical RGBA frames.
        let markers = [20, 112, 202]
        let reference = try markers.map { try pixels(String(format: "game/frames/frame-%03d.png", $0)) }
        var offsets: [Int64] = []
        for offset in 0...8 {
            let fromMovie = try markers.map { try pixels(String(format: "recording/mix%08d.png", $0 + offset)) }
            if reference == fromMovie { offsets.append(Int64(offset)) }
        }
        guard offsets.count == 1 else {
            throw CaptureError("Could not match the game audio clock to the captured frames.")
        }
        return offsets[0]
    }

    static func mix() async throws {
        let muteVideo = AVURLAsset(url: raw)
        let sound = AVURLAsset(url: directory.appendingPathComponent("recording/mix.wav"))
        let result = AVMutableComposition()
        let offset = try offsetFrames()
        let input = try AVAudioFile(forReading: sound.url)
        guard input.length > 0 && input.length <= 1_000_000,
              let samples = AVAudioPCMBuffer(pcmFormat: input.processingFormat,
                                              frameCapacity: AVAudioFrameCount(input.length))
            else { throw CaptureError("Invalid game audio length.") }
        try input.read(into: samples)
        guard let channel = samples.floatChannelData?[0],
              UnsafeBufferPointer(start: channel, count: Int(samples.frameLength)).contains(where: { abs($0) > 0.001 })
            else { throw CaptureError("Silent game audio.") }
        let length = CMTime(value: Int64(count), timescale: fps)
        guard let image = try await muteVideo.loadTracks(withMediaType: .video).first,
              let score = try await sound.loadTracks(withMediaType: .audio).first,
              let video = result.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid),
              let audio = result.addMutableTrack(withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid)
            else { throw CaptureError("The viewport recording did not include both picture and sound.") }
        try video.insertTimeRange(CMTimeRange(start: .zero, duration: length), of: image, at: .zero)
        let window = CMTimeRange(start: CMTime(value: offset, timescale: fps), duration: length)
        try audio.insertTimeRange(window, of: score, at: .zero)
        guard let session = AVAssetExportSession(asset: result, presetName: AVAssetExportPresetHighestQuality) else {
            throw CaptureError("No compatible video exporter.")
        }
        let params = AVMutableAudioMixInputParameters(track: audio)
        params.setVolumeRamp(fromStartVolume: 1, toEndVolume: 0,
            timeRange: CMTimeRange(start: CMTime(value: Int64(count-5), timescale: fps), end: length))
        let mix = AVMutableAudioMix()
        mix.inputParameters = [params]
        session.audioMix = mix
        session.shouldOptimizeForNetworkUse = true
        session.outputURL = movie
        session.outputFileType = .mp4
        await session.export()
        guard session.status == .completed else {
            throw session.error ?? CaptureError("A/V export did not finish.")
        }
    }

    static func verify() async throws {
        let asset = AVURLAsset(url: movie)
        let tracks = try await asset.load(.tracks)
        let duration = try await asset.load(.duration)
        guard tracks.count == 2, let track = tracks.first(where: { $0.mediaType == .video }),
              tracks.contains(where: { $0.mediaType == .audio }),
              try await track.load(.naturalSize) == size,
              abs(duration.seconds - Double(count) / Double(fps)) < 0.01 else {
            throw CaptureError("Wrong video dimensions, duration or track count.")
        }
        let reader = try AVAssetReader(asset: asset)
        let frames = AVAssetReaderTrackOutput(track: track,
            outputSettings: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA])
        frames.alwaysCopiesSampleData = false
        guard reader.canAdd(frames) else { throw CaptureError("Cannot verify the video track.") }
        reader.add(frames)
        guard reader.startReading() else { throw reader.error ?? CaptureError("Cannot decode the clip.") }
        var n = 0
        while let sample = frames.copyNextSampleBuffer() {
            let seconds = CMSampleBufferGetPresentationTimeStamp(sample).seconds
            guard abs(seconds - Double(n) / Double(fps)) < 0.002,
                  let frame = CMSampleBufferGetImageBuffer(sample),
                  CVPixelBufferGetWidth(frame) == width && CVPixelBufferGetHeight(frame) == height else {
                throw CaptureError("Invalid decoded sample at frame \(n).")
            }
            if n == 202 {
                guard CVPixelBufferLockBaseAddress(frame, .readOnly) == kCVReturnSuccess else {
                    throw CaptureError("Cannot validate the decoded flight frame.")
                }
                defer { CVPixelBufferUnlockBaseAddress(frame, .readOnly) }
                let stride = CVPixelBufferGetBytesPerRow(frame)
                guard let pixels = CVPixelBufferGetBaseAddress(frame)?.assumingMemoryBound(to: UInt8.self),
                      Int(pixels[496 * stride + 170 * 4 + 2]) > Int(pixels[8 * stride + 8 * 4 + 2]) + 75 else {
                    throw CaptureError("The clip lost the upright Orchard bloom marker.")
                }
            }
            n += 1
        }
        guard n == count && reader.status == .completed else {
            throw reader.error ?? CaptureError("The clip is missing gameplay frames.")
        }
        print("ORCHARD_VIDEO_PASS 900x640 frames=265 fps=25 audio_tracks=1")
    }

    static func main() async {
        do {
            try await encode()
            try await mix()
            try await verify()
        } catch {
            FileHandle.standardError.write(Data("Orchard video failed. \(error)\n".utf8))
            exit(1)
        }
    }
}
'''


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def prepare(work):
    game = work / "game"
    for relative, data in capture_inputs().items():
        target = game / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        with target.open("xb") as file:
            file.write(data)
    (work / "recording").mkdir()
    shutil.copyfile(ROOT / "release/lantern-orchard/store-copy/orchard-label-fit.gd", game / "label-fit.gd")
    (game / "frames").mkdir()
    (work / "tmp").mkdir()
    return {
        "HOME": str(work), "TMPDIR": str(work / "tmp") + "/", "PATH": "/usr/bin:/bin",
        "MACOSX_DEPLOYMENT_TARGET": "13.0", "DESAV_LOCALE": "en",
        "XDG_DATA_HOME": str(work / "data"), "XDG_CONFIG_HOME": str(work / "config"),
        "XDG_CACHE_HOME": str(work / "cache"),
    }


def run(work, env, args, marker, seconds=100):
    result = subprocess.run(args, cwd=work, env=env, stdin=subprocess.DEVNULL,
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=seconds)
    output = result.stdout
    if result.returncode or marker not in output or "SCRIPT ERROR:" in output or "ORCHARD_CAPTURE_FAIL" in output:
        raise RuntimeError(output[-5000:] or f"Tool exited with code {result.returncode}")
    for line in output.splitlines():
        if line.startswith(("ORCHARD_CAPTURE_", "ORCHARD_VIDEO_", "M10_LABEL_FIT_", "Godot Engine v")):
            print(line, flush=True)
    return output


def replay(work, env, native):
    stage = "native" if native else "headless"
    args = [GODOT, "--path", work / "game",
            "--log-file", work / f"{stage}.log", "--quit-after", "1000"]
    if native:
        args += ["--resolution", "900x640", "--fixed-fps", "25", "--disable-vsync",
                 "--write-movie", work / "recording/mix.png"]
    else:
        args.append("--headless")
    args += ["--script", "res://tests/visual/orchard_capture.gd", "--", "--embedded-preview"]
    output = run(work, dict(env, DESAV_ORCHARD_CAPTURE="frames" if native else "check"), args,
                 f"ORCHARD_CAPTURE_{stage.upper()}_PASS seed=42 frames=265 fps=25 ticks=1060")
    if "ORCHARD_CAPTURE_LABELS_PASS" not in output or "EMBEDDED_ORCHARD_READY seed=42" not in output:
        raise RuntimeError("The release scene or its labels did not pass preflight.")
    return next(line for line in output.splitlines() if line.startswith("Godot Engine v4.8"))


def execute(work, native):
    env = prepare(work)
    if not GODOT.is_file() or not SWIFTC.is_file():
        raise OSError("Godot 4.8 Standard and macOS Swift command-line tools are required.")
    run(work, env, [GODOT, "--headless", "--path", work / "game", "--log-file", work / "labels.log",
                    "--quit-after", "20", "--script", "res://label-fit.gd"], "M10_LABEL_FIT_PASS")
    replay(work, env, False)
    if any((work / "game/frames").iterdir()):
        raise RuntimeError("Headless checks must not produce screenshots.")
    source = work / "encoder.swift"
    source.write_text(ENCODER, encoding="utf-8")
    encoder = work / "encode"
    run(work, env, [SWIFTC, "-swift-version", "5", "-parse-as-library", "-module-cache-path",
                    work / "modules", source, "-o", encoder], "", seconds=150)
    if not native:
        print("ORCHARD_MEDIA_PREFLIGHT_PASS replay=simulated encoder=compiled capture=none")
        return
    media = work / "media"
    media.mkdir()
    engine = replay(work, env, True)
    frames = work / "game/frames"
    if {p.name for p in frames.iterdir()} != {f"frame-{i:03}.png" for i in range(265)}:
        raise RuntimeError("Expected 265 sequential raw gameplay frames.")
    for name, index in SHOTS.items():
        with (frames / f"frame-{index:03}.png").open("rb") as source_frame, (media / name).open("xb") as target:
            shutil.copyfileobj(source_frame, target)
    if digest(media / "in-flight.png") == digest(media / "won.png"):
        raise RuntimeError("The active and win screenshots must differ.")
    # Align to the pictured state even if the engine took startup frames.
    capture = sorted((work / "recording").glob("mix*.png"))
    if not 265 <= len(capture) <= 289:
        raise RuntimeError("Unexpected number of engine recording frames.")
    run(work, env, [encoder], "ORCHARD_VIDEO_PASS 900x640 frames=265 fps=25 audio_tracks=1")
    info = {
        "title": "Lantern Orchard", "seed": 42, "renderer": engine, "source": "macOS game viewport",
        "width": 900, "height": 640, "frames": 265, "fps": 25, "seconds": 10.6, "audioTracks": 1,
        "screenshotFrameIndices": SHOTS,
        "inputSha256": {name: digest(work / "game" / name) for name in capture_inputs()},
        "sha256": {name: digest(media / name) for name in [*SHOTS, "gameplay.mp4"]},
    }
    with (media / "capture.json").open("x", encoding="utf-8") as manifest:
        json.dump(info, manifest, indent=2)
        manifest.write("\n")
    print(f"ORCHARD_RELEASE_MEDIA_PASS {media}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="Replay headlessly and compile the encoder (default)")
    mode.add_argument("--capture", action="store_true", help="Render the game and write local review media to a new temporary directory")
    args = parser.parse_args()
    try:
        if args.capture:
            work = Path(tempfile.mkdtemp(prefix="desav-orchard-capture-")).resolve()
            print(f"Fresh capture workspace {work}", flush=True)
            execute(work, True)
        else:
            with tempfile.TemporaryDirectory(prefix="desav-orchard-check-") as work:
                execute(Path(work).resolve(), False)
    except (OSError, ValueError, RuntimeError, subprocess.TimeoutExpired) as error:
        parser.exit(1, f"Orchard capture stopped. {error}\n")


if __name__ == "__main__":
    main()
