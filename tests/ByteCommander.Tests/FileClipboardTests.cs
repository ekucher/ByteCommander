using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Чиста частина FileClipboard: байти «Preferred DropEffect». Справжній буфер не чіпаємо.</summary>
public sealed class FileClipboardTests
{
    [Fact]
    public void DropEffect_Cut_Is2()
        => Assert.Equal(BitConverter.GetBytes(2), FileClipboard.DropEffect(true));

    [Fact]
    public void DropEffect_Copy_Is5()
        => Assert.Equal(BitConverter.GetBytes(5), FileClipboard.DropEffect(false));

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void IsMove_RoundTripsDropEffect(bool cut, bool expected)
        => Assert.Equal(expected, FileClipboard.IsMove(FileClipboard.DropEffect(cut)));

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public void IsMove_ChecksMoveBit(int effect, bool expected)
        => Assert.Equal(expected, FileClipboard.IsMove(BitConverter.GetBytes(effect)));
}
