namespace DwcSchedule.Core.Tests;

public class ViewNamingTests
{
    private static ScheduleItem Item(string family, string type = "T",
        ScheduleCategory category = ScheduleCategory.Door, string code = "D-01") =>
        new("key", category, "uid", code, family, type, 900, 2100, 0, false, 1, [],
            new Dictionary<string, string>(), null, 1, [1], []);

    [Fact]
    public void Name_strips_forbidden_and_dedupes()
    {
        var taken = new HashSet<string>();

        Assert.Equal("DID-D D-01 - ABC - T", ViewNaming.Name(Item("A:B{C}"), taken));
        Assert.Equal("DID-D D-01 - ABC - T (2)", ViewNaming.Name(Item("A:B{C}"), taken));
        Assert.Equal("DID-D D-01 - ABC - T (3)", ViewNaming.Name(Item("A:B{C}"), taken));
        Assert.Equal(3, taken.Count);
    }

    [Fact]
    public void Name_strips_every_forbidden_character()
    {
        var name = ViewNaming.Name(Item("F\\:{}[]|;<>?`~", "T", code: "D?1"), new HashSet<string>());

        Assert.Equal("DID-D D1 - F - T", name);
    }

    [Theory]
    [InlineData(ScheduleCategory.Window, "DID-W X - F - T")]
    [InlineData(ScheduleCategory.CurtainWall, "DID-CW X - F - T")]
    public void Name_prefix_follows_category(ScheduleCategory category, string expected) =>
        Assert.Equal(expected, ViewNaming.Name(Item("F", category: category, code: "X"), new HashSet<string>()));
}
