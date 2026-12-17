using Alabed.Application.Services;
using Xunit;

namespace Alabed.Infrastructure.Tests;

public class ExportTimeFormatTests
{
    [Theory]
    [InlineData(14, 30, "2026-11-29 2:30 م")]
    [InlineData(0, 5, "2026-11-29 12:05 ص")]
    [InlineData(12, 0, "2026-11-29 12:00 م")]
    [InlineData(9, 7, "2026-11-29 9:07 ص")]
    [InlineData(23, 59, "2026-11-29 11:59 م")]
    public void Export_datetime_is_12_hour_latin_digits(int h, int m, string expected)
        => Assert.Equal(expected, ReportExportService.FormatDateTime(new DateTime(2026, 11, 29, h, m, 0)));
}
