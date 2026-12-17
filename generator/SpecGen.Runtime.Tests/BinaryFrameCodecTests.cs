using System.Text.Json;
using SpecGen.Core;
using Xunit;

namespace SpecGen.Runtime.Tests;

/// <summary>BinaryFrameCodec — 스펙 binaryProtocol 기반 인코딩/디코딩/스티키패킷 검증.</summary>
public class BinaryFrameCodecTests
{
    // tools/frame-check.mjs와 동일 벡터 — tutorial 스펙의 samplebot 프레임
    private const string HeartBeatHex = "02 01 08 00 01 01 01 00 00 00 64 6c 03";
    private const string StatusReportHex = "02 02 0c 00 01 02 01 53 42 2d 31 00 00 00 0a 0b 03";

    private static BinaryFrameCodec CodecFromSpec(MiddlewareSpec spec) => BinaryFrameCodec.FromSpec(spec);

    private static MiddlewareSpec TutorialSpec() =>
        SpecService.Load(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "examples", "tutorial.middleware-spec.json"));

    private static byte[] Hex(string hex) =>
        hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => Convert.ToByte(t, 16)).ToArray();

    [Fact]
    public void FromSpec_Parses_Framing_And_Messages()
    {
        var codec = CodecFromSpec(TutorialSpec());
        Assert.Contains("HeartBeat", codec.MessageNames);
        Assert.Contains("StatusReport", codec.MessageNames);
        Assert.Equal(2, codec.MessageNames.Count);
    }

    [Fact]
    public void FromSpec_Throws_WhenBinaryProtocolMissing()
    {
        var spec = new MiddlewareSpec();
        Assert.Throws<ArgumentException>(() => BinaryFrameCodec.FromSpec(spec));
    }

    [Fact]
    public void Encode_HeartBeat_Matches_Captured_Frame_ByteForByte()
    {
        var codec = CodecFromSpec(TutorialSpec());

        var frame = codec.Encode("HeartBeat", new Dictionary<string, object?>
        {
            ["type"] = 1,
            ["seq"] = 1,
            ["timestamp"] = 100,
        });

        Assert.Equal(Hex(HeartBeatHex), frame);
    }

    [Fact]
    public void Encode_StatusReport_FixedMode_Matches_Captured_Frame()
    {
        var codec = CodecFromSpec(TutorialSpec());

        var frame = codec.Encode("StatusReport", new Dictionary<string, object?>
        {
            ["type"] = 2,
            ["state"] = 1,
            ["unitId"] = "SB-1",
            ["cycleCount"] = 10,
        });

        Assert.Equal(Hex(StatusReportHex), frame);
        Assert.Equal(17, frame.Length); // lengthMode=fixed → totalLength 그대로
    }

    [Fact]
    public void Decode_Roundtrips_Encoded_Frame()
    {
        var codec = CodecFromSpec(TutorialSpec());
        var frame = codec.Encode("HeartBeat", new Dictionary<string, object?>
        {
            ["type"] = 1, ["seq"] = 7, ["timestamp"] = 1_700_000_000,
        });

        var decoded = codec.Decode(frame);

        Assert.Equal("HeartBeat", decoded.MessageName);
        Assert.Equal(257, decoded.MessageId);
        Assert.Equal(7L, decoded.Fields["seq"]);
        Assert.Equal(1_700_000_000L, decoded.Fields["timestamp"]);
    }

    [Fact]
    public void Decode_Captures_From_Real_Captures_File()
    {
        var codec = CodecFromSpec(TutorialSpec());
        var capturePath = Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "examples", "captures", "samplebot-tutorial.hex");
        var lines = File.ReadAllLines(capturePath).Where(l => l.Trim().Length > 0).ToArray();

        var heartbeat = codec.Decode(Hex(lines[0]));
        Assert.Equal("HeartBeat", heartbeat.MessageName);
        Assert.Equal(100L, heartbeat.Fields["timestamp"]);

        var status = codec.Decode(Hex(lines[1]));
        Assert.Equal("StatusReport", status.MessageName);
        Assert.Equal("SB-1", status.Fields["unitId"]);
        Assert.Equal(10L, status.Fields["cycleCount"]);
    }

    [Fact]
    public void Decode_Throws_OnChecksumMismatch()
    {
        var codec = CodecFromSpec(TutorialSpec());
        var frame = Hex(HeartBeatHex);
        frame[^2] ^= 0xFF; // CHK 손상

        var ex = Assert.Throws<FrameChecksumException>(() => codec.Decode(frame));
        Assert.NotEqual(ex.Expected, ex.Actual);
    }

    [Fact]
    public void Decode_Throws_OnUnknownMessageId()
    {
        var codec = CodecFromSpec(TutorialSpec());
        var frame = Hex(HeartBeatHex);
        frame[5] = 0x99;                                  // MSG_ID 하위 바이트 → 미정의
        frame[^2] = RecomputeXor(frame);                  // CHK 재계산 — MSG_ID 오류만 유발

        Assert.Throws<UnknownMessageException>(() => codec.Decode(frame));
    }

    private static byte RecomputeXor(byte[] frame)
    {
        var xor = 0;
        for (var i = 1; i <= frame.Length - 3; i++) xor ^= frame[i];
        return (byte)xor;
    }

    [Fact]
    public void DecodeStream_Reassembles_StickyPackets()
    {
        var codec = CodecFromSpec(TutorialSpec());
        var frame = codec.Encode("HeartBeat", new Dictionary<string, object?>
        {
            ["type"] = 1, ["seq"] = 2, ["timestamp"] = 200,
        });

        // 프레임을 5 + 8 바이트로 쪼개 두 번 도착한 상황 재현
        byte[] pending = [];
        var first = codec.DecodeStream(frame.AsSpan(0, 5), ref pending);
        Assert.Empty(first); // 미완

        var second = codec.DecodeStream(frame.AsSpan(5), ref pending);
        Assert.Single(second);
        Assert.Equal(2L, second[0].Fields["seq"]);
        Assert.Empty(pending); // 잔여 바이트 없음
    }

    [Fact]
    public void DecodeStream_Handles_MultipleFrames_InOneSegment()
    {
        var codec = CodecFromSpec(TutorialSpec());
        var f1 = codec.Encode("HeartBeat", new Dictionary<string, object?> { ["type"] = 1, ["seq"] = 1, ["timestamp"] = 1 });
        var f2 = codec.Encode("HeartBeat", new Dictionary<string, object?> { ["type"] = 1, ["seq"] = 2, ["timestamp"] = 2 });
        var sticky = f1.Concat(f2).ToArray();

        byte[] pending = [];
        var frames = codec.DecodeStream(sticky, ref pending);

        Assert.Equal(2, frames.Count);
        Assert.Equal(1L, frames[0].Fields["seq"]);
        Assert.Equal(2L, frames[1].Fields["seq"]);
    }

    [Fact]
    public void Encode_Throws_OnUnknownMessageName()
    {
        var codec = CodecFromSpec(TutorialSpec());
        Assert.Throws<UnknownMessageNameException>(
            () => codec.Encode("NoSuchMessage", new Dictionary<string, object?>()));
    }

    [Fact]
    public void Crc16_Matches_ReferenceVector()
    {
        // CCITT-FALSE 표준 벡터 — frame-check.mjs와 동일
        Assert.Equal(0x29B1, BinaryFrameCodec.Crc16Ccitt("123456789"u8.ToArray()));
    }

    [Fact]
    public void Crc16_Spec_EncodeDecode_Roundtrips()
    {
        // crc16 CHK를 쓰는 스펙으로 교체해도 코덱이 동작해야 한다
        var specJson = """
        {
          "specVersion": "1.0",
          "meta": { "vendorName": "V", "systemName": "S" },
          "channels": {},
          "binaryProtocol": {
            "framing": { "stx": 2, "etx": 3, "chkAlgorithm": "crc16", "chkRange": "STX..DATA",
                         "endianness": "little", "lengthOffset": 2, "msgIdOffset": 4 },
            "messages": [
              { "id": 1, "name": "Ping", "direction": "both", "lengthMode": "computed",
                "fields": [ { "name": "value", "offset": 6, "length": 2, "type": "u16" } ] }
            ]
          }
        }
        """;
        var spec = JsonSerializer.Deserialize<MiddlewareSpec>(specJson)!;
        var codec = BinaryFrameCodec.FromSpec(spec);

        var frame = codec.Encode("Ping", new Dictionary<string, object?> { ["value"] = 513 });

        var decoded = codec.Decode(frame);
        Assert.Equal(513L, decoded.Fields["value"]);
        Assert.Equal(1, decoded.MessageId);
    }
}
