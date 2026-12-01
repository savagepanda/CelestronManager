namespace CelestronManager.Core.Mount;

/// <summary>Device addresses on the Celestron AUX bus.</summary>
public static class AuxDevice
{
    public const byte Any = 0x00;
    public const byte MainBoard = 0x01;
    public const byte HandController = 0x04;
    public const byte HandControllerPlus = 0x0d;
    public const byte AzmMotor = 0x10;
    public const byte AltMotor = 0x11;
    public const byte App = 0x20;
    public const byte Gps = 0xb0;
    public const byte WiFi = 0xb5;
}

/// <summary>Motor-controller command codes.</summary>
public static class AuxCommand
{
    public const byte GetPosition = 0x01;
    public const byte GotoFast = 0x02;
    public const byte SetPosition = 0x04;
    public const byte SetPosGuideRate = 0x06;
    public const byte SetNegGuideRate = 0x07;
    public const byte SlewDone = 0x13;
    public const byte GotoSlow = 0x17;
    public const byte MovePos = 0x24;
    public const byte MoveNeg = 0x25;
    public const byte GetVersion = 0xfe;
}

/// <summary>
/// One AUX packet: 0x3B, length, source, destination, command, data..., checksum.
/// Length counts source + destination + command + data. The checksum is the two's complement
/// of the byte sum from length through the last data byte.
/// </summary>
public sealed record AuxPacket(byte Source, byte Destination, byte Command, byte[] Data)
{
    public const byte Preamble = 0x3B;

    /// <summary>Motor positions are 24-bit fractions of a full turn.</summary>
    public const int StepsPerRevolution = 1 << 24;

    public byte[] Encode()
    {
        var buf = new byte[Data.Length + 6];
        buf[0] = Preamble;
        buf[1] = (byte)(Data.Length + 3);
        buf[2] = Source;
        buf[3] = Destination;
        buf[4] = Command;
        Data.CopyTo(buf, 5);
        buf[^1] = Checksum(buf.AsSpan(1, buf.Length - 2));
        return buf;
    }

    public static byte Checksum(ReadOnlySpan<byte> lengthThroughData)
    {
        int sum = 0;
        foreach (byte b in lengthThroughData) sum += b;
        return (byte)(-sum & 0xFF);
    }

    public int DataAsInt()
    {
        int v = 0;
        foreach (byte b in Data) v = (v << 8) | b;
        return v;
    }

    public static byte[] Int24(int value) => [(byte)(value >> 16), (byte)(value >> 8), (byte)value];

    public override string ToString() =>
        $"{Source:X2}->{Destination:X2} cmd {Command:X2} [{Convert.ToHexString(Data)}]";
}

/// <summary>Splits a byte stream into AUX packets, skipping noise and bad checksums.</summary>
public sealed class AuxPacketParser
{
    private readonly List<byte> _buffer = [];

    public int BadPackets { get; private set; }

    public IReadOnlyList<AuxPacket> Feed(ReadOnlySpan<byte> data)
    {
        _buffer.AddRange(data);
        var packets = new List<AuxPacket>();
        while (true)
        {
            int start = _buffer.IndexOf(AuxPacket.Preamble);
            if (start < 0) { _buffer.Clear(); break; }
            if (start > 0) _buffer.RemoveRange(0, start);
            if (_buffer.Count < 2) break;

            int len = _buffer[1];
            if (len < 3) { _buffer.RemoveAt(0); BadPackets++; continue; }
            int total = len + 3;
            if (_buffer.Count < total) break;

            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buffer);
            if (AuxPacket.Checksum(span.Slice(1, len + 1)) != span[total - 1])
            {
                // Not a real packet start; resync on the next preamble.
                _buffer.RemoveAt(0);
                BadPackets++;
                continue;
            }
            packets.Add(new AuxPacket(span[2], span[3], span[4], span.Slice(5, len - 3).ToArray()));
            _buffer.RemoveRange(0, total);
        }
        return packets;
    }
}
