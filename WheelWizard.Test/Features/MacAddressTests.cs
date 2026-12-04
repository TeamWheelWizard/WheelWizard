using WheelWizard.WiiManagement;

namespace WheelWizard.Test.Features;

public class MacAddressTests
{
    [Theory]
    [InlineData("00:17:ab:5c:0d:9e", new byte[] { 0x00, 0x17, 0xAB, 0x5C, 0x0D, 0x9E })]
    [InlineData(" 02:01:02:03:04:05 ", new byte[] { 0x02, 0x01, 0x02, 0x03, 0x04, 0x05 })]
    [InlineData("0:1:2:3:4:F", new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x0F })]
    public void TryParse_ReadsSixHexParts(string value, byte[] expected)
    {
        Assert.True(MacAddress.TryParse(value, out var bytes));
        Assert.Equal(expected, bytes);
        Assert.True(MacAddress.IsValid(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00:17:ab")]
    [InlineData("00:17:ab:5c:0d:9e:01")]
    [InlineData("zz:17:ab:5c:0d:9e")]
    [InlineData("100:17:ab:5c:0d:9e")]
    [InlineData("00::ab:5c:0d:9e")]
    public void TryParse_RejectsAnythingElse(string? value)
    {
        Assert.False(MacAddress.TryParse(value, out var bytes));
        Assert.Null(bytes);
        Assert.False(MacAddress.IsValid(value));
    }

    [Fact]
    public void ToMiiSystemId_SumsTheFirstThreeBytesAndKeepsTheLastThree()
    {
        Assert.Equal(new byte[] { 0x00, 0x04, 0x05, 0x06 }, MacAddress.ToMiiSystemId([0x80, 0x80, 0x00, 0x04, 0x05, 0x06]));
    }
}
