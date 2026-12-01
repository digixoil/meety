using Meety.Server.Conferences;

namespace Meety.UnitTests;

public sealed class RoomNameTests
{
    [Fact]
    public void For_SameKey_IsStable() =>
        Assert.Equal(RoomName.For("AAAAAAAAAAAAAAAAAAAAAA"), RoomName.For("AAAAAAAAAAAAAAAAAAAAAA"));

    [Fact]
    public void For_DoesNotContainTheKey()
    {
        string key = InvitationKey.Create();

        string room = RoomName.For(key);

        Assert.StartsWith("r_", room, StringComparison.Ordinal);
        Assert.Equal(45, room.Length);
        Assert.DoesNotContain(key, room, StringComparison.Ordinal);
    }

    [Fact]
    public void For_DifferentKeys_DifferentRooms() =>
        Assert.NotEqual(RoomName.For(InvitationKey.Create()), RoomName.For(InvitationKey.Create()));

    [Fact]
    public void For_KnownVector()
    {
        // Fixed vector: an accidental change would orphan every running conference.
        Assert.Equal("r_ilvbTMFRZBJsbvJmjendJA0pnOY5ekLJWpQRuT0IDtg", RoomName.For("AAAAAAAAAAAAAAAAAAAAAA"));
    }
}
