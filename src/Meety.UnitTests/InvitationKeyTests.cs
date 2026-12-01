using Meety.Server.Conferences;

namespace Meety.UnitTests;

public sealed class InvitationKeyTests
{
    [Fact]
    public void Create_ReturnsCanonical22CharacterKey()
    {
        string key = InvitationKey.Create();

        Assert.Equal(InvitationKey.TextLength, key.Length);
        Assert.True(InvitationKey.IsCanonical(key));
    }

    [Fact]
    public void Create_ManyKeys_AreUniqueAndCanonical()
    {
        HashSet<string> keys = [];
        for (int i = 0; i < 10_000; i++)
        {
            string key = InvitationKey.Create();
            Assert.True(InvitationKey.IsCanonical(key), key);
            Assert.True(keys.Add(key));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAA")]       // 21
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAA")]     // 23
    [InlineData("AAAAAAAAAAAAAAAAAAAA+A")]      // standard base64 character
    [InlineData("AAAAAAAAAAAAAAAAAAAA/A")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAA=")]      // padding
    [InlineData("AAAAAAAAAAAAAAAAAAAAAB")]      // non-canonical final character
    [InlineData("AAAAAAAAAAAAAAAAAAAA A")]
    [InlineData("ÄAAAAAAAAAAAAAAAAAAAAA")]
    public void IsCanonical_InvalidValue_ReturnsFalse(string? value) => Assert.False(InvitationKey.IsCanonical(value));

    [Theory]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("_-_-_-_-_-_-_-_-_-_-_w")]
    [InlineData("AbCdEfGhIjKlMnOpQrSt_g")]
    public void IsCanonical_CanonicalValue_ReturnsTrue(string value) => Assert.True(InvitationKey.IsCanonical(value));
}
