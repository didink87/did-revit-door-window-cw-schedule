using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using DwcSchedule.Core;
using DwcSchedule.Revit.Collect;
using NUnit.Framework;

namespace DwcSchedule.Revit.Tests;

public class CurtainCollectorTests
{
    static void With(Application app, Action<Document> test)
    {
        var doc = Fixtures.NewProject(app);
        try { test(doc); }
        finally { doc.Close(false); }
    }

    static OpeningInstance Single(Document doc)
    {
        var result = CurtainCollector.Collect(doc);
        Assert.That(result.Skipped, Is.Empty);
        return result.Instances.Single();
    }

    static OpeningInstance Of(Document doc, Wall wall) =>
        CurtainCollector.Collect(doc).Instances.Single(i => i.ElementId == wall.Id.Value);

    static double Width(CwRect r) => r.U1 - r.U0;
    static double Height(CwRect r) => r.V1 - r.V0;
    static XYZ At(Wall wall, double normalized, double heightMm) =>
        ((LocationCurve)wall.Location).Curve.Evaluate(normalized, true) + XYZ.BasisZ * Fixtures.Ft(heightMm);

    static Wall OnCurve(Document doc, Curve curve, WallType? type = null) => Fixtures.InTransaction(doc, () =>
    {
        var wall = Wall.Create(doc, curve, (type ?? Fixtures.WallTypeOfKind(doc, WallKind.Curtain)).Id,
            Fixtures.BaseLevel(doc).Id, Fixtures.Ft(3000), 0, false, false);
        doc.Regenerate();
        return wall;
    });

    /// <summary>Arc of 6 m chord and 1 m rise: radius 5000. Drawn towards +X, so the exterior is +Y.</summary>
    static Arc Bow(double y, double rise = 1000) => Arc.Create(Fixtures.PointMm(0, y), Fixtures.PointMm(6000, y), Fixtures.PointMm(3000, y + rise));

    static void AddGrid(Wall wall, bool horizontal, double normalized, double heightMm) => Fixtures.InTransaction(wall.Document, () =>
    {
        wall.CurtainGrid.AddGridLine(horizontal, At(wall, normalized, heightMm), false);
        wall.Document.Regenerate();
    });

    /// <summary>Wall in the XZ plane with an edited elevation profile.</summary>
    static Wall WithProfile(Document doc, params (double X, double Z)[] points) => Fixtures.InTransaction(doc, () =>
    {
        var curves = points.Select((p, i) =>
        {
            var next = points[(i + 1) % points.Length];
            return (Curve)Line.CreateBound(Fixtures.PointMm(p.X, 0, p.Z), Fixtures.PointMm(next.X, 0, next.Z));
        }).ToList();
        var wall = Wall.Create(doc, curves, Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Id, Fixtures.BaseLevel(doc).Id, false);
        doc.Regenerate();
        return wall;
    });

    /// <summary>Curtain type with 50 x 150 mullions on every interior and border line.</summary>
    static WallType MullionedType(Document doc) => Fixtures.InTransaction(doc, () =>
    {
        var type = (WallType)Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Duplicate("DID Test Mullioned");
        var mullion = new FilteredElementCollector(doc).OfClass(typeof(MullionType)).Cast<MullionType>().First(m => m.Name.Contains("50mm x 150mm"));
        foreach (var parameter in new[]
        {
            BuiltInParameter.AUTO_MULLION_INTERIOR_VERT, BuiltInParameter.AUTO_MULLION_BORDER1_VERT, BuiltInParameter.AUTO_MULLION_BORDER2_VERT,
            BuiltInParameter.AUTO_MULLION_INTERIOR_HORIZ, BuiltInParameter.AUTO_MULLION_BORDER1_HORIZ, BuiltInParameter.AUTO_MULLION_BORDER2_HORIZ
        })
            type.get_Parameter(parameter).Set(mullion.Id);
        return type;
    });

