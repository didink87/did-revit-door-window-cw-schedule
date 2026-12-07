using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using DwcSchedule.Core;
using DwcSchedule.Revit.Build;
using DwcSchedule.Revit.Collect;
using NUnit.Framework;

namespace DwcSchedule.Revit.Tests;

public class CurtainPlanReaderTests
{
    const double MullionWidthMm = 80;
    const double MullionDepthMm = 120;

    static void With(Application app, Action<Document> test)
    {
        var doc = Fixtures.NewProject(app);
        try { test(doc); }
        finally { doc.Close(false); }
    }

    /// <summary>6 m chord, 1 m rise (radius 5000), drawn towards +X: convex seen from the exterior (+Y).</summary>
    static Wall ArcWall(Document doc, WallType? type = null) => OnCurve(doc,
        Arc.Create(Fixtures.PointMm(0, 0), Fixtures.PointMm(6000, 0), Fixtures.PointMm(3000, 1000)), type);

    static Wall OnCurve(Document doc, Curve curve, WallType? type = null) => Fixtures.InTransaction(doc, () =>
    {
        var wall = Wall.Create(doc, curve, (type ?? Fixtures.WallTypeOfKind(doc, WallKind.Curtain)).Id,
            Fixtures.BaseLevel(doc).Id, Fixtures.Ft(3000), 0, false, false);
        doc.Regenerate();
        return wall;
    });

    static void Columns(Wall wall, params double[] normalized) => Fixtures.InTransaction(wall.Document, () =>
    {
        var curve = ((LocationCurve)wall.Location).Curve;
        foreach (var at in normalized)
            wall.CurtainGrid.AddGridLine(false, curve.Evaluate(at, true) + XYZ.BasisZ * Fixtures.Ft(1500), false);
        wall.Document.Regenerate();
    });

    /// <summary>Curtain type with its own rectangular mullion on every vertical line.</summary>
    static WallType RectangularMullions(Document doc) => Fixtures.InTransaction(doc, () =>
    {
        var mullion = (MullionType)new FilteredElementCollector(doc).OfClass(typeof(MullionType)).Cast<MullionType>()
            .First(m => m.Name.Contains("50mm x 150mm")).Duplicate("DID Test Rect");
        mullion.get_Parameter(BuiltInParameter.RECT_MULLION_WIDTH1).Set(Fixtures.Ft(MullionWidthMm / 2));
        mullion.get_Parameter(BuiltInParameter.RECT_MULLION_WIDTH2).Set(Fixtures.Ft(MullionWidthMm / 2));
        mullion.get_Parameter(BuiltInParameter.RECT_MULLION_THICK).Set(Fixtures.Ft(MullionDepthMm));
        var type = (WallType)Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Duplicate("DID Test Rect Wall");
        foreach (var parameter in new[]
        {
            BuiltInParameter.AUTO_MULLION_INTERIOR_VERT, BuiltInParameter.AUTO_MULLION_BORDER1_VERT, BuiltInParameter.AUTO_MULLION_BORDER2_VERT
        })
            type.get_Parameter(parameter).Set(mullion.Id);
        return type;
    });

    static OpeningInstance Instance(Wall wall) =>
        CurtainCollector.Collect(wall.Document).Instances.Single(i => i.ElementId == wall.Id.Value);

    static CwPlan Read(Wall wall)
    {
        var plan = CurtainPlanReader.Read(wall, Instance(wall).Layout!);
        Assert.That(plan, Is.Not.Null);
        Assert.That(plan!.Parts.Select(p => p.Outline.Count), Is.All.GreaterThanOrEqualTo(3));
        return plan;
    }

    static ScheduleItem Item(Wall wall) => Grouper.Group(new[] { Instance(wall) }, MarkSource.TypeMark).Items.Single();

    static double CentreX(CwPlanPart p) => (p.Outline.Min(q => q.X) + p.Outline.Max(q => q.X)) / 2;
    static double CentreY(CwPlanPart p) => (p.Outline.Min(q => q.Y) + p.Outline.Max(q => q.Y)) / 2;

