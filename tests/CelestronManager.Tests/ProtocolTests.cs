using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Mount;

namespace CelestronManager.Tests;

public class ProtocolTests
{
    [Fact]
    public void AuxPacket_KnownEncoding()
    {
        // Hand controller asking the azimuth motor for its version: 3B 03 0D 10 FE E2.
        var bytes = new AuxPacket(AuxDevice.HandControllerPlus, AuxDevice.AzmMotor, AuxCommand.GetVersion, []).Encode();
        Assert.Equal("3B030D10FEE2", Convert.ToHexString(bytes));
    }

    [Fact]
    public void AuxParser_HandlesNoiseSplitsAndBadChecksums()
    {
        var a = new AuxPacket(AuxDevice.App, AuxDevice.AltMotor, AuxCommand.GotoFast, AuxPacket.Int24(0x123456)).Encode();
        var b = new AuxPacket(AuxDevice.AzmMotor, AuxDevice.App, AuxCommand.GetPosition, [1, 2, 3]).Encode();
        var corrupt = (byte[])b.Clone();
        corrupt[^1] ^= 0xFF;

        byte[] stream = [0x00, 0x3B, 0x00, .. a, 0x55, .. corrupt, .. b];
        var parser = new AuxPacketParser();
        var packets = new List<AuxPacket>();
        foreach (byte x in stream) packets.AddRange(parser.Feed([x])); // byte at a time

        Assert.Equal(2, packets.Count);
        Assert.Equal(0x123456, packets[0].DataAsInt());
        Assert.Equal(AuxDevice.AltMotor, packets[0].Destination);
        Assert.Equal([1, 2, 3], packets[1].Data);
    }

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(90.0, 0x400000)]
    [InlineData(-90.0, 0xC00000)]
    [InlineData(359.99999999, 0)]
    public void Aux_DegreesToSteps(double deg, int steps)
    {
        Assert.Equal(steps, AuxMount.DegreesToSteps(deg));
    }

    [Fact]
    public void NexStar_PreciseRaDecRoundTrip()
    {
        var c = new EquatorialCoordinates(18.6156, -16.7161);
        string s = NexStarMount.FormatPreciseRaDec(c);
        Assert.Matches("^[0-9A-F]{8},[0-9A-F]{8}$", s);
        var back = NexStarMount.ParsePreciseRaDec(s + "#");
        Assert.True(back.SeparationTo(c) < 0.5 / 3600);
    }

    [Fact]
    public void NexStar_KnownEncoding()
    {
        // RA 12h = half a turn, Dec -90 = three quarters of a turn.
        Assert.Equal("80000000,C0000000", NexStarMount.FormatPreciseRaDec(new EquatorialCoordinates(12, -90)));
    }
}

public class SerialPortListTests
{
    [Fact]
    public void Windows_ports_are_listed_in_number_order()
    {
        var ports = Core.Mount.SerialTransport.PickPorts(["COM10", "COM3", "COM1"], []).ToList();
        Assert.Equal(["COM1", "COM3", "COM10"], ports);
    }

    [Fact]
    public void Linux_lists_stable_names_and_real_adapters_but_not_32_phantom_ttyS_ports()
    {
        var names = Enumerable.Range(0, 32).Select(i => $"/dev/ttyS{i}").Concat(["/dev/ttyACM0", "/dev/ttyUSB1", "/dev/ttyUSB0", "/dev/ttyAMA0"]);
        var ports = Core.Mount.SerialTransport.PickPorts(names, ["/dev/serial/by-id/usb-Prolific_PL2303-if00-port0"]).ToList();
        Assert.Equal(["/dev/serial/by-id/usb-Prolific_PL2303-if00-port0", "/dev/ttyUSB0", "/dev/ttyUSB1", "/dev/ttyACM0", "/dev/ttyAMA0", "/dev/ttyS0", "/dev/ttyS1"], ports);
    }

    [Fact]
    public void Mac_lists_call_out_devices_only()
    {
        var ports = Core.Mount.SerialTransport.PickPorts(["/dev/tty.usbserial-1420", "/dev/cu.usbserial-1420", "/dev/cu.Bluetooth-Incoming-Port"], []).ToList();
        Assert.Equal(["/dev/cu.usbserial-1420"], ports);
    }
}
