using Reloaded.Linux.Core.Steam;

namespace Reloaded.Linux.Tests.Steam;

public class VdfBinaryTests
{
    [Fact]
    public void RoundTripsAllValueTypesByteForByte()
    {
        // Arrange
        var map = new VdfMap
        {
            { "shortcuts", new VdfValue.Map(new VdfMap
                {
                    { "0", new VdfValue.Map(new VdfMap
                        {
                            { "appid", new VdfValue.Int(0x8123_4567) },
                            { "AppName", new VdfValue.Str("Sonic Heroes") },
                            { "Ratio", new VdfValue.Float(0x3F80_0000) },
                            { "Big", new VdfValue.U64(0x0102_0304_0506_0708) },
                            { "tags", new VdfValue.Map(new VdfMap()) },
                        }) },
                }) },
        };

        // Act
        var bytes = VdfBinary.Serialize(map);
        var reparsed = VdfBinary.Serialize(VdfBinary.Parse(bytes));

        // Assert
        Assert.Equal(bytes, reparsed);
        Assert.Equal(0x08, bytes[^1]);
    }

    [Theory]
    [InlineData(new byte[] { 0x01, (byte)'a', 0x00, (byte)'b' })]           // unterminated string
    [InlineData(new byte[] { 0x02, (byte)'a', 0x00, 0x01, 0x02 })]           // truncated int
    [InlineData(new byte[] { 0x05, (byte)'a', 0x00, 0x08 })]                 // unknown type
    [InlineData(new byte[] { 0x08, 0x00 })]                                  // trailing bytes
    public void RejectsMalformedData(byte[] data)
    {
        // Act & Assert
        Assert.Throws<FormatException>(() => VdfBinary.Parse(data));
    }
}
