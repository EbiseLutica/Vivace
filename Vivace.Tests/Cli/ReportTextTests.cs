using Vivace.Cli;

namespace Vivace.Tests.Cli;

public class ReportTextTests
{
    [Fact]
    public void ResumeLineShowsTheLastTimeInLocalTimeAndTheGap()
    {
        var recorded = new DateTimeOffset(2026, 6, 12, 0, 30, 0, TimeSpan.Zero);
        var now = recorded.AddHours(3).AddMinutes(12);

        var line = ReportText.ResumeLine(recorded, now, TimeSpan.FromHours(9));

        Assert.Equal("記録から続ける：最後 06-12 09:30、止めていた 3時間12分", line);
    }

    [Fact]
    public void ResumeLineWithNoGapShowsZero()
    {
        var recorded = new DateTimeOffset(2026, 6, 12, 0, 30, 0, TimeSpan.Zero);

        var line = ReportText.ResumeLine(recorded, recorded, TimeSpan.Zero);

        Assert.Equal("記録から続ける：最後 06-12 00:30、止めていた 0時間0分", line);
    }
}
