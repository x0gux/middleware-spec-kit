using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SpecGen.Core;

namespace SpecGen.Runtime;

/// <summary>프레임 해석 결과 — MSG_ID로 식별된 메시지와 필드 값.</summary>
public sealed class DecodedFrame
{
    public required string MessageName { get; init; }
    public required int MessageId { get; init; }
    public required IReadOnlyDictionary<string, object?> Fields { get; init; }
    public required byte[] Raw { get; init; }
}

/// <summary>CHK 불일치 — 실측과 계산값을 함께 전달.</summary>
public sealed class FrameChecksumException : RuntimeTransportException
{
    public int Expected { get; }
    public int Actual { get; }

    public FrameChecksumException(int expected, int actual)
        : base(RuntimeFailureKind.Protocol, $"CHK 불일치 — 프레임 0x{actual:X2}, 계산 0x{expected:X2}")
    {
        Expected = expected;
        Actual = actual;
    }
}

/// <summary>프레임 동기화 손실 — STX/ETX 경계가 스펙과 불일치.</summary>
public sealed class FrameSyncException(string message) : RuntimeTransportException(RuntimeFailureKind.Protocol, message)
{
}

/// <summary>알 수 없는 메시지(미정의 MSG_ID) 수신.</summary>
public sealed class UnknownMessageException : RuntimeTransportException
{
    public int MessageId { get; }

    public UnknownMessageException(int messageId)
        : base(RuntimeFailureKind.Protocol, $"미정의 MSG_ID {messageId} (0x{messageId:X}) — 스펙 binaryProtocol.messages에 추가 필요")
    {
        MessageId = messageId;
    }
}

/// <summary>
/// 스펙 binaryProtocol에서 파생되는 바이너리 프레임 코덱.
/// tools/frame-check.mjs와 동일한 규칙(STX/ETX/LEN/CHK xor·sum·crc16, 엔디언)을 구현하며,
/// 스트림에서 읽은 바이트 조각(스티키패킷)을 pending 버퍼로 재조립한다.
/// </summary>
public sealed class BinaryFrameCodec
{
    private int _stx { get; init; }
    private int _etx { get; init; }
    private int _lengthOffset { get; init; }
    private int _msgIdOffset { get; init; }
    private int _maxFrameSize { get; init; }
    private string _chkAlgorithm { get; init; } = "xor";
    private string _chkRange { get; init; } = "TYPE..DATA";
    private string _endianness { get; init; } = "big";
    private int _chkSize { get; init; } = 1;
    private bool _bigEndian { get; init; } = true;
    private readonly Dictionary<int, BinaryMessageDef> _byId = new();
    private readonly Dictionary<string, BinaryMessageDef> _byName = new(StringComparer.Ordinal);

    private BinaryFrameCodec() { }

    /// <summary>스펙의 binaryProtocol 섹션(ExtensionData)에서 코덱을 만든다.</summary>
    public static BinaryFrameCodec FromSpec(MiddlewareSpec spec)
    {
        if (spec.ExtensionData is null || !spec.ExtensionData.TryGetValue("binaryProtocol", out var element))
            throw new ArgumentException("스펙에 binaryProtocol 섹션이 없습니다.", nameof(spec));
        return FromJson(element);
    }

    public static BinaryFrameCodec FromJson(JsonElement binaryProtocol)
    {
        var framing = binaryProtocol.GetProperty("framing");
        var chkAlgorithm = framing.TryGetProperty("chkAlgorithm", out var ca) ? ca.GetString() ?? "xor" : "xor";
        var endianness = framing.TryGetProperty("endianness", out var en) ? en.GetString() ?? "big" : "big";
        var codec = new BinaryFrameCodec
        {
            _stx = framing.GetProperty("stx").GetInt32(),
            _etx = framing.GetProperty("etx").GetInt32(),
            _lengthOffset = framing.TryGetProperty("lengthOffset", out var lo) ? lo.GetInt32() : 2,
            _msgIdOffset = framing.TryGetProperty("msgIdOffset", out var mo) ? mo.GetInt32() : 4,
            _maxFrameSize = framing.TryGetProperty("maxFrameSize", out var mf) ? mf.GetInt32() : 255,
            _chkAlgorithm = chkAlgorithm,
            _chkRange = framing.TryGetProperty("chkRange", out var cr) ? cr.GetString() ?? "TYPE..DATA" : "TYPE..DATA",
            _endianness = endianness,
            _bigEndian = endianness != "little",
            _chkSize = chkAlgorithm == "crc16" ? 2 : 1,
        };

        foreach (var msg in binaryProtocol.GetProperty("messages").EnumerateArray())
        {
            var def = BinaryMessageDef.FromJson(msg);
            codec._byId[def.Id] = def;
            codec._byName[def.Name] = def;
        }
        return codec;
    }