    static List<(double Length, double Dx, double Dy)> Sides(CwPlanPart part) => part.Outline.Select((a, i) =>
    {
        var b = part.Outline[(i + 1) % part.Outline.Count];
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = Math.Sqrt(dx * dx + dy * dy);
        return (length, dx / length, dy / length);
    }).ToList();

    /// <summary>Direction of the longest side in degrees, 0 to 180.</summary>
    static double Angle(CwPlanPart part)
    {
        var side = Sides(part).MaxBy(s => s.Length);
        return (Math.Atan2(side.Dy, side.Dx) * 180 / Math.PI + 180) % 180;
    }

    [Test]
    public void Arc_wall_gives_flat_facets_with_thickness(Application app) => With(app, doc =>
    {
        var wall = ArcWall(doc);
        Columns(wall, 0.25, 0.5, 0.75);

        var plan = Read(wall);

        var panels = plan.Parts.Where(p => p.Kind != CwKind.Mullion).OrderBy(CentreX).ToList();
        Assert.That(panels, Has.Count.EqualTo(4));
        Assert.That(plan.RadiusMm, Is.EqualTo(5000).Within(1));
        Assert.That(plan.ChordMm, Is.EqualTo(6000).Within(1));
        for (var i = 1; i < panels.Count; i++)
            Assert.That(Math.Abs(Angle(panels[i]) - Angle(panels[i - 1])), Is.InRange(5, 175));
        // Flat and thick: four corners, two of its sides short.
        Assert.That(panels.Select(p => p.Outline.Count), Is.All.EqualTo(4));
        Assert.That(panels.Select(p => Sides(p).Min(s => s.Length)), Is.All.InRange(1, 200));
        // Y points to the interior: seen from outside a convex wall, the middle is nearer than the ends.
        Assert.That(CentreY(panels[1]), Is.LessThan(CentreY(panels[0])));
        Assert.That(CentreY(panels[2]), Is.LessThan(CentreY(panels[3])));
        Assert.That(panels.Select(p => p.Label), Is.All.Not.Null);
    });

    [Test]
    public void Rectangular_mullions_are_cut(Application app) => With(app, doc =>
    {
        var wall = ArcWall(doc, RectangularMullions(doc));
        Columns(wall, 0.5);

        var mullions = Read(wall).Parts.Where(p => p.Kind == CwKind.Mullion).ToList();

        Assert.That(mullions, Has.Count.EqualTo(3));
        Assert.That(mullions.Select(m => m.Label), Is.All.Null);
        foreach (var mullion in mullions)
        {
            Assert.That(mullion.Outline, Has.Count.EqualTo(4));
            var sides = Sides(mullion).Select(s => s.Length).Order().ToList();
            Assert.That(sides.Take(2), Is.All.EqualTo(MullionWidthMm).Within(2));
            Assert.That(sides.Skip(2), Is.All.EqualTo(MullionDepthMm).Within(2));
        }
    });

