using System.Buffers.Binary;
using System.Text;
using CS2Utility.Core.Services.AutoConnect;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class VConsoleProtocolTests
{
    [Fact]
    public void BuildCommand_HasCmndTagAndNullTerminator()
    {
        var packet = VConsoleProtocol.BuildCommand("status");

        Assert.Equal("CMND", Encoding.ASCII.GetString(packet, 0, 4));
        Assert.Equal(0, packet[^1]);
        Assert.Equal("status", Encoding.UTF8.GetString(packet, 12, packet.Length - 13));
    }

    [Fact]
    public void BuildCommand_LengthFieldMatchesTotalPacketSize()
    {
        var packet = VConsoleProtocol.BuildCommand("connect 103.90.1.5:27015");

        var declared = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(8, 2));
        Assert.Equal(packet.Length, declared);
        Assert.Equal(VConsoleProtocol.HeaderSize + "connect 103.90.1.5:27015".Length + 1, packet.Length);
    }

    [Fact]
    public void BuildCommand_EmptyCommand_IsStillWellFormed()
    {
        var packet = VConsoleProtocol.BuildCommand(string.Empty);

        Assert.Equal(VConsoleProtocol.HeaderSize + 1, packet.Length);
        Assert.Equal(packet.Length, BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(8, 2)));
    }

    [Fact]
    public void TryReadHeader_RoundTripsOwnCommandPacket()
    {
        var packet = VConsoleProtocol.BuildCommand("echo hi");

        Assert.True(VConsoleProtocol.TryReadHeader(packet, out var type, out var payloadLength));
        Assert.Equal("CMND", type);
        Assert.Equal(packet.Length - VConsoleProtocol.HeaderSize, payloadLength);
    }

    [Fact]
    public void TryReadHeader_RejectsNonAlphabeticTag()
    {
        var header = new byte[VConsoleProtocol.HeaderSize];
        header[0] = 0x01;
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8, 2), 40);

        Assert.False(VConsoleProtocol.TryReadHeader(header, out _, out _));
    }

    [Fact]
    public void TryReadHeader_RejectsLengthShorterThanHeader()
    {
        var header = Encoding.ASCII.GetBytes("PRNT").Concat(new byte[8]).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8, 2), 4);

        Assert.False(VConsoleProtocol.TryReadHeader(header, out _, out _));
    }

    [Fact]
    public void TryReadHeader_RejectsTruncatedHeader() =>
        Assert.False(VConsoleProtocol.TryReadHeader(new byte[5], out _, out _));

    [Fact]
    public void TryReadPrintText_SkipsMetadataAndStopsAtNull()
    {
        var text = "Server is full.\n"u8.ToArray();
        var payload = new byte[VConsoleProtocol.PrintPrefixSize + text.Length + 8];
        text.CopyTo(payload, VConsoleProtocol.PrintPrefixSize);
        payload[VConsoleProtocol.PrintPrefixSize + text.Length] = 0;
        // Rác sau NUL không được lọt vào kết quả.
        payload[^1] = (byte)'X';

        Assert.True(VConsoleProtocol.TryReadPrintText(payload, out var decoded));
        Assert.Equal("Server is full.\n", decoded);
    }

    [Fact]
    public void TryReadPrintText_PayloadWithoutText_ReturnsFalse() =>
        Assert.False(VConsoleProtocol.TryReadPrintText(new byte[VConsoleProtocol.PrintPrefixSize], out _));
}
