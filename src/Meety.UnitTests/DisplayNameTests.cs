using Meety.Server.Identity;

namespace Meety.UnitTests;

public sealed class DisplayNameTests
{
    [Theory]
    [InlineData("Alice", "Alice")]
    [InlineData("  Bob  ", "Bob")]
    [InlineData("Zoë", "Zoë")]                // decomposed input is stored composed (NFC)
    [InlineData("\U0001F469‍\U0001F4BB Dev", "\U0001F469‍\U0001F4BB Dev")] // emoji ZWJ sequence
    [InlineData("Jean-Luc O'Neil", "Jean-Luc O'Neil")]
    [InlineData("محمد", "محمد")]
    [InlineData("<script>", "<script>")]                // markup is rendered as text, not rejected
    public void TryNormalize_ValidName_ReturnsNormalized(string input, string expected)
    {
        Assert.True(DisplayName.TryNormalize(input, out string normalized, out _));
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void TryNormalize_ExactlyMaxLength_Succeeds() =>
        Assert.True(DisplayName.TryNormalize(new string('a', DisplayName.MaxLength), out _, out _));

    [Fact]
    public void TryNormalize_EmojiCountAsOneCharacterEach() =>
        Assert.True(DisplayName.TryNormalize(string.Concat(Enumerable.Repeat("\U0001F600", DisplayName.MaxLength)), out _, out _));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\u0007b")]          // control character
    [InlineData("line\nbreak")]
    [InlineData("evil‮eman")]    // right-to-left override
    [InlineData("zero​width")]   // zero-width space
    [InlineData("bad\uFFFDchar")]     // replacement character
    [InlineData("private")]     // private use
    public void TryNormalize_InvalidName_FailsWithoutEchoingInput(string? input)
    {
        Assert.False(DisplayName.TryNormalize(input, out string normalized, out string error));
        Assert.Equal(string.Empty, normalized);
        Assert.False(string.IsNullOrEmpty(error));
        if (!string.IsNullOrWhiteSpace(input))
        {
            Assert.DoesNotContain(input, error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TryNormalize_LoneSurrogate_Fails()
    {
        // Built in code: serialized test data would already replace the surrogate.
        string input = "ab" + (char)0xD800 + "cd";

        Assert.False(DisplayName.TryNormalize(input, out _, out _));
    }

    [Fact]
    public void TryNormalize_TooLong_Fails() =>
        Assert.False(DisplayName.TryNormalize(new string('a', DisplayName.MaxLength + 1), out _, out _));
}