    public IReadOnlyCollection<string> MessageNames => _byName.Keys.ToArray();

    /// <summary>메시지 정의와 필드 값으로 완전한 프레임(STX~ETX)을 만든다.</summary>
    public byte[] Encode(string messageName, IReadOnlyDictionary<string, object?> fieldValues)
    {
        if (!_byName.TryGetValue(messageName, out var msg))
            throw new UnknownMessageNameException(messageName);

        // TYPE 바이트(옵션)와 필드 영역 배치 — 정의된 offset/length에 기록, 빈 칸은 0
        var fieldEnd = msg.Fields.Length > 0 ? msg.Fields.Max(f => f.Offset + f.Length) : _msgIdOffset + 2;
        var chkSize = _chkAlgorithm == "none" ? 0 : _chkSize;
        var total = msg.LengthMode == "fixed" ? msg.TotalLength : fieldEnd + chkSize + 1;

        var buffer = new byte[total];
        buffer[0] = (byte)_stx;
        if (fieldValues.TryGetValue("type", out var typeValue))
            buffer[1] = Convert.ToByte(value: typeValue, provider: CultureInfo.InvariantCulture);
        buffer[^1] = (byte)_etx;

        // MSG_ID (endianness 적용)
        WriteInt(buffer, _msgIdOffset, 2, msg.Id);

        foreach (var field in msg.Fields)
        {
            if (!fieldValues.TryGetValue(field.Name, out var raw)) continue;
            WriteField(buffer, field, raw);
        }

        // LEN (computed/fixed 공통: 마지막 필드 끝 - dataStart) — fixed 모드에서도 LEN은 참고값으로 채움
        var dataStart = _lengthOffset + 1;
        var lenValue = Math.Max(0, fieldEnd - dataStart);
        if (total > _lengthOffset) buffer[_lengthOffset] = (byte)lenValue;

        if (_chkAlgorithm != "none")
        {
            var checksum = ComputeChecksum(buffer);
            if (_chkSize == 2)
            {
                buffer[^3] = (byte)((checksum >> 8) & 0xFF);
                buffer[^2] = (byte)(checksum & 0xFF);
            }
            else
            {
                buffer[^2] = (byte)(checksum & 0xFF);
            }
        }

        return buffer;
    }

