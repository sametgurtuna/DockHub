import XCTest
@testable import DockHubCore

/// Windows karsiligi: tests/CustomDock.Tests/DockEffectsTests.cs (ayni ornek degerleri).
final class DockEffectsTests: XCTestCase {
    func testMagnificationFallsOffTowardsTheNeighbours() {
        XCTAssertEqual(DockMagnification.scale(distance: 0, itemSize: 48, amount: 0.16), 1.16, accuracy: 1e-6)
        let near = DockMagnification.scale(distance: 48, itemSize: 48, amount: 0.16)
        XCTAssertTrue(near > 1 && near < 1.16)
        XCTAssertEqual(DockMagnification.scale(distance: 48 * 1.7, itemSize: 48, amount: 0.16), 1)
        XCTAssertEqual(DockMagnification.scale(distance: 500, itemSize: 48, amount: 0.16), 1)
        XCTAssertEqual(DockMagnification.scale(distance: -20, itemSize: 48, amount: 0.3), DockMagnification.scale(distance: 20, itemSize: 48, amount: 0.3))
        XCTAssertEqual(DockMagnification.scale(distance: 0, itemSize: 48, amount: 0), 1)
    }

    func testMagnificationIsOffWithReducedMotionAndClamped() {
        XCTAssertEqual(DockMagnification.effective(16, reducedMotion: false), 0.16, accuracy: 1e-6)
        XCTAssertEqual(DockMagnification.effective(16, reducedMotion: true), 0)
        XCTAssertEqual(DockMagnification.clamp(80), 40)
        XCTAssertEqual(DockMagnification.clamp(-5), 0)
        XCTAssertEqual(DockMagnification.clamp(.nan), DockMagnification.defaultPercent)
    }

    func testSoundsAreTheSameOnEveryPlatform() {
        let expected: [(DockSound, Int, Int, Int)] = [(.launch, 4851, 3538, -2780), (.add, 6174, 80, -617),
                                                      (.remove, 7056, -2799, -4039), (.open, 1323, -2809, 618)]
        for (sound, count, at100, at1000) in expected {
            let s = DockSoundSynth.samples(sound)
            XCTAssertEqual(s.count, count, "\(sound)")
            XCTAssertEqual(s[0], 0)
            XCTAssertLessThanOrEqual(abs(Int(s[100]) - at100), 1, "\(sound)")
            XCTAssertLessThanOrEqual(abs(Int(s[1000]) - at1000), 1, "\(sound)")
            XCTAssertLessThan(s.map { abs(Int($0)) }.max()!, Int(Int16.max) / 4)
            XCTAssertLessThanOrEqual(abs(Int(s.last!)), 60)
        }
    }

    func testWavHasAValidHeader() {
        let wav = DockSoundSynth.wav(.open)
        XCTAssertEqual(String(decoding: wav[0..<4], as: UTF8.self), "RIFF")
        XCTAssertEqual(String(decoding: wav[8..<12], as: UTF8.self), "WAVE")
        func u32(_ at: Int) -> Int { Int(wav[at]) | Int(wav[at + 1]) << 8 | Int(wav[at + 2]) << 16 | Int(wav[at + 3]) << 24 }
        XCTAssertEqual(u32(4), wav.count - 8)
        XCTAssertEqual(u32(24), 44100)
        XCTAssertEqual(u32(40), 1323 * 2)
        XCTAssertEqual(wav.count, 44 + 1323 * 2)
    }
}
