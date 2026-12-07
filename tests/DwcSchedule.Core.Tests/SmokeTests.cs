namespace DwcSchedule.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void Category_has_three_values() => Assert.Equal(3, Enum.GetValues<ScheduleCategory>().Length);
}
