using Alabed.Application.Services;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Tester extras: time of day round trip (local picked time -> stored UTC -> local display).
public class TimeOfDayExtraTests
{
    [Theory]
    [InlineData("2026-11-29")]   // plain winter day
    [InlineData("2026-07-15")]   // summer
    [InlineData("2026-01-01")]
    public void Every_quarter_hour_round_trips_on_ordinary_days(string day)
    {
        var date = DateOnly.Parse(day);
        for (var m = 0; m < 24 * 60; m += 15)
        {
            var t = TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(m));
            if (TimeZoneInfo.Local.IsInvalidTime(date.ToDateTime(t))) continue;
            DocumentTime.ToLocal(date, DocumentTime.ToUtc(date, t, DateTime.UtcNow)).ShouldBe(t, $"{day} {t}");
        }
    }

    [Theory]
    [InlineData("2026-04-24")]   // Egypt DST start (last Friday of April)
    [InlineData("2026-10-29")]   // Egypt DST end (last Thursday of October)
    public void Round_trip_on_daylight_saving_change_days_when_the_machine_zone_has_them(string day)
    {
        var date = DateOnly.Parse(day);
        var bad = new List<string>();
        for (var m = 0; m < 24 * 60; m += 15)
        {
            var t = TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(m));
            var dt = date.ToDateTime(t);
            if (TimeZoneInfo.Local.IsInvalidTime(dt) || TimeZoneInfo.Local.IsAmbiguousTime(dt)) continue;
            if (DocumentTime.ToLocal(date, DocumentTime.ToUtc(date, t, DateTime.UtcNow)) != t) bad.Add(t.ToString("HH:mm"));
        }
        bad.ShouldBeEmpty($"{day} zone={"Africa/Cairo"}: {string.Join(",", bad)}");
    }

    [Theory]
    [InlineData("2026-11-29T10:20:30Z")]   // winter, Cairo UTC+2
    [InlineData("2026-07-15T21:30:00Z")]   // summer, UTC date differs from Cairo date
    [InlineData("2026-11-29T22:30:00Z")]   // 00:30 next day in Cairo
    public void No_time_picked_means_the_local_wall_clock_now_and_it_shows_back_the_same(string utcNowText)
    {
        var now = DateTime.SpecifyKind(DateTime.Parse(utcNowText, null, System.Globalization.DateTimeStyles.AdjustToUniversal), DateTimeKind.Utc);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"));
        var date = DateOnly.FromDateTime(localNow);   // the document date is the local day
        var shown = DocumentTime.ToLocal(date, DocumentTime.ToUtc(date, null, now));
        shown.ShouldNotBeNull();
        // compare to the minute: the owner sees HH:mm, not seconds
        new TimeOnly(shown!.Value.Hour, shown.Value.Minute).ShouldBe(new TimeOnly(localNow.Hour, localNow.Minute),
            $"zone={"Africa/Cairo"} utcNow={utcNowText}");
        DocumentTime.ToLocal(date, null).ShouldBeNull();
    }
}
