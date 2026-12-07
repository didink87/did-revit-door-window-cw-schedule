namespace DwcSchedule.Core.Tests;

public class GrouperTests
{
    private static long _nextId;

    private static OpeningInstance Door(string typeUid, string typeMark, double w = 900, double h = 2100,
        double sill = 0, IReadOnlyList<string>? rooms = null, string mark = "") =>
        new(Interlocked.Increment(ref _nextId), typeUid, ScheduleCategory.Door, "Family " + typeUid,
            "Type " + typeUid, typeMark, mark, w, h, sill, rooms ?? [], new Dictionary<string, string>(), null);

    private static OpeningInstance Curtain(params CwRect[] panels) =>
        Door("cw", "", 3000, 3000) with
        {
            Category = ScheduleCategory.CurtainWall,
            Layout = new CurtainLayout(panels, [new CwRect(0, 0, 50, 3000, "M1", CwKind.Mullion)])
        };

    private static CwRect Panel(double u0, double u1) => new(u0, 0, u1, 3000, "Glazed", CwKind.Panel);

    private static IReadOnlyList<ScheduleItem> Items(params OpeningInstance[] instances) =>
        Grouper.Group(instances, MarkSource.TypeMark).Items;

    private static string[] Codes(IEnumerable<ScheduleItem> items) => items.Select(i => i.Code).ToArray();