    /// <summary>완전한 프레임 1개를 해석한다. 길이·STX/ETX·CHK를 검증한다.</summary>
    public DecodedFrame Decode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < _msgIdOffset + 2)
            throw new FrameSyncException($"프레임이 너무 짧음 ({frame.Length}바이트)");
        if (frame[0] != _stx)
            throw new FrameSyncException($"STX 불일치 — 첫 바이트 0x{frame[0]:X2}, 스펙 0x{_stx:X2}");
        if (frame[^1] != _etx)
            throw new FrameSyncException("ETX 불일치 — 프레임 경계 손상");

        // CHK 검증
        if (_chkAlgorithm != "none")
        {
            var expected = ComputeChecksum(frame);
            var actual = _chkSize == 2
                ? (frame[^3] << 8) | frame[^2]
                : frame[^2];
            if (expected != actual)
                throw new FrameChecksumException(expected, actual);
        }

        // MSG_ID
        var messageId = (int)ReadInt(frame, _msgIdOffset, 2);
        if (!_byId.TryGetValue(messageId, out var msg))
            throw new UnknownMessageException(messageId);

        var fields = new Dictionary<string, object?>();
        foreach (var field in msg.Fields)
        {
            if (field.Offset + field.Length > frame.Length) continue; // 범위 초과 필드는 생략
            fields[field.Name] = ReadField(frame, field);
        }

        return new DecodedFrame { MessageName = msg.Name, MessageId = messageId, Fields = fields, Raw = frame.ToArray() };
    }

    /// <summary>
    /// 스트림 조각을 pending 버퍼에 적립해 완전한 프레임을 모두 추출한다 (스티키패킷/파편화 대응).
    /// 반환 후 pending에는 미완 프레임 잔여 바이트만 남는다.
    /// </summary>
    public IReadOnlyList<DecodedFrame> DecodeStream(ReadOnlySpan<byte> incoming, ref byte[] pending)
    {
        var merged = new byte[pending.Length + incoming.Length];
        pending.CopyTo(merged, 0);
        incoming.CopyTo(merged.AsSpan(pending.Length));

        var frames = new List<DecodedFrame>();
        var offset = 0;

        while (offset < merged.Length)
        {
            if (merged[offset] != _stx)
            {
                // 동기화 손실 — 다음 STX까지 건너뛴다
                var next = Array.IndexOf(merged, (byte)_stx, offset + 1);
                if (next < 0) break;
                offset = next;
                continue;
            }

            int? total = TryGetFrameLength(merged, offset);
            if (total is null) break; // LEN 도착 전 — 더 읽기

            if (merged.Length - offset < total.Value) break; // 프레임 미완 — 더 읽기

            frames.Add(Decode(merged.AsSpan(offset, total.Value)));
            offset += total.Value;
        }

        pending = merged[offset..];
        return frames;
    }

    /// <summary>offset에서 시작하는 프레임의 총 길이를 계산한다. LEN이 아직 없으면 null.</summary>
    private int? TryGetFrameLength(byte[] buffer, int offset)
    {
        if (buffer.Length < offset + _lengthOffset + 1) return null;

        var lenByte = buffer[offset + _lengthOffset];
        var chkSize = _chkAlgorithm == "none" ? 0 : _chkSize;
        // 프레임 자체 길이: STX~LEN 헤더(1+_lengthOffset) + DATA(lenByte) + CHK + ETX
        var total = _lengthOffset + 1 + lenByte + chkSize + 1;

        // fixed 모드 메시지는 MSG_ID 도착 후 totalLength가 곧 프레임 길이
        if (buffer.Length >= offset + _msgIdOffset + 2)
        {
            var messageId = (int)ReadInt(buffer, offset + _msgIdOffset, 2);
            if (_byId.TryGetValue(messageId, out var msg) && msg.LengthMode == "fixed")
                total = msg.TotalLength;
        }

        if (total > _maxFrameSize) throw new FrameSyncException($"프레임 {total}바이트 > maxFrameSize {_maxFrameSize}");
        return total;
    }

    private int ComputeChecksum(ReadOnlySpan<byte> frame)
    {
        var range = _chkRange.ToUpperInvariant();
        var start = 1;
        var end = frame.Length - 2 - _chkSize; // 마지막 DATA 인덱스
        if (range.StartsWith("STX")) start = 0;
        if (range == "DATA") start = _lengthOffset + 1;
        if (end < start) return 0;

        switch (_chkAlgorithm)
        {
            case "sum":
                var sum = 0;
                for (var i = start; i <= end; i++) sum = (sum + frame[i]) & 0xFF;
                return sum;
            case "crc16":
                return Crc16Ccitt(frame[start..(end + 1)]);
            case "none":
                return 0;
            default: // xor
                var xor = 0;
                for (var i = start; i <= end; i++) xor ^= frame[i];
                return xor;
        }
    }

    /// <summary>CCITT-FALSE (poly 0x1021, init 0xFFFF) — frame-check.mjs와 동일.</summary>
    public static int Crc16Ccitt(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b << 8;
            for (var i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
        }
        return crc;
    }

    private void WriteField(byte[] buffer, BinaryFieldDef field, object? raw)
    {
        switch (field.Type)
        {
            case "u8":
                buffer[field.Offset] = Convert.ToByte(raw, CultureInfo.InvariantCulture);
                break;
            case "u16":
                WriteInt(buffer, field.Offset, 2, Convert.ToInt64(raw, CultureInfo.InvariantCulture));
                break;
            case "u32":
                WriteInt(buffer, field.Offset, 4, Convert.ToInt64(raw, CultureInfo.InvariantCulture));
                break;
            case "ascii":
            {
                var text = raw?.ToString() ?? string.Empty;
                var bytes = new byte[field.Length];
                Encoding.ASCII.GetBytes(text).AsSpan(0, Math.Min(text.Length, field.Length)).CopyTo(bytes);
                bytes.AsSpan().CopyTo(buffer.AsSpan(field.Offset));
                break;
            }
            case "bcd":
            {
                var digits = raw?.ToString() ?? string.Empty;
                var bytes = new byte[field.Length];
                for (var i = 0; i < field.Length && i * 2 + 2 <= digits.Length; i++)
                    bytes[i] = byte.Parse(digits.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                bytes.AsSpan().CopyTo(buffer.AsSpan(field.Offset));
                break;
            }
            case "bytes":
            {
                var bytes = (byte[]?)raw ?? Array.Empty<byte>();
                Array.Copy(bytes, 0, buffer, field.Offset, Math.Min(bytes.Length, field.Length));
                break;
            }
            default:
                throw new ArgumentException($"지원하지 않는 필드 타입 {field.Type}");
        }
    }

    private object? ReadField(ReadOnlySpan<byte> frame, BinaryFieldDef field)
    {
        var slice = frame.Slice(field.Offset, field.Length);
        return field.Type switch
        {
            "u8"    => (long)slice[0],
            "u16"   => ReadInt(slice, 0, 2),
            "u32"   => ReadInt(slice, 0, 4),
            "ascii" => Encoding.ASCII.GetString(slice).TrimEnd('\0'),
            "bcd"   => string.Concat(slice.ToArray().Select(b => b.ToString("X2"))),
            "bytes" => slice.ToArray(),
            _       => slice.ToArray(),
        };
    }

    private long ReadInt(ReadOnlySpan<byte> buffer, int offset, int length)
    {
        var slice = buffer.Slice(offset, length);
        return _bigEndian
            ? length == 2 ? BinaryPrimitives.ReadUInt16BigEndian(slice) : BinaryPrimitives.ReadUInt32BigEndian(slice)
            : length == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(slice) : BinaryPrimitives.ReadUInt32LittleEndian(slice);
    }

    private void WriteInt(byte[] buffer, int offset, int length, long value)
    {
        var span = buffer.AsSpan(offset, length);
        if (_bigEndian)
        {
            if (length == 2) BinaryPrimitives.WriteUInt16BigEndian(span, (ushort)value);
            else BinaryPrimitives.WriteUInt32BigEndian(span, (uint)value);
        }
        else
        {
            if (length == 2) BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)value);
            else BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)value);
        }
    }

    internal sealed class BinaryMessageDef
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string LengthMode { get; init; } = "computed";
        public int TotalLength { get; init; }
        public BinaryFieldDef[] Fields { get; init; } = [];

        public static BinaryMessageDef FromJson(JsonElement msg) => new()
        {
            Id = msg.GetProperty("id").GetInt32(),
            Name = msg.GetProperty("name").GetString() ?? "",
            LengthMode = msg.TryGetProperty("lengthMode", out var lm) ? lm.GetString() ?? "computed" : "computed",
            TotalLength = msg.TryGetProperty("totalLength", out var tl) ? tl.GetInt32() : 0,
            Fields = msg.TryGetProperty("fields", out var fs)
                ? fs.EnumerateArray().Select(BinaryFieldDef.FromJson).ToArray()
                : [],
        };
    }

    internal sealed class BinaryFieldDef
    {
        public string Name { get; init; } = "";
        public int Offset { get; init; }
        public int Length { get; init; }
        public string Type { get; init; } = "u8";

        public static BinaryFieldDef FromJson(JsonElement f) => new()
        {
            Name = f.GetProperty("name").GetString() ?? "",
            Offset = f.GetProperty("offset").GetInt32(),
            Length = f.GetProperty("length").GetInt32(),
            Type = f.TryGetProperty("type", out var t) ? t.GetString() ?? "u8" : "u8",
        };
    }
}

/// <summary>정의되지 않은 메시지 이름으로 인코딩 시도.</summary>
public sealed class UnknownMessageNameException(string name)
    : InvalidOperationException($"정의되지 않은 메시지 이름 '{name}' — 스펙 binaryProtocol.messages 확인")
{
    public string MessageName { get; } = name;
}
