using Meety.Server.Conferences;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.UnitTests;

/// <summary>Scheduled-meeting links: the fixed format, verification failures, planning rules and states.</summary>
public sealed class ScheduledMeetingsTests
{
    /// <summary>Bytes 0x00..0x1F (test vector secret, also computed independently in Python).</summary>
    private const string VectorSecret = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
    private const string VectorToken = "ARAREhMUFRYXGBkaGxwdHh9rH7AQax-3GGsfxShC0yX24BZTw0ok61rUG25K-7JLqrqHBe3Zx4UcrTS8mA";
    private const string VectorRoom = "s__C4scwcr-ivaA_-TB0ct69PMgQUCioqeI141uo0uN_Q";
    private static readonly DateTimeOffset VectorOpens = DateTimeOffset.Parse("2026-12-14T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-07T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private static ScheduledMeetings Create(string secret = VectorSecret, DateTimeOffset? now = null, int maxDays = 90, int maxHours = 12) =>
        new(Options.Create(new MeetyOptions { Scheduling = new SchedulingOptions { SigningSecret = secret, MaxDaysAhead = maxDays, MaxHours = maxHours } }),
            new FixedTime(now ?? Now));

    private static ScheduledMeeting VectorMeeting() => new(
        [.. Enumerable.Range(0x10, 16).Select(b => (byte)b)], VectorOpens, VectorOpens.AddMinutes(30), VectorOpens.AddMinutes(90));

    [Fact]
    public void Sign_TestVector_IsStable()
    {
        Assert.Equal(VectorToken, Create().Sign(VectorMeeting()));
        Assert.Equal(ScheduledMeetings.TextLength, VectorToken.Length);
    }

    [Fact]
    public void Verify_TestVector_GivesItsContentAndRoom()
    {
        Assert.True(Create().TryVerify(VectorToken, out ScheduledMeeting meeting));
        Assert.Equal(VectorMeeting().MeetingId, meeting.MeetingId);
        Assert.Equal(VectorOpens, meeting.OpensAt);
        Assert.Equal(VectorOpens.AddMinutes(30), meeting.StartsAt);
        Assert.Equal(VectorOpens.AddMinutes(90), meeting.EndsAt);
        Assert.Equal(VectorRoom, meeting.RoomName);
    }

    [Fact]
    public void Verify_EveryChangedCharacter_Fails()
    {
        ScheduledMeetings tokens = Create();
        for (int i = 0; i < VectorToken.Length; i++)
        {
            char replacement = VectorToken[i] == 'B' ? 'C' : 'B';
            string changed = VectorToken[..i] + replacement + VectorToken[(i + 1)..];
            Assert.False(tokens.TryVerify(changed, out _), $"position {i}");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData(VectorToken + "A")]
    [InlineData(VectorToken + "==")]
    [InlineData("kVppDbvqgLLKU7y93I2hMQ")] // an invitation key is not a scheduled link
    public void Verify_WrongShape_Fails(string text) => Assert.False(Create().TryVerify(text, out _));

    [Fact]
    public void Verify_NonCanonicalLastCharacter_Fails()
    {
        // 'B' decodes to the same bytes as 'A' when the unused bits are ignored.
        string sameBytes = VectorToken[..^1] + "B";
        Assert.False(Create().TryVerify(sameBytes, out _));
    }

    [Fact]
    public void Verify_StandardBase64Characters_Fail()
    {
        string standard = VectorToken.Replace('-', '+').Replace('_', '/');
        Assert.NotEqual(VectorToken, standard);
        Assert.False(Create().TryVerify(standard, out _));
    }

    [Fact]
    public void Verify_OtherSecret_Fails()
    {
        string other = Convert.ToBase64String([.. Enumerable.Range(100, 32).Select(b => (byte)b)]);
        Assert.False(Create(other).TryVerify(VectorToken, out _));
    }

    [Fact]
    public void Verify_SchedulingOff_Fails()
    {
        ScheduledMeetings off = Create(string.Empty);
        Assert.False(off.Enabled);
        Assert.False(off.TryVerify(VectorToken, out _));
    }

    [Fact]
    public void Verify_OtherVersionOrOrder_FailsEvenWhenSigned()
    {
        // Signed by Meety's code path but with a broken order: refused on reading.
        ScheduledMeetings tokens = Create();
        ScheduledMeeting reversed = VectorMeeting() with { OpensAt = VectorOpens.AddHours(1) };
        Assert.False(tokens.TryVerify(tokens.Sign(reversed), out _));
        ScheduledMeeting empty = VectorMeeting() with { EndsAt = VectorOpens.AddMinutes(30) };
        Assert.False(tokens.TryVerify(tokens.Sign(empty), out _));
    }

    [Fact]
    public void Plan_SignsAVerifiableLink_WithRandomIds()
    {
        ScheduledMeetings tokens = Create();
        DateTimeOffset start = Now.AddDays(7);

        (string token, ScheduledMeeting meeting) = tokens.Plan(start, start.AddHours(1), null, out SchedulePlanError? error)!.Value;
        (string second, _) = tokens.Plan(start, start.AddHours(1), null, out _)!.Value;

        Assert.Null(error);
        Assert.True(tokens.TryVerify(token, out ScheduledMeeting read));
        Assert.Equal(meeting.MeetingId, read.MeetingId);
        Assert.Equal(start - ScheduledMeetings.DefaultEarlyOpening, read.OpensAt);
        Assert.NotEqual(token, second);
    }

    [Fact]
    public void Plan_RoundsDownToSeconds()
    {
        DateTimeOffset start = Now.AddDays(1).AddMilliseconds(999);
        (_, ScheduledMeeting meeting) = Create().Plan(start, start.AddHours(1), start, out _)!.Value;
        Assert.Equal(0, meeting.StartsAt.Millisecond);
        Assert.Equal(Now.AddDays(1), meeting.StartsAt);
    }

    [Fact]
    public void Plan_OpeningInThePast_MovesToNow()
    {
        DateTimeOffset start = Now.AddHours(2);
        (_, ScheduledMeeting meeting) = Create().Plan(start, start.AddHours(1), Now.AddDays(-3), out _)!.Value;
        Assert.Equal(Now, meeting.OpensAt);
    }

    [Fact]
    public void Plan_StartAlreadyPassed_OpensAtTheStart_NeverAfterIt()
    {
        DateTimeOffset start = Now.AddMinutes(-20);
        (_, ScheduledMeeting meeting) = Create().Plan(start, Now.AddMinutes(40), Now.AddDays(-1), out _)!.Value;

        Assert.Equal(start, meeting.OpensAt);
        Assert.True(meeting.MayStartAt(Now));
    }

    [Fact]
    public void Plan_AnyTimeBefore_OpensNow()
    {
        DateTimeOffset start = Now.AddDays(30);
        (_, ScheduledMeeting meeting) = Create().Plan(start, start.AddHours(1), Now, out _)!.Value;
        Assert.Equal(Now, meeting.OpensAt);
        Assert.Equal(ScheduleStates.Early, meeting.StateAt(Now, running: false));
    }

    [Theory]
    [InlineData(60, 60, null, "endsAt")]          // end equals start
    [InlineData(60, 30, null, "endsAt")]          // end before start
    [InlineData(60, 60 + (13 * 60), null, "endsAt")] // longer than 12 hours
    [InlineData(-120, -60, null, "endsAt")]       // end passed
    [InlineData(91 * 24 * 60, (91 * 24 * 60) + 60, null, "endsAt")] // too far ahead
    [InlineData(60, 120, 90, "opensAt")]          // opening after start
    public void Plan_InvalidTimes_NameTheField(int startMinutes, int endMinutes, int? opensMinutes, string field)
    {
        DateTimeOffset? opens = opensMinutes is { } o ? Now.AddMinutes(o) : null;
        Assert.Null(Create().Plan(Now.AddMinutes(startMinutes), Now.AddMinutes(endMinutes), opens, out SchedulePlanError? error));
        Assert.Equal(field, error!.Field);
    }

    [Fact]
    public void Plan_ExtremeTimes_NameTheField_WithoutThrowing()
    {
        ScheduledMeetings tokens = Create();

        Assert.Null(tokens.Plan(DateTimeOffset.MinValue, DateTimeOffset.MinValue.AddHours(1), null, out SchedulePlanError? earliest));
        Assert.Null(tokens.Plan(DateTimeOffset.MinValue, Now.AddHours(1), null, out SchedulePlanError? longAgo));
        Assert.Null(tokens.Plan(DateTimeOffset.MaxValue.AddHours(-1), DateTimeOffset.MaxValue, null, out SchedulePlanError? latest));

        Assert.Equal("endsAt", earliest!.Field);
        Assert.Equal("endsAt", longAgo!.Field);
        Assert.Equal("endsAt", latest!.Field);
    }

    [Fact]
    public void Plan_EveryResult_IsOrderedAndBounded()
    {
        ScheduledMeetings tokens = Create();
        int[] offsets = [-11 * 60, -60, -1, 0, 1, 60, 24 * 60, 89 * 24 * 60];
        foreach (int startOffset in offsets)
        {
            foreach (int? opensOffset in new int?[] { null, -100000, -1, 0 })
            {
                DateTimeOffset start = Now.AddMinutes(startOffset);
                DateTimeOffset? opens = opensOffset is { } o ? start.AddMinutes(o) : null;
                if (tokens.Plan(start, start.AddMinutes(61), opens, out _) is not { } planned)
                {
                    continue;
                }

                ScheduledMeeting m = planned.Meeting;
                Assert.True(m.OpensAt <= m.StartsAt && m.StartsAt < m.EndsAt);
                Assert.True(m.OpensAt >= Now.AddHours(-12) && m.EndsAt <= Now.AddDays(90));
                Assert.True(tokens.TryVerify(planned.Token, out _));
            }
        }
    }

    [Fact]
    public void States_FollowTheBoundaries_ToTheSecond()
    {
        ScheduledMeeting m = VectorMeeting();
        TimeSpan second = TimeSpan.FromSeconds(1);

        Assert.Equal(ScheduleStates.NotYetOpen, m.StateAt(m.OpensAt - second, running: false));
        Assert.False(m.MayStartAt(m.OpensAt - second));
        Assert.Equal(ScheduleStates.Early, m.StateAt(m.OpensAt, running: false));
        Assert.True(m.MayStartAt(m.OpensAt));
        Assert.Equal(ScheduleStates.Early, m.StateAt(m.StartsAt - second, running: true));
        Assert.Equal(ScheduleStates.Open, m.StateAt(m.StartsAt, running: false));
        Assert.True(m.MayStartAt(m.EndsAt - second));
        Assert.False(m.MayStartAt(m.EndsAt));
        Assert.Equal(ScheduleStates.Overtime, m.StateAt(m.EndsAt, running: true));
        Assert.Equal(ScheduleStates.Ended, m.StateAt(m.EndsAt, running: false));
    }

    [Fact]
    public void RoomName_NeverCollidesWithInvitationKeyRooms()
    {
        Assert.StartsWith("s_", VectorMeeting().RoomName, StringComparison.Ordinal);
        Assert.StartsWith("r_", RoomName.For(InvitationKey.Create()), StringComparison.Ordinal);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
