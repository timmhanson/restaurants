// Says what is in a finished film and takes pictures out of it, to look at what people will really see.
//   swift check.swift film.mp4 [out-dir seconds ...]
import AVFoundation
import AppKit

let args = CommandLine.arguments
let asset = AVURLAsset(url: URL(fileURLWithPath: args[1]))
let done = DispatchSemaphore(value: 0)
Task {
  let duration = try await asset.load(.duration)
  print(String(format: "length %.3f s", CMTimeGetSeconds(duration)))
  for track in try await asset.load(.tracks) {
    let size = try await track.load(.naturalSize), rate = try await track.load(.estimatedDataRate), fps = try await track.load(.nominalFrameRate)
    print("\(track.mediaType.rawValue)  \(Int(size.width))x\(Int(size.height))  \(Int(rate / 1000)) kbit/s  \(fps) fps")
  }
  if args.count > 3 {
    let gen = AVAssetImageGenerator(asset: asset)
    gen.requestedTimeToleranceBefore = .zero
    gen.requestedTimeToleranceAfter = .zero
    for t in args[3...].compactMap(Double.init) {
      let image = try await gen.image(at: CMTime(seconds: t, preferredTimescale: 600)).image
      let rep = NSBitmapImageRep(cgImage: image)
      try rep.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: args[2]).appendingPathComponent(String(format: "v%06.2f.png", t)))
    }
  }
  done.signal()
}
done.wait()
