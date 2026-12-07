using System.Globalization;

namespace DwcSchedule.Core.Tests;

public class FieldsTests
{
    private static ScheduleItem Item(ScheduleCategory category = ScheduleCategory.Door,
        IReadOnlyDictionary<string, string>? fields = null, CurtainLayout? layout = null) =>
        new("key", category, "uid", "D-01", "Flush", "900x2100", 900, 2100, 0, false, 3, [],
            fields ?? new Dictionary<string, string>(), layout, 1, [1, 2, 3], []);

    private static CurtainLayout Layout() => new(
        [
            new CwRect(0, 0, 1000, 3000, "Glazed", CwKind.Panel),
            new CwRect(1000, 0, 2000, 3000, "Glazed", CwKind.Panel),
            new CwRect(2000, 0, 3000, 3000, "Door Panel", CwKind.Door),
            new CwRect(0, 3000, 1000, 3500, "", CwKind.EmptyPanel)
        ],
        [
            new CwRect(0, 0, 50, 3000, "50x150", CwKind.Mullion),
            new CwRect(950, 0, 1050, 3000, "50x150", CwKind.Mullion),
            new CwRect(0, 0, 3000, 50, "30x100", CwKind.Mullion)
        ]);

    [Fact]
    public void Dimensions_value() =>
        Assert.Equal("900 x 2100", FieldCatalog.Value(Item(), "Dimensions"));

    [Fact]
    public void Numbers_do_not_depend_on_current_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("id-ID");
            var item = Item() with { WidthMm = 12500, HeightMm = 2100.4, SillMm = -200 };

            Assert.Equal("12500", FieldCatalog.Value(item, "Width"));
            Assert.Equal("2100", FieldCatalog.Value(item, "Height"));
            Assert.Equal("12500 x 2100", FieldCatalog.Value(item, "Dimensions"));
            Assert.Equal("-200", FieldCatalog.Value(item, "SillHeight"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Varying_sill_is_flagged() =>
        Assert.Equal("900 (varies)", FieldCatalog.Value(Item() with { SillMm = 900, SillVaries = true }, "SillHeight"));

    [Fact]
    public void Missing_param_is_dash()
    {
        Assert.Equal("-", FieldCatalog.Value(Item(), "param:Nope"));
        Assert.Equal("-", FieldCatalog.Value(Item(), "Model"));
        Assert.Equal("-", FieldCatalog.Value(Item(), "NotAKey"));
    }

    [Fact]
    public void Blank_value_is_dash()
    {
        var item = Item(fields: new Dictionary<string, string> { ["Model"] = "  ", ["param:Unit"] = "" }) with
        {
            FamilyName = "", TypeName = " "
        };

        foreach (var key in new[] { "Model", "param:Unit", "Family", "Type", "FamilyType", "Location" })
            Assert.Equal("-", FieldCatalog.Value(item, key));
    }

    [Fact]
    public void Stored_fields_are_returned_as_they_are()
    {
        var item = Item(fields: new Dictionary<string, string> { ["FireRating"] = "Varies", ["param:Unit"] = "A" });

        Assert.Equal("Varies", FieldCatalog.Value(item, "FireRating"));
        Assert.Equal("A", FieldCatalog.Value(item, "param:Unit"));
    }

    [Fact]
    public void TypeMark_returns_code()
    {
        var item = Item(fields: new Dictionary<string, string> { ["TypeMark"] = "other" });

        Assert.Equal("D-01", FieldCatalog.Value(item, "TypeMark"));
    }

    [Fact]
    public void Item_derived_values()
    {
        var item = Item() with { Rooms = ["Room 1", "Room 10"] };

        Assert.Equal("Room 1, Room 10", FieldCatalog.Value(item, "Location"));
        Assert.Equal("Flush", FieldCatalog.Value(item, "Family"));
        Assert.Equal("900x2100", FieldCatalog.Value(item, "Type"));
        Assert.Equal("Flush: 900x2100", FieldCatalog.Value(item, "FamilyType"));
        Assert.Equal("3", FieldCatalog.Value(item, "Count"));
        Assert.Equal("0", FieldCatalog.Value(item, "SillHeight"));
    }

    [Fact]
    public void Curtain_panel_and_mullion_values()
    {
        var item = Item(ScheduleCategory.CurtainWall, layout: Layout());

        Assert.Equal("4", FieldCatalog.Value(item, "PanelCount"));
        Assert.Equal("Door Panel, Glazed", FieldCatalog.Value(item, "PanelTypes"));
        Assert.Equal("30x100, 50x150", FieldCatalog.Value(item, "MullionTypes"));
    }

    [Fact]
    public void Panel_fields_only_for_curtain()
    {
        string[] panelKeys = ["PanelCount", "PanelTypes", "MullionTypes"];

        var curtain = FieldCatalog.Keys(ScheduleCategory.CurtainWall, []);
        foreach (var category in new[] { ScheduleCategory.Door, ScheduleCategory.Window })
        {
            var keys = FieldCatalog.Keys(category, []);
            Assert.DoesNotContain(keys, panelKeys.Contains);
            Assert.Equal(curtain.Except(panelKeys), keys);
        }
        Assert.All(panelKeys, k => Assert.Contains(k, curtain));
        foreach (var key in panelKeys)
            Assert.Equal("-", FieldCatalog.Value(Item(layout: Layout()), key));
        Assert.Equal("-", FieldCatalog.Value(Item(ScheduleCategory.CurtainWall), "PanelCount"));
    }

    [Fact]
    public void Keys_list_built_ins_then_sorted_shared_parameters()
    {
        var first = Item(fields: new Dictionary<string, string> { ["param:unit"] = "A", ["Model"] = "M" });
        var second = Item(fields: new Dictionary<string, string> { ["param:Zone"] = "-", ["param:Area"] = "1", ["param:unit"] = "B" });

        Assert.Equal(
            ["Location", "Width", "Height", "Dimensions", "SillHeight", "Model", "Manufacturer", "FireRating",
                "Description", "Cost", "TypeComments", "TypeMark", "Family", "Type", "FamilyType", "Count",
                "param:Area", "param:unit", "param:Zone"],
            FieldCatalog.Keys(ScheduleCategory.Door, [first, second]));
    }

    [Theory]
    [InlineData("Location", "Location")]
    [InlineData("SillHeight", "Sill Height")]
    [InlineData("FireRating", "Fire Rating")]
    [InlineData("TypeComments", "Type Comments")]
    [InlineData("TypeMark", "Type Mark")]
    [InlineData("FamilyType", "Family + Type")]
    [InlineData("PanelCount", "Panel Count")]
    [InlineData("PanelTypes", "Panel Types")]
    [InlineData("MullionTypes", "Mullion Types")]
    [InlineData("param:Unit", "Unit")]
    [InlineData("NotAKey", "NotAKey")]
    public void Default_labels(string key, string label) =>
        Assert.Equal(label, FieldCatalog.DefaultLabel(key));
}
