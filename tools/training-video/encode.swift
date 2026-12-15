// Makes the film's MP4 from its frames and its narration, with what this Mac already has (AVFoundation).
//   swift encode.swift <frames-dir> <narration.wav> <out.mp4> [bits-per-second]
import AVFoundation
import AppKit

let args = CommandLine.arguments
guard args.count >= 4 else { print("usage: encode.swift frames narration.wav out.mp4 [bitrate]"); exit(2) }
let framesDir = URL(fileURLWithPath: args[1]), wav = URL(fileURLWithPath: args[2]), out = URL(fileURLWithPath: args[3])
let bitrate = args.count > 4 ? Int(args[4])! : 1_600_000
let fps: Int32 = 30, width = 1920, height = 1080

let frames = try FileManager.default.contentsOfDirectory(at: framesDir, includingPropertiesForKeys: nil).filter { $0.pathExtension == "jpg" }.sorted { $0.lastPathComponent < $1.lastPathComponent }
guard !frames.isEmpty else { print("no frames in \(framesDir.path)"); exit(1) }
try? FileManager.default.removeItem(at: out)

let writer = try AVAssetWriter(outputURL: out, fileType: .mp4)
writer.shouldOptimizeForNetworkUse = true      // the index goes first, so it starts playing before it has all arrived
let video = AVAssetWriterInput(mediaType: .video, outputSettings: [
  AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: width, AVVideoHeightKey: height,
  AVVideoCompressionPropertiesKey: [
    AVVideoAverageBitRateKey: bitrate, AVVideoMaxKeyFrameIntervalKey: 90, AVVideoProfileLevelKey: AVVideoProfileLevelH264HighAutoLevel,
    AVVideoExpectedSourceFrameRateKey: fps, AVVideoAllowFrameReorderingKey: true,
  ],
  AVVideoColorPropertiesKey: [AVVideoColorPrimariesKey: AVVideoColorPrimaries_ITU_R_709_2, AVVideoTransferFunctionKey: AVVideoTransferFunction_ITU_R_709_2, AVVideoYCbCrMatrixKey: AVVideoYCbCrMatrix_ITU_R_709_2],
])
video.expectsMediaDataInRealTime = false
let adaptor = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: video, sourcePixelBufferAttributes: [
  kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA, kCVPixelBufferWidthKey as String: width, kCVPixelBufferHeightKey as String: height,
])
writer.add(video)

// The narration: read as it is, written as AAC.
let sound = AVURLAsset(url: wav)
let reader = try AVAssetReader(asset: sound)
let track = sound.tracks(withMediaType: .audio)[0]
let soundOut = AVAssetReaderTrackOutput(track: track, outputSettings: [AVFormatIDKey: kAudioFormatLinearPCM, AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false, AVLinearPCMIsBigEndianKey: false, AVLinearPCMIsNonInterleaved: false])
reader.add(soundOut)
let audio = AVAssetWriterInput(mediaType: .audio, outputSettings: [AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: 44100, AVNumberOfChannelsKey: 1, AVEncoderBitRateKey: 96_000])
audio.expectsMediaDataInRealTime = false
writer.add(audio)

guard writer.startWriting() else { print("could not start: \(String(describing: writer.error))"); exit(1) }
writer.startSession(atSourceTime: .zero)
reader.startReading()

// The writer asks for sound and for pictures as it wants each, on a queue of its own, so neither waits on the other.
let space = CGColorSpace(name: CGColorSpace.sRGB)!
let both = DispatchGroup()
var next = 0
both.enter()
video.requestMediaDataWhenReady(on: DispatchQueue(label: "pictures")) {
  while video.isReadyForMoreMediaData {
    if next >= frames.count { video.markAsFinished(); both.leave(); return }
    autoreleasepool {
      let url = frames[next]
      guard let src = CGImageSourceCreateWithURL(url as CFURL, nil), let image = CGImageSourceCreateImageAtIndex(src, 0, nil) else { print("unreadable frame \(url.lastPathComponent)"); exit(1) }
      var buffer: CVPixelBuffer?
      CVPixelBufferPoolCreatePixelBuffer(nil, adaptor.pixelBufferPool!, &buffer)
      let pb = buffer!
      CVPixelBufferLockBaseAddress(pb, [])
      let ctx = CGContext(data: CVPixelBufferGetBaseAddress(pb), width: width, height: height, bitsPerComponent: 8, bytesPerRow: CVPixelBufferGetBytesPerRow(pb), space: space,
                          bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)!
      ctx.interpolationQuality = .high
      ctx.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
      CVPixelBufferUnlockBaseAddress(pb, [])
      if !adaptor.append(pb, withPresentationTime: CMTime(value: CMTimeValue(next), timescale: fps)) { print("frame \(next) was refused: \(String(describing: writer.error))"); exit(1) }
    }
    if next % 600 == 0 { print("\(next) of \(frames.count) frames") }
    next += 1
  }
}
both.enter()
audio.requestMediaDataWhenReady(on: DispatchQueue(label: "sound")) {
  while audio.isReadyForMoreMediaData {
    guard let sample = soundOut.copyNextSampleBuffer() else { audio.markAsFinished(); both.leave(); return }
    if !audio.append(sample) { print("the sound was refused: \(String(describing: writer.error))"); exit(1) }
  }
}
both.wait()
writer.endSession(atSourceTime: CMTime(value: CMTimeValue(frames.count), timescale: fps))
let done = DispatchSemaphore(value: 0)
writer.finishWriting { done.signal() }
done.wait()
if writer.status != .completed { print("failed: \(String(describing: writer.error))"); exit(1) }
let size = (try FileManager.default.attributesOfItem(atPath: out.path)[.size] as! NSNumber).doubleValue / 1_048_576
print(String(format: "%@  %d frames  %.1f MB", out.lastPathComponent, frames.count, size))