    [Test]
    public void Reads_grid_panels(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 }, rowsMm: new[] { 2200.0 });
        Fixtures.InTransaction(doc, () =>
        {
            wall.get_Parameter(BuiltInParameter.ALL_MODEL_MARK).Set("CW-A");
            wall.WallType.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK).Set("T9");
        });

        var item = Single(doc);

        Assert.That(item.ElementId, Is.EqualTo(wall.Id.Value));
        Assert.That(item.TypeUid, Is.EqualTo(wall.WallType.UniqueId));
        Assert.That(item.Category, Is.EqualTo(ScheduleCategory.CurtainWall));
        Assert.That(item.TypeName, Is.EqualTo(wall.WallType.Name));
        Assert.That(item.Mark, Is.EqualTo("CW-A"));
        Assert.That(item.TypeMark, Is.EqualTo("T9"));
        Assert.That(item.WidthMm, Is.EqualTo(3000).Within(60));
        Assert.That(item.HeightMm, Is.EqualTo(3000).Within(60));
        Assert.That(item.SillMm, Is.EqualTo(0).Within(0.5));
        Assert.That(item.Fields.Keys, Does.Contain("FireRating"));
        var layout = item.Layout!;
        Assert.That(layout.Arc, Is.Null);
        Assert.That(layout.Panels, Has.Count.EqualTo(4));
        Assert.That(layout.Panels.Select(p => p.Outline), Is.All.Null);
        Assert.That(layout.Panels.Select(p => p.Kind), Is.All.EqualTo(CwKind.Panel));
        Assert.That(layout.Panels.Min(p => p.U0), Is.EqualTo(0));
        Assert.That(layout.Panels.Min(p => p.V0), Is.EqualTo(0));
        // Drawn towards +X, the exterior is +Y: the viewer's left is the far end of the wall.
        var left = layout.Panels.Where(p => p.U0 == 0).ToList();
        Assert.That(left.Select(Width), Is.All.EqualTo(2000).Within(1));
        Assert.That(left.Select(p => Math.Round(p.V0)), Is.EquivalentTo(new[] { 0, 2200 }));
    });

    [Test]
    public void Rotated_wall_same_group_key(Application app) => With(app, doc =>
    {
        var type = MullionedType(doc);
        var originals = new[]
        {
            Fixtures.AddWall(doc, type: type, lengthMm: 3000, startMm: new XYZ(0, 0, 0)),
            OnCurve(doc, Bow(20000), type)
        };
        foreach (var wall in originals) AddGrid(wall, false, 0.3, 1500);
        var turn = Line.CreateBound(Fixtures.PointMm(-9000, -9000), Fixtures.PointMm(-9000, -9000, 1000));
        Fixtures.InTransaction(doc, () =>
        {
            foreach (var wall in originals)
            {
                var copy = ElementTransformUtils.CopyElement(doc, wall.Id, Fixtures.PointMm(30000, 0)).Single(id => doc.GetElement(id) is Wall);
                ElementTransformUtils.RotateElement(doc, copy, turn, 37 * Math.PI / 180);
            }
            doc.Regenerate();
        });

        var instances = CurtainCollector.Collect(doc).Instances;
        var items = Grouper.Group(instances, MarkSource.TypeMark).Items;

        Assert.That(instances, Has.Count.EqualTo(4));
        Assert.That(items.Select(i => i.Count), Is.EqualTo(new[] { 2, 2 }));
    });

    [Test]
    public void Flipped_wall_is_mirrored(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 });
        double LeftWidth() => Width(Single(doc).Layout!.Panels.Single(p => p.U0 == 0));
        Assert.That(LeftWidth(), Is.EqualTo(2000).Within(1));

        Fixtures.InTransaction(doc, () => { wall.Flip(); doc.Regenerate(); });

        Assert.That(LeftWidth(), Is.EqualTo(1000).Within(1));
    });

    [Test]
    public void All_panel_kinds_present(Application app) => With(app, doc =>
    {
        var empty = Fixtures.LoadSymbol(doc, Fixtures.EmptyPanelFamily);
        var door = Fixtures.LoadSymbol(doc, Fixtures.CurtainDoorFamily);
        var window = Fixtures.LoadSymbol(doc, Fixtures.CurtainWindowFamily);
        var basic = Fixtures.WallTypeOfKind(doc, WallKind.Basic);
        var wall = Fixtures.AddCurtainWall(doc, 5000, columnsMm: new[] { 1000.0, 2000, 3000, 4000 });
        var ids = wall.CurtainGrid.GetPanelIds().ToList();
        Fixtures.SetPanel(doc, wall, ids[0], empty);
        Fixtures.SetPanel(doc, wall, ids[1], door);
        Fixtures.SetPanel(doc, wall, ids[2], window);
        Fixtures.SetPanel(doc, wall, ids[3], basic);

        var panels = Single(doc).Layout!.Panels;

        Assert.That(panels, Has.Count.EqualTo(5));
        Assert.That(panels.Select(p => p.Kind), Is.EquivalentTo(new[]
            { CwKind.EmptyPanel, CwKind.Door, CwKind.Window, CwKind.WallPanel, CwKind.Panel }));
        Assert.That(panels.Select(Width), Is.All.EqualTo(1000).Within(1));
        Assert.That(panels.Single(p => p.Kind == CwKind.Door).TypeName, Is.EqualTo($"{door.FamilyName}: {door.Name}"));
        Assert.That(panels.Single(p => p.Kind == CwKind.WallPanel).TypeName, Is.EqualTo($"{basic.FamilyName}: {basic.Name}"));
        // The curtain panel door is not also reported by this collector as a wall.
        Assert.That(CurtainCollector.Collect(doc).Instances, Has.Count.EqualTo(1));
    });

    [Test]
    public void Border_mullions_included(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddWall(doc, 3000, type: MullionedType(doc), startMm: XYZ.Zero);
        AddGrid(wall, false, 0.5, 1500);
        AddGrid(wall, true, 0.5, 1500);

        var item = Single(doc);

        var layout = item.Layout!;
        Assert.That(wall.CurtainGrid.GetMullionIds(), Has.Count.EqualTo(12));
        Assert.That(layout.Mullions, Has.Count.EqualTo(12));
        Assert.That(layout.Mullions.Select(m => m.Kind), Is.All.EqualTo(CwKind.Mullion));
        Assert.That(layout.Mullions.Select(m => m.Outline), Is.All.Null);
        Assert.That(layout.Mullions.Select(m => Math.Min(Width(m), Height(m))), Is.All.EqualTo(50).Within(1));
        Assert.That(layout.Mullions.Min(m => m.U0), Is.EqualTo(0));
        Assert.That(layout.Mullions.Min(m => m.V0), Is.EqualTo(0));
        Assert.That(item.WidthMm, Is.EqualTo(3000).Within(60));
        // Panels come from the grid cells: no gap for the mullions.
        var columns = layout.Panels.Select(p => p.U0).Distinct().Order().ToList();
        Assert.That(layout.Panels.Where(p => p.U0 == columns[0]).Select(p => p.U1), Is.All.EqualTo(columns[1]).Within(0.5));
    });

    [Test]
    public void Wall_without_geometry_skipped(Application app) => With(app, doc =>
    {
        using var transaction = new Transaction(doc, "not regenerated");
        transaction.Start();
        Fixtures.SuppressDialogs(transaction);
        // Until the document is regenerated the new wall's cell has no curve loops.
        var wall = Wall.Create(doc, Line.CreateBound(XYZ.Zero, Fixtures.PointMm(3000, 0)),
            Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Id, Fixtures.BaseLevel(doc).Id, Fixtures.Ft(3000), 0, false, false);

        var result = CurtainCollector.Collect(doc);

        Assert.That(result.Instances, Is.Empty);
        Assert.That(result.Skipped.Single().ElementId, Is.EqualTo(wall.Id.Value));
        Assert.That(result.Skipped.Single().Reason, Is.EqualTo(SkipReason.NoGeometry));
        transaction.RollBack();
    });

    [Test]
    public void Curved_wall_is_developed(Application app) => With(app, doc =>
    {
        var curve = Bow(0);
        var wall = OnCurve(doc, curve, MullionedType(doc));
        AddGrid(wall, false, 0.25, 1500);
        AddGrid(wall, true, 0.5, 1500);

        var item = Single(doc);

        var length = Fixtures.Mm(curve.Length);
        var layout = item.Layout!;
        Assert.That(item.WidthMm, Is.EqualTo(length).Within(60));
        Assert.That(layout.Arc!.RadiusMm, Is.EqualTo(5000).Within(1));
        Assert.That(layout.Arc.SweepDegrees, Is.EqualTo(length / 5000 * 180 / Math.PI).Within(0.1));
        Assert.That(layout.Arc.Concave, Is.False);
        Assert.That(layout.Panels, Has.Count.EqualTo(4));
        Assert.That(layout.Panels.Select(p => p.Outline), Is.All.Null);
        Assert.That(layout.Panels.Where(p => p.U0 == layout.Panels.Min(q => q.U0)).Select(Width), Is.All.EqualTo(length * 0.75).Within(1));
        Assert.That(layout.Mullions, Has.Count.EqualTo(wall.CurtainGrid.GetMullionIds().Count));
        Assert.That(layout.Mullions.Select(m => m.Outline), Is.All.Null);
        Assert.That(layout.Mullions.Select(m => Math.Min(Width(m), Height(m))), Is.All.EqualTo(50).Within(2));
    });

    [Test]
    public void Concave_and_convex_are_told_apart(Application app) => With(app, doc =>
    {
        var convex = OnCurve(doc, Bow(0));
        var concave = OnCurve(doc, Bow(20000, -1000));
        Assert.That(Of(doc, convex).Layout!.Arc!.Concave, Is.False);
        Assert.That(Of(doc, concave).Layout!.Arc!.Concave, Is.True);

        Fixtures.InTransaction(doc, () => { convex.Flip(); doc.Regenerate(); });

        Assert.That(Of(doc, convex).Layout!.Arc!.Concave, Is.True);
    });

    [Test]
    public void Elliptical_wall_is_developed_without_arc(Application app) => With(app, doc =>
    {
        var curve = Ellipse.CreateCurve(XYZ.Zero, Fixtures.Ft(4000), Fixtures.Ft(2000), XYZ.BasisX, XYZ.BasisY, 0, Math.PI);
        OnCurve(doc, curve);

        var item = Single(doc);

        Assert.That(item.WidthMm, Is.EqualTo(Fixtures.Mm(curve.Length)).Within(5));
        Assert.That(item.Layout!.Arc, Is.Null);
        Assert.That(item.Layout.Panels.Single().Outline, Is.Null);
    });

    [Test]
    public void Diagonal_grid_gives_polygon_panels(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1500.0 }, rowsMm: new[] { 1500.0 });
        Fixtures.InTransaction(doc, () => { wall.CurtainGrid.Grid1Angle = Math.PI / 6; doc.Regenerate(); });

        var panels = Single(doc).Layout!.Panels;

        Assert.That(panels, Has.Count.EqualTo(4));
        Assert.That(panels.Count(p => p.Outline?.Count == 3), Is.EqualTo(1));
        Assert.That(panels.Count(p => p.Outline?.Count == 4), Is.EqualTo(3));
        foreach (var panel in panels)
        {
            Assert.That(panel.Outline!.Min(p => p.U), Is.EqualTo(panel.U0));
            Assert.That(panel.Outline!.Max(p => p.U), Is.EqualTo(panel.U1));
            Assert.That(panel.Outline!.Min(p => p.V), Is.EqualTo(panel.V0));
            Assert.That(panel.Outline!.Max(p => p.V), Is.EqualTo(panel.V1));
        }
    });

    [Test]
    public void Sloped_profile_gives_polygon_panels(Application app) => With(app, doc =>
    {
        var wall = WithProfile(doc, (0, 0), (3000, 0), (3000, 2000), (0, 3000));
        AddGrid(wall, false, 0.5, 1000);
        AddGrid(wall, true, 0.5, 1000);

        var item = Single(doc);

        var panels = item.Layout!.Panels;
        Assert.That(item.HeightMm, Is.EqualTo(3000).Within(1));
        Assert.That(panels, Has.Count.EqualTo(4));
        Assert.That(panels.Count(p => p.Outline is null), Is.EqualTo(2));
        var top = panels.Where(p => p.Outline is not null).ToList();
        Assert.That(top.Select(p => p.Outline!.Count), Is.All.EqualTo(4));
        // The profile wall is created flipped (exterior -Y): the viewer's left is x = 0, the high side.
        Assert.That(top.Single(p => p.U0 == 0).V1, Is.EqualTo(3000).Within(1));
    });

    [Test]
    public void Split_cell_gives_one_panel_per_piece_and_merged_cells_one(Application app) => With(app, doc =>
    {
        var notched = WithProfile(doc, (0, 0), (1000, 0), (1000, 2000), (2000, 2000), (2000, 0), (3000, 0), (3000, 3000), (0, 3000));
        AddGrid(notched, true, 0.1, 1000);
        var merged = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1500.0 }, rowsMm: new[] { 1500.0 }, startMm: new XYZ(0, 9000, 0));
        Fixtures.InTransaction(doc, () =>
        {
            var line = (CurtainGridLine)doc.GetElement(merged.CurtainGrid.GetUGridLineIds().Single());
            line.RemoveSegment(line.ExistingSegmentCurves.get_Item(0));
            doc.Regenerate();
        });

        var split = Of(doc, notched).Layout!.Panels;
        Assert.That(split, Has.Count.EqualTo(3));
        Assert.That(split.Count(p => p.Outline is null), Is.EqualTo(2));
        Assert.That(split.Single(p => p.Outline is not null).Outline, Has.Count.EqualTo(8));

        var joined = Of(doc, merged).Layout!.Panels;
        Assert.That(joined, Has.Count.EqualTo(3));
        Assert.That(joined.Select(p => p.Outline), Is.All.Null);
        Assert.That(joined.Max(Height), Is.EqualTo(3000).Within(1));
    });

    [Test]
    public void Hole_in_a_cell_is_not_drawn(Application app) => With(app, doc =>
    {
        Fixtures.InTransaction(doc, () =>
        {
            List<Curve> Loop(params (double X, double Z)[] p) => p.Select((a, i) => (Curve)Line.CreateBound(
                Fixtures.PointMm(a.X, 0, a.Z), Fixtures.PointMm(p[(i + 1) % p.Length].X, 0, p[(i + 1) % p.Length].Z))).ToList();
            var curves = Loop((0, 0), (3000, 0), (3000, 3000), (0, 3000))
                .Concat(Loop((1000, 1000), (2000, 1000), (2000, 2000), (1000, 2000))).ToList();
            Wall.Create(doc, curves, Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Id, Fixtures.BaseLevel(doc).Id, false);
            doc.Regenerate();
        });

        // A known limit: CwRect has one polygon, so only the outer boundary of the cell is reported.
        var panel = Single(doc).Layout!.Panels.Single();

        Assert.That(panel.Outline, Is.Null);
        Assert.That(Width(panel), Is.EqualTo(3000).Within(1));
    });

    [Test]
    public void Nested_curtain_wall_and_demolished_are_skipped(Application app) => With(app, doc =>
    {
        var outer = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1500.0 });
        var inner = Fixtures.SetPanel(doc, outer, outer.CurtainGrid.GetPanelIds().First(), Fixtures.WallTypeOfKind(doc, WallKind.Curtain));
        var demolished = Fixtures.AddCurtainWall(doc, startMm: new XYZ(0, 9000, 0));
        Fixtures.InTransaction(doc, () => { demolished.DemolishedPhaseId = doc.Phases.Cast<Phase>().Last().Id; });
        Assert.That(inner, Is.InstanceOf<Wall>());

        var result = CurtainCollector.Collect(doc);

        Assert.That(result.Instances.Single().ElementId, Is.EqualTo(outer.Id.Value));
        Assert.That(result.Instances.Single().Layout!.Panels.Count(p => p.Kind == CwKind.WallPanel), Is.EqualTo(1));
        Assert.That(result.Skipped.Select(s => (s.ElementId, s.Reason)), Is.EquivalentTo(new[]
        {
            (inner.Id.Value, SkipReason.CurtainPanelHosted),
            (demolished.Id.Value, SkipReason.Demolished)
        }));
    });

    [Test]
    public void Collect_does_not_modify_document(Application app)
    {
        var path = Path.Combine(Path.GetTempPath(), $"DID_Test_Curtain_{Guid.NewGuid():N}.rvt");
        try
        {
            With(app, doc =>
            {
                Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1500.0 });
                doc.SaveAs(path);
                Assert.That(doc.IsModified, Is.False);

                Assert.That(CurtainCollector.Collect(doc).Instances, Has.Count.EqualTo(1));

                Assert.That(doc.IsModified, Is.False);
            });
        }
        finally { File.Delete(path); }
    }
}