    [Fact]
    public void Mark_source_splits_same_type_by_mark()
    {
        var a = Door("a", "", mark: "D1");
        var b = Door("a", "", mark: "D1");
        var c = Door("a", "", mark: "D2");

        var result = Grouper.Group([c, b, a], MarkSource.Mark);

        Assert.Equal(["D1", "D2"], Codes(result.Items));
        Assert.Equal(2, result.Items[0].Count);
        Assert.Equal([a.ElementId, b.ElementId], result.Items[0].ElementIds);
        Assert.Equal(a.ElementId, result.Items[0].SampleElementId);
        Assert.Equal(["D1"], result.Items[0].Marks);
        Assert.Equal("Door|a|900x2100|M:D1", result.Items[0].GroupKey);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Blank_instance_mark_falls_back_to_type()
    {
        var typed = Door("a", "T1", mark: " ");
        var auto = Door("b", "", mark: "");

        var result = Grouper.Group([typed, auto], MarkSource.Mark);

        Assert.Equal(["T1", "D-01"], Codes(result.Items));
        Assert.Equal("Door|a|900x2100", result.Items[0].GroupKey);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(GroupWarningKind.BlankMark, warning.Kind);
        Assert.Equal([typed.ElementId, auto.ElementId], warning.ElementIds);
    }

    [Fact]
    public void Same_mark_on_different_types_is_conflict()
    {
        var a = Door("a", "", mark: "D1");
        var b = Door("b", "", mark: "D1");

        var result = Grouper.Group([b, a], MarkSource.Mark);

        Assert.Equal(["D1-A", "D1-B"], Codes(result.Items));
        Assert.Equal(["a", "b"], result.Items.Select(i => i.TypeUid));
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(GroupWarningKind.MarkConflict, warning.Kind);
        Assert.Equal("D1", warning.Mark);
        Assert.Equal([a.ElementId, b.ElementId], warning.ElementIds);
    }

    [Fact]
    public void Blank_marks_stay_separate()
    {
        var result = Grouper.Group([Door("b", ""), Door("a", "")], MarkSource.TypeMark);

        Assert.Equal(["D-01", "D-02"], Codes(result.Items));
        Assert.Equal(["a", "b"], result.Items.Select(i => i.TypeUid));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Shared_mark_gets_suffix()
    {
        var result = Grouper.Group([Door("a", "P1"), Door("b", "P1")], MarkSource.TypeMark);

        Assert.Equal(["P1-A", "P1-B"], Codes(result.Items));
        Assert.Equal(GroupWarningKind.MarkConflict, Assert.Single(result.Warnings).Kind);
    }

    [Fact]
    public void Suffix_skips_existing_mark()
    {
        var items = Items(Door("a", "P1"), Door("b", "P1"), Door("c", "P1-A"));

        Assert.Equal(["P1-B", "P1-C", "P1-A"], Codes(items));
    }

    [Fact]
    public void Auto_code_skips_existing_mark()
    {
        var items = Items(Door("a", "D-01"), Door("b", ""));

        Assert.Equal(["D-01", "D-02"], Codes(items));
    }

    [Fact]
    public void Auto_code_prefix_follows_category()
    {
        var items = Items(
            Door("a", "") with { Category = ScheduleCategory.Window },
            Curtain(Panel(0, 3000)),
            Door("a", ""));

        Assert.Equal(["D-01", "W-01", "CW-01"], Codes(items));
    }

    [Fact]
    public void Same_type_two_sizes_two_items()
    {
        var items = Items(Door("a", "D1", w: 1000), Door("a", "D1", w: 900));

        Assert.Equal([900.0, 1000.0], items.Select(i => i.WidthMm));
        Assert.Equal(["D1-A", "D1-B"], Codes(items));
    }

    [Fact]
    public void Sizes_within_rounding_merge()
    {
        var item = Assert.Single(Items(Door("a", "D1", w: 899.9999), Door("a", "D1", w: 900.0001)));

        Assert.Equal(2, item.Count);
        Assert.Equal(900.0, item.WidthMm);
        Assert.Equal("Door|a|900x2100", item.GroupKey);
    }

    [Fact]
    public void Sill_is_mode_and_flagged()
    {
        var item = Assert.Single(Items(
            Door("a", "D1", sill: 1200), Door("a", "D1", sill: 900), Door("a", "D1", sill: 900)));

        Assert.Equal(900.0, item.SillMm);
        Assert.True(item.SillVaries);
    }

    [Fact]
    public void Equal_sill_does_not_vary()
    {
        var item = Assert.Single(Items(Door("a", "D1", sill: 899.9999), Door("a", "D1", sill: 900.0001)));

        Assert.Equal(900.0, item.SillMm);
        Assert.False(item.SillVaries);
    }

    [Fact]
    public void Instance_param_differs_shows_varies()
    {
        OpeningInstance With(string unit, string same, string blank) => Door("a", "D1") with
        {
            Fields = new Dictionary<string, string>
            {
                ["param:Unit"] = unit,
                ["param:Same"] = same,
                ["param:Blank"] = blank
            }
        };
        var partial = With("A", "x", "") with
        {
            Fields = new Dictionary<string, string> { ["param:Same"] = "x", ["param:Partial"] = "p" }
        };

        var item = Assert.Single(Items(With("A", "x", ""), With("B", "x", " "), partial));

        Assert.Equal("Varies", item.Fields["param:Unit"]);
        Assert.Equal("x", item.Fields["param:Same"]);
        Assert.Equal("-", item.Fields["param:Blank"]);
        Assert.Equal("Varies", item.Fields["param:Partial"]);
    }

    [Fact]
    public void Rooms_distinct_exact()
    {
        var item = Assert.Single(Items(
            Door("a", "D1", rooms: ["Room 10"]), Door("a", "D1", rooms: ["Room 1", ""]),
            Door("a", "D1", rooms: ["Room 1"])));

        Assert.Equal(["Room 1", "Room 10"], item.Rooms);
    }

    [Fact]
    public void Curtain_signature_splits_layouts()
    {
        var items = Items(
            Curtain(Panel(0, 1000), Panel(1000, 3000)),
            Curtain(Panel(0, 1100), Panel(1100, 3000)));

        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.Matches(@"^CurtainWall\|cw\|3000x3000\|[0-9a-f]{12}$", i.GroupKey));
    }

    [Fact]
    public void Curtain_signature_tolerates_one_mm_and_order()
    {
        var item = Assert.Single(Items(
            Curtain(Panel(0, 1000), Panel(1000, 3000)),
            Curtain(Panel(0, 1001), Panel(1001, 3000)),
            Curtain(Panel(1000, 3000), Panel(-0.4, 1000)) with { WidthMm = 3001 }));

        Assert.Equal(3, item.Count);
        Assert.Equal(3000.0, item.WidthMm);
    }

    [Fact]
    public void Curtain_signature_includes_type_and_kind()
    {
        var items = Items(
            Curtain(Panel(0, 3000)),
            Curtain(Panel(0, 3000) with { TypeName = "Solid" }),
            Curtain(Panel(0, 3000) with { Kind = CwKind.Door }));

        Assert.Equal(3, items.Count);
    }

    [Fact]
    public void Mirror_flips_u()
    {
        var layout = new CurtainLayout([Panel(0, 1000)], [new CwRect(0, 0, 50, 3000, "M1", CwKind.Mullion)]);

        var mirrored = layout.Mirror(3000);

        Assert.Equal(Panel(2000, 3000), Assert.Single(mirrored.Panels));
        Assert.Equal(2950.0, Assert.Single(mirrored.Mullions).U0);
    }

    [Fact]
    public void Different_outline_splits_group()
    {
        CwRect Shaped(params (double U, double V)[] outline) => Panel(0, 1000) with { Outline = outline };
        var a = Curtain(Shaped((0, 0), (1000, 0), (0, 3000))) with { ElementId = 1 };
        var b = Curtain(Shaped((0, 0), (1000, 0), (1000, 3000))) with { ElementId = 2 };
        // Same shape as a: other start point, within the 5 mm rounding.
        var c = Curtain(Shaped((1001, 0), (0, 3000), (0, 0))) with { ElementId = 3 };

        var items = Grouper.Group([a, b, c], MarkSource.TypeMark).Items;

        Assert.Equal([1, 2], items.Select(i => i.Count).Order());
    }

    [Fact]
    public void Concave_and_convex_arcs_split_group()
    {
        OpeningInstance Curved(long id, bool concave) => Curtain(Panel(0, 1000)) with
        {
            ElementId = id,
            Layout = new CurtainLayout([Panel(0, 1000)], [], new CwArc(5000, 30, concave))
        };

        var items = Grouper.Group([Curved(1, false), Curved(2, true), Curved(3, true)], MarkSource.TypeMark).Items;

        Assert.Equal([1, 2], items.Select(i => i.Count).Order());
    }

    [Fact]
    public void Different_arc_radius_splits_group()
    {
        OpeningInstance Curved(long id, double radius) =>
            Curtain(Panel(0, 1000)) with { ElementId = id, Layout = new CurtainLayout([Panel(0, 1000)], [], new CwArc(radius, 30)) };

        var items = Grouper.Group([Curved(1, 5000), Curved(2, 5001), Curved(3, 6000)], MarkSource.TypeMark).Items;

        Assert.Equal([1, 2], items.Select(i => i.Count).Order());
    }

    /// <summary>Legends already saved in projects are found by these keys; they must never change.</summary>
    [Fact]
    public void GroupKey_unchanged_for_curtain_and_door()
    {
        var curtain = Curtain() with
        {
            ElementId = 2,
            Layout = new CurtainLayout(
                [Panel(0, 1000), Panel(1000, 3000) with { Outline = [(1000, 0), (3000, 0), (1000, 3000)] }],
                [new CwRect(975, 0, 1025, 3000, "M1", CwKind.Mullion)],
                new CwArc(1952, 100, true))
        };
        var door = Door("a", "D1") with { ElementId = 1 };

        var items = Grouper.Group([curtain, door], MarkSource.TypeMark).Items;

        Assert.Equal(["Door|a|900x2100", "CurtainWall|cw|3000x3000|16e11a79555e"], items.Select(i => i.GroupKey));
    }
}