    [Test]
    public void Straight_wall_plan_is_flat(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 }, rowsMm: new[] { 2200.0 });

        var plan = Read(wall);

        Assert.That(plan.RadiusMm, Is.Null);
        Assert.That(plan.ChordMm, Is.EqualTo(3000).Within(1));
        Assert.That(plan.Parts, Has.Count.EqualTo(2));
        Assert.That(plan.Parts.Select(CentreY), Is.All.EqualTo(CentreY(plan.Parts[0])).Within(0.5));
        Assert.That(plan.Parts.Select(Angle).Select(a => Math.Min(a, 180 - a)), Is.All.EqualTo(0).Within(0.1));
        Assert.That(plan.Parts.Min(p => p.Outline.Min(q => q.X)), Is.EqualTo(0).Within(60));
        Assert.That(plan.Parts.Max(p => p.Outline.Max(q => q.X)), Is.EqualTo(3000).Within(60));
    });

    [Test]
    public void Door_and_wall_panels_are_cut_and_labelled_once(Application app) => With(app, doc =>
    {
        var empty = Fixtures.LoadSymbol(doc, Fixtures.EmptyPanelFamily);
        var door = Fixtures.LoadSymbol(doc, Fixtures.CurtainDoorFamily);
        var basic = Fixtures.WallTypeOfKind(doc, WallKind.Basic);
        var wall = Fixtures.AddCurtainWall(doc, 4000, columnsMm: new[] { 1000.0, 2000, 3000 });
        var ids = wall.CurtainGrid.GetPanelIds().ToList();
        Fixtures.SetPanel(doc, wall, ids[0], empty);
        Fixtures.SetPanel(doc, wall, ids[1], door);
        Fixtures.SetPanel(doc, wall, ids[2], basic);

        var plan = Read(wall);

        // The empty panel has nothing to cut; every other panel is labelled once.
        var labelled = plan.Parts.Where(p => p.Label is not null).ToList();
        Assert.That(labelled.Select(p => p.Kind), Is.EquivalentTo(new[] { CwKind.Door, CwKind.WallPanel, CwKind.Panel }));
        Assert.That(labelled.Select(p => p.Label), Is.Unique);
    });

    [Test]
    public void Hull_keeps_the_corners_of_a_small_section(Application app)
    {
        // The corners of an 80 x 120 x 3000 mm mullion turned 30 degrees.
        var (cos, sin) = (Math.Cos(Math.PI / 6), Math.Sin(Math.PI / 6));
        var corners = new[] { (0.0, 0.0), (80, 0), (80, 120), (0, 120) }
            .SelectMany(c => new[] { 0.0, 3000 }.Select(z =>
                Fixtures.PointMm(c.Item1 * cos - c.Item2 * sin, c.Item1 * sin + c.Item2 * cos, z)))
            .ToList();

        var hull = CurtainPlanReader.Hull(corners, Fixtures.Ft(1500));

        Assert.That(hull, Has.Count.EqualTo(4));
        Assert.That(hull.Select((p, i) => Fixtures.Mm(p.DistanceTo(hull[(i + 1) % hull.Count]))).Order(),
            Is.EqualTo(new[] { 80.0, 80, 120, 120 }).Within(0.5));
    }

    [Test]
    public void Elliptical_wall_has_no_radius(Application app) => With(app, doc =>
    {
        var wall = OnCurve(doc, Ellipse.CreateCurve(XYZ.Zero, Fixtures.Ft(4000), Fixtures.Ft(2000), XYZ.BasisX, XYZ.BasisY, 0, Math.PI));

        Assert.That(Read(wall).RadiusMm, Is.Null);
    });

    [Test]
    public void Flipped_wall_keeps_P1_left(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 });
        void P1IsLeft()
        {
            var plan = Read(wall);
            Assert.That(plan.Parts.MinBy(CentreX)!.Label, Is.EqualTo("P1"));
            Assert.That(plan.Parts.MaxBy(CentreX)!.Label, Is.EqualTo("P2"));
        }

        P1IsLeft();
        Fixtures.InTransaction(doc, () => { wall.Flip(); doc.Regenerate(); });
        P1IsLeft();
    });

    [Test]
    public void Build_interior_rotates_plan(Application app) => With(app, doc =>
    {
        // Seen from outside the panels are 2000 then 1000 wide; from inside the narrow one is on the left.
        var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 });
        var settings = ScheduleSettings.Default with { FloorPlan = true };
        double Wide(CwPlanPart p) => p.Outline.Max(q => q.X) - p.Outline.Min(q => q.X);

        var outside = ScheduleBuilder.PlanFor(doc, Item(wall), settings with { Interior = false }).Plan!;
        var inside = ScheduleBuilder.PlanFor(doc, Item(wall), settings with { Interior = true }).Plan!;

        Assert.That(Wide(outside.Parts.MinBy(CentreX)!), Is.EqualTo(2000).Within(60));
        var left = inside.Parts.MinBy(CentreX)!;
        Assert.That(Wide(left), Is.EqualTo(1000).Within(60));
        // The label is the one the interior elevation gives that panel.
        Assert.That(left.Label, Is.EqualTo("P1"));
        Assert.That(inside.Parts.MaxBy(CentreX)!.Label, Is.EqualTo("P2"));
        Assert.That(inside.ExteriorUp, Is.True);
    });

    [Test]
    public void Straight_wall_gets_a_plan_only_when_asked(Application app) => With(app, doc =>
    {
        var item = Item(Fixtures.AddCurtainWall(doc));

        Assert.That(ScheduleBuilder.PlanFor(doc, item, ScheduleSettings.Default with { FloorPlan = false }), Is.EqualTo(((CwPlan?)null, false)));
        Assert.That(ScheduleBuilder.PlanFor(doc, item, ScheduleSettings.Default with { FloorPlan = true }).Plan, Is.Not.Null);
    });

    [Test]
    public void Reader_failure_draws_arc_and_warns(Application app) => With(app, doc =>
    {
        // Empty panels and no mullions: there is nothing to cut.
        var empty = Fixtures.LoadSymbol(doc, Fixtures.EmptyPanelFamily);
        var wall = ArcWall(doc);
        foreach (var id in wall.CurtainGrid.GetPanelIds()) Fixtures.SetPanel(doc, wall, id, empty);
        var item = Item(wall);

        var report = ScheduleBuilder.Build(doc, new[] { item }, ScheduleSettings.Default, Fixtures.SeedPath,
            _ => ExistingChoice.Update, _ => true);

        Assert.That(report.Failed, Is.Empty);
        Assert.That(report.Warnings, Is.EqualTo(new[] { (item.Code, "The real plan could not be read; the arc is shown.") }));
        var texts = new FilteredElementCollector(doc, report.LastView!.Id).OfClass(typeof(TextNote)).Cast<TextNote>()
            .Select(t => t.Text.Trim()).ToList();
        Assert.That(texts, Does.Contain("R 5000"));
    });

    [Test]
    public void Reader_failure_on_a_straight_wall_does_not_mention_an_arc(Application app) => With(app, doc =>
    {
        var empty = Fixtures.LoadSymbol(doc, Fixtures.EmptyPanelFamily);
        var wall = Fixtures.AddCurtainWall(doc);
        foreach (var id in wall.CurtainGrid.GetPanelIds()) Fixtures.SetPanel(doc, wall, id, empty);
        var item = Item(wall);

        var report = ScheduleBuilder.Build(doc, new[] { item }, ScheduleSettings.Default with { FloorPlan = true },
            Fixtures.SeedPath, _ => ExistingChoice.Update, _ => true);

        Assert.That(report.Warnings, Is.EqualTo(new[] { (item.Code, "The real plan could not be read; no plan is shown.") }));
    });

    [Test]
    public void Exports_arc_preview(Application app) => With(app, doc =>
    {
        var folder = Path.Combine(Fixtures.RepoRoot, ".superpowers", "sdd", "2026-12-08-assembly-views", "previews");
        Directory.CreateDirectory(folder);
        var wall = ArcWall(doc, RectangularMullions(doc));
        Columns(wall, 0.2, 0.5, 0.75);
        foreach (var interior in new[] { false, true })
        {
            var report = ScheduleBuilder.Build(doc, new[] { Item(wall) }, ScheduleSettings.Default with { Interior = interior },
                Fixtures.SeedPath, _ => ExistingChoice.Update, _ => true);
            Assert.That(report.Failed, Is.Empty);
            Assert.That(report.Warnings, Is.Empty);
            var options = new ImageExportOptions
            {
                FilePath = Path.Combine(folder, interior ? "arc-interior" : "arc-exterior"), ExportRange = ExportRange.SetOfViews,
                HLRandWFViewsFileType = ImageFileType.PNG, ZoomType = ZoomFitType.FitToPage, PixelSize = 1600,
                FitDirection = FitDirectionType.Horizontal,
            };
            options.SetViewsAndSheets(new List<ElementId> { report.LastView!.Id });
            doc.ExportImage(options);
        }
    });
}
