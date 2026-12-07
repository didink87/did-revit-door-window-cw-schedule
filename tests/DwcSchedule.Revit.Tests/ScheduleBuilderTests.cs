using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using DwcSchedule.Core;
using DwcSchedule.Revit.Build;
using DwcSchedule.Revit.Collect;
using NUnit.Framework;

namespace DwcSchedule.Revit.Tests;

public class ScheduleBuilderTests
{
    static string CasementFamily => Fixtures.LibraryFile(@"Windows\M_Window-Casement-Single_Left.rfa");

    static void With(Application app, Action<Document> test)
    {
        var doc = Fixtures.NewProject(app);
        try { test(doc); }
        finally { doc.Close(false); }
    }

    static List<ScheduleItem> Items(Document doc) => Grouper.Group(
        OpeningCollector.Collect(doc, ScheduleCategory.Door).Instances
            .Concat(OpeningCollector.Collect(doc, ScheduleCategory.Window).Instances)
            .Concat(CurtainCollector.Collect(doc).Instances),
        MarkSource.TypeMark).Items.ToList();

    static BuildReport Build(Document doc, IReadOnlyList<ScheduleItem> items, ScheduleSettings? settings = null,
        ExistingChoice choice = ExistingChoice.Update, Func<int, bool>? shouldContinue = null) =>
        ScheduleBuilder.Build(doc, items, settings ?? ScheduleSettings.Default, Fixtures.SeedPath, _ => choice, shouldContinue ?? (_ => true));

    static void Succeeded(BuildReport report) =>
        Assert.That(report.Failed, Is.Empty, string.Join(" | ", report.Failed.Select(f => $"{f.Code}: {f.Error}")));

    /// <summary>One door, one casement window and one curtain wall.</summary>
    static void AddThree(Document doc)
    {
        Fixtures.AddDoor(doc);
        Fixtures.AddWindow(doc, Fixtures.LoadSymbol(doc, CasementFamily), sillMm: 1200);
        Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 }, rowsMm: new[] { 2200.0 });
    }

    static List<Element> InView(View view) => new FilteredElementCollector(view.Document, view.Id)
        .Where(e => e is TextNote or Dimension or CurveElement
                    || e.Category?.BuiltInCategory == BuiltInCategory.OST_LegendComponents)
        .ToList();

    static string Snapshot(View view) => string.Join(",", InView(view).Select(e => e.UniqueId).Order());

    static (double MinX, double MinY, double MaxX, double MaxY) Drawn(Element component, View view)
    {
        static IEnumerable<XYZ> Points(GeometryElement geometry) => geometry.SelectMany(item => item switch
        {
            GeometryInstance instance => Points(instance.GetInstanceGeometry()),
            Solid solid => solid.Edges.Cast<Edge>().SelectMany(e => e.Tessellate()),
            Curve { IsBound: true } curve => curve.Tessellate(),
            Mesh mesh => mesh.Vertices,
            _ => Enumerable.Empty<XYZ>()
        });
        var points = Points(component.get_Geometry(new Options { View = view })).ToList();
        return (Fixtures.Mm(points.Min(p => p.X)), Fixtures.Mm(points.Min(p => p.Y)),
            Fixtures.Mm(points.Max(p => p.X)), Fixtures.Mm(points.Max(p => p.Y)));
    }

    static int Direction(Element component) => component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW).AsInteger();

    [Test]
    public void Import_leaves_only_seed_views(Application app) => With(app, doc =>
    {
        HashSet<ElementId> All() => new FilteredElementCollector(doc)
            .WherePasses(new LogicalOrFilter(new ElementIsElementTypeFilter(false), new ElementIsElementTypeFilter(true)))
            .ToElementIds().ToHashSet();
        var before = All();

        var seed = SeedProvider.Import(doc, Fixtures.SeedPath);

        var added = All().Where(id => !before.Contains(id)).Select(doc.GetElement).ToList();
        Assert.That(added.Where(e => e is Family or ElementType or PropertySetElement), Is.Empty);
        Assert.That(added.OfType<View>().Select(v => v.Id), Is.EquivalentTo(new[] { seed.Elevation.Id, seed.ElevationPlan.Id }));
        Assert.That(Fixtures.LegendComponents(seed.Elevation).Select(Direction), Is.EqualTo(new[] { -7 }));
        Assert.That(Fixtures.LegendComponents(seed.ElevationPlan).Select(Direction), Is.EquivalentTo(new[] { -7, -8 }));

        SeedProvider.Remove(doc, seed);
        Assert.That(Fixtures.Legends(doc), Is.Empty);
    });

    [Test]
    public void Creates_one_legend_per_item(Application app) => With(app, doc =>
    {
        AddThree(doc);
        var items = Items(doc);
        var settings = ScheduleSettings.Default with { Scale = 25 };

        var report = Build(doc, items, settings);

        Succeeded(report);
        Assert.That((report.Created, report.Updated, report.Kept, report.Cancelled), Is.EqualTo((3, 0, 0, false)));
        Assert.That(report.Warnings, Is.Empty, string.Join(" | ", report.Warnings.Select(w => w.Message)));
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var legends = Fixtures.Legends(doc);
        Assert.That(legends.Select(v => v.Name), Is.EquivalentTo(items.Select(i => ViewNaming.Name(i, taken))));
        Assert.That(legends.Select(v => v.Scale), Is.All.EqualTo(25));
        foreach (var view in legends)
        {
            Assert.That(InView(view).OfType<Dimension>().Count(), Is.GreaterThanOrEqualTo(2), view.Name);
            Assert.That(InView(view).OfType<TextNote>(), Is.Not.Empty, view.Name);
            Assert.That(LegendIdentity.Owned(view), Is.EquivalentTo(InView(view).Select(e => e.Id)), view.Name);
        }
        Assert.That(legends.Select(v => v.Id), Does.Contain(report.LastView!.Id));
    });

    [Test]
    public void Legend_component_points_to_type(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc);
        var items = Items(doc);

        Succeeded(Build(doc, items, ScheduleSettings.Default with { FloorPlan = true }));

        var view = LegendIdentity.Find(doc, items[0].GroupKey)!;
        var components = Fixtures.LegendComponents(view);
        Assert.That(components.Select(Direction), Is.EquivalentTo(new[] { -6, -8 }));
        Assert.That(components.Select(c => c.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).AsElementId()),
            Is.All.EqualTo(door.Symbol.Id));
        var plan = components.Single(c => Direction(c) == -8);
        Assert.That(Fixtures.Mm(plan.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_LENGTH).AsDouble()),
            Is.EqualTo(items[0].WidthMm + 1000).Within(1));
        var elevation = Drawn(components.Single(c => Direction(c) == -6), view);
        Assert.That((elevation.MinX + elevation.MaxX) / 2, Is.EqualTo(0).Within(2));
        Assert.That(Drawn(plan, view).MaxY, Is.LessThan(-700), "below the width dimension");
    });

    [Test]
    public void Exterior_setting_uses_front_view(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);

        Succeeded(Build(doc, items, ScheduleSettings.Default with { Interior = false }));

        Assert.That(Fixtures.LegendComponents(LegendIdentity.Find(doc, items[0].GroupKey)!).Select(Direction),
            Is.EqualTo(new[] { -7 }));
    });

    [Test]
    public void Door_base_on_floor(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc);
        var items = Items(doc);

        Succeeded(Build(doc, items));

        var view = LegendIdentity.Find(doc, items[0].GroupKey)!;
        var familyBottom = Fixtures.Mm(door.Symbol.get_BoundingBox(null).Min.Z);
        Assert.That(Drawn(Fixtures.LegendComponents(view).Single(), view).MinY, Is.EqualTo(familyBottom).Within(2));
    });

    [Test]
    public void Window_base_on_sill(Application app) => With(app, doc =>
    {
        var window = Fixtures.AddWindow(doc, Fixtures.LoadSymbol(doc, CasementFamily), sillMm: 1200);
        var items = Items(doc);

        var report = Build(doc, items);

        Succeeded(report);
        Assert.That(report.Warnings, Is.Empty);
        var view = LegendIdentity.Find(doc, items[0].GroupKey)!;
        // The casement family has its opening bottom at 900 (spike S4); the legend puts it at the sill.
        var belowOpening = Fixtures.Mm(window.Symbol.get_BoundingBox(null).Min.Z) - 900;
        Assert.That(Drawn(Fixtures.LegendComponents(view).Single(), view).MinY, Is.EqualTo(1200 + belowOpening).Within(2));
    });

    [Test]
    public void Instance_sized_window_drawn_schematic(Application app) => With(app, doc =>
    {
        var window = Fixtures.AddWindow(doc);
        Fixtures.InTransaction(doc, () => { window.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM).Set(Fixtures.Ft(1750)); });
        var items = Items(doc);

        var report = Build(doc, items, ScheduleSettings.Default with { FloorPlan = true });

        Succeeded(report);
        Assert.That(report.Warnings.Select(w => w.Code), Is.EqualTo(new[] { items[0].Code }));
        var view = LegendIdentity.Find(doc, items[0].GroupKey)!;
        Assert.That(Fixtures.LegendComponents(view), Is.Empty);
        var widths = InView(view).OfType<CurveElement>().Select(c => Fixtures.Mm(c.GeometryCurve.Length));
        Assert.That(widths, Has.Some.EqualTo(1750).Within(1));
    });

    [Test]
    public void Arched_door_keeps_its_component(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc, Fixtures.ArchedDoor(doc));
        var items = Items(doc);
        var item = items.Single();
        // The shape is beyond the parameters by more than casings could explain.
        var solid = door.get_BoundingBox(null);
        Assert.That(Fixtures.Mm(solid.Max.X - solid.Min.X), Is.GreaterThan(item.WidthMm + 160));
        Assert.That(Fixtures.Mm(solid.Max.Z - solid.Min.Z), Is.GreaterThan(item.HeightMm + 160));

        var report = Build(doc, items, ScheduleSettings.Default with { FloorPlan = true });

        Succeeded(report);
        Assert.That(report.Warnings, Is.Empty, string.Join(" | ", report.Warnings.Select(w => w.Message)));
        var view = LegendIdentity.Find(doc, item.GroupKey)!;
        var components = Fixtures.LegendComponents(view);
        Assert.That(components, Has.Count.EqualTo(2));
        var drawn = Drawn(components.Single(c => Direction(c) == -6), view);
        Assert.That(drawn.MaxY, Is.EqualTo(3200).Within(5), "base on the floor, so the crown is at its height");
        Assert.That((drawn.MinX + drawn.MaxX) / 2, Is.EqualTo(0).Within(2));
        var values = InView(view).OfType<Dimension>().Select(d => Fixtures.Mm(d.Value!.Value)).ToList();
        Assert.That(values, Has.Some.EqualTo(drawn.MaxX - drawn.MinX).Within(2));
        Assert.That(values, Has.Some.EqualTo(drawn.MaxY).Within(2));
        Assert.That(InView(view).OfType<TextNote>().Select(t => t.Text.Trim()),
            Has.Some.EqualTo($"{item.WidthMm:0}"), "the table keeps the parameter");

        var folder = Path.Combine(Fixtures.RepoRoot, ".superpowers", "sdd", "2026-12-08-assembly-views", "previews", "arch");
        Directory.CreateDirectory(folder);
        var options = new ImageExportOptions
        {
            FilePath = Path.Combine(folder, "arched"), ExportRange = ExportRange.SetOfViews,
            HLRandWFViewsFileType = ImageFileType.PNG, ZoomType = ZoomFitType.FitToPage, PixelSize = 1400,
            FitDirection = FitDirectionType.Vertical,
        };
        options.SetViewsAndSheets(new List<ElementId> { view.Id });
        doc.ExportImage(options);
    });

    [Test]
    public void Rerun_updates_same_view(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Succeeded(Build(doc, items));
        var id = Fixtures.Legends(doc).Single().Id;

        var report = Build(doc, items);

        Succeeded(report);
        Assert.That((report.Created, report.Updated), Is.EqualTo((0, 1)));
        Assert.That(Fixtures.Legends(doc).Single().Id, Is.EqualTo(id));
        Assert.That(Fixtures.LegendComponents(Fixtures.Legends(doc).Single()), Has.Count.EqualTo(1));
    });

    [Test]
    public void Rerun_keeps_view_name(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Succeeded(Build(doc, items));
        var name = Fixtures.Legends(doc).Single().Name;

        Succeeded(Build(doc, items));

        Assert.That(Fixtures.Legends(doc).Single().Name, Is.EqualTo(name));
    });

    [Test]
    public void Rerun_keeps_sheet_viewport_and_manual_note(Application app) => With(app, doc =>
    {
        AddThree(doc);
        var items = Items(doc);
        Succeeded(Build(doc, items, ScheduleSettings.Default with { FloorPlan = true }));
        var views = items.Select(i => LegendIdentity.Find(doc, i.GroupKey)!).ToList();
        var (viewports, notes) = Fixtures.InTransaction(doc, () =>
        {
            var sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
            var type = doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
            return (views.Select((v, i) => Viewport.Create(doc, sheet.Id, v.Id, new XYZ(i, 0, 0)).Id).ToList(),
                views.Select(v => TextNote.Create(doc, v.Id, new XYZ(30, 0, 0), "manual", type).Id).ToList());
        });
        var counts = views.Select(v => InView(v).Count).ToList();

        var report = Build(doc, items, ScheduleSettings.Default with { FloorPlan = true });

        Succeeded(report);
        Assert.That(report.Updated, Is.EqualTo(3));
        Assert.That(viewports.Concat(notes).Select(doc.GetElement), Is.All.Not.Null);
        Assert.That(views.Select(v => InView(v).Count), Is.EqualTo(counts));
    });

    [Test]
    public void Keep_choice_leaves_view_untouched(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Succeeded(Build(doc, items));
        var view = Fixtures.Legends(doc).Single();
        var before = Snapshot(view);

        var report = Build(doc, items, choice: ExistingChoice.Keep);

        Assert.That((report.Created, report.Updated, report.Kept), Is.EqualTo((0, 0, 1)));
        Assert.That(Snapshot(view), Is.EqualTo(before));
        Assert.That(Fixtures.Legends(doc), Has.Count.EqualTo(1));
    });

    [Test]
    public void Cancel_rolls_back_everything(Application app) => With(app, doc =>
    {
        AddThree(doc);
        var items = Items(doc);

        var stopped = Build(doc, items, shouldContinue: done => done < 2);

        Assert.That((stopped.Cancelled, stopped.Created, stopped.LastView), Is.EqualTo((true, 0, (View?)null)));
        Assert.That(Fixtures.Legends(doc), Is.Empty);

        Succeeded(Build(doc, items.Take(1).ToList()));
        var before = Snapshot(Fixtures.Legends(doc).Single());
        var cancelled = Build(doc, items.AsEnumerable().Reverse().ToList(), choice: ExistingChoice.Cancel);

        Assert.That(cancelled.Cancelled, Is.True);
        Assert.That(Snapshot(Fixtures.Legends(doc).Single()), Is.EqualTo(before));
    });

    [Test]
    public void Cancel_during_the_last_item_rolls_back(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);

        // Asked once before the only item and once after it, when a click made while it was built is seen.
        var report = Build(doc, items, shouldContinue: done => done < items.Count);

        Assert.That((report.Cancelled, report.Created, report.LastView), Is.EqualTo((true, 0, (View?)null)));
        Assert.That(Fixtures.Legends(doc), Is.Empty);
    });

    [Test]
    public void One_failing_item_does_not_abort_others(Application app) => With(app, doc =>
    {
        AddThree(doc);
        var items = Items(doc);
        items.Insert(1, items[0] with { GroupKey = "broken", TypeUid = "no-such-type", Code = "BAD" });

        var report = Build(doc, items);

        Assert.That(report.Failed.Select(f => f.Code), Is.EqualTo(new[] { "BAD" }));
        Assert.That(report.Created, Is.EqualTo(3));
        Assert.That(Fixtures.Legends(doc), Has.Count.EqualTo(3));
    });

    [Test]
    public void Seed_views_removed_afterwards(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);

        Succeeded(Build(doc, Items(doc)));

        Assert.That(Fixtures.Legends(doc).Where(v => v.Name.Contains("SEED")), Is.Empty);
        Assert.That(Fixtures.Legends(doc), Has.Count.EqualTo(1));
    });

    [Test]
    public void More_than_five_types_all_built(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var item = Items(doc).Single();
        var items = Enumerable.Range(1, 8).Select(i => item with { GroupKey = $"{item.GroupKey}#{i}", Code = $"D-{i:00}" }).ToList();

        var report = Build(doc, items);

        Succeeded(report);
        Assert.That(report.Created, Is.EqualTo(8));
        Assert.That(Fixtures.Legends(doc), Has.Count.EqualTo(8));
    });

    [Test]
    public void User_duplicated_legend_is_not_updated(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Succeeded(Build(doc, items));
        var original = Fixtures.Legends(doc).Single();
        var copy = Fixtures.InTransaction(doc, () => (View)doc.GetElement(original.Duplicate(ViewDuplicateOption.WithDetailing)));
        var (name, before) = (copy.Name, Snapshot(copy));
        Assert.That(LegendIdentity.Owned(copy), Is.Empty);

        var report = Build(doc, items);

        Succeeded(report);
        Assert.That(report.Updated, Is.EqualTo(1));
        Assert.That(report.LastView!.Id, Is.EqualTo(original.Id));
        Assert.That((copy.Name, Snapshot(copy)), Is.EqualTo((name, before)));
    });

    [Test]
    public void User_dimension_on_plugin_lines_survives_rerun(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Succeeded(Build(doc, items));
        var view = Fixtures.Legends(doc).Single();
        var dimension = Fixtures.InTransaction(doc, () =>
        {
            var verticals = InView(view).OfType<DetailLine>()
                .Where(l => Math.Abs(((Line)l.GeometryCurve).Direction.Y) > 0.99 && l.GeometryCurve.Length > 1)
                .OrderBy(l => l.GeometryCurve.GetEndPoint(0).X).ToList();
            var references = new ReferenceArray();
            references.Append(verticals.First().GeometryCurve.Reference);
            references.Append(verticals.Last().GeometryCurve.Reference);
            return doc.Create.NewDimension(view,
                Line.CreateBound(new XYZ(verticals.First().GeometryCurve.GetEndPoint(0).X, 30, 0),
                    new XYZ(verticals.Last().GeometryCurve.GetEndPoint(0).X, 30, 0)), references).Id;
        });
        var before = Snapshot(view);

        var report = Build(doc, items);

        Assert.That(doc.GetElement(dimension), Is.Not.Null);
        Assert.That(Snapshot(view), Is.EqualTo(before));
        Assert.That(report.Updated, Is.Zero);
        Assert.That(report.Failed.Single().Error, Does.Contain("Dimensions"));
    });

    [Test]
    public void Rerun_keeps_a_name_the_user_gave(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Succeeded(Build(doc, items));
        var view = Fixtures.Legends(doc).Single();
        Fixtures.InTransaction(doc, () => { view.Name = "My door"; });

        var report = Build(doc, items);

        Succeeded(report);
        Assert.That((report.Updated, view.Name), Is.EqualTo((1, "My door")));
    });

    [Test]
    public void Dimensions_use_an_own_type(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        DimensionType Default() => (DimensionType)doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.LinearDimensionType));
        double Size(DimensionType type) => Fixtures.Mm(type.get_Parameter(BuiltInParameter.TEXT_SIZE).AsDouble());
        var (original, size, pen) = (Default().Id, Size(Default()), Default().get_Parameter(BuiltInParameter.LINE_PEN).AsInteger());

        Succeeded(Build(doc, Items(doc)));

        var types = InView(Fixtures.Legends(doc).Single()).OfType<Dimension>().Select(d => d.DimensionType).ToList();
        Assert.That(types.Select(t => t.Name), Is.All.EqualTo("DID Schedule"));
        Assert.That(Size(types[0]), Is.EqualTo(2).Within(0.01));
        Assert.That(types[0].get_Parameter(BuiltInParameter.LINE_PEN).AsInteger(), Is.EqualTo(1));
        var untouched = (DimensionType)doc.GetElement(original);
        Assert.That((Size(untouched), untouched.get_Parameter(BuiltInParameter.LINE_PEN).AsInteger()), Is.EqualTo((size, pen)));
    });

    [Test]
    public void Exports_previews(Application app) => With(app, doc =>
    {
        var folder = Path.Combine(Fixtures.RepoRoot, ".superpowers", "sdd", "2026-12-04-did-door-window-cw-schedule", "previews");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        Fixtures.AddDoor(doc);
        Fixtures.AddWindow(doc, Fixtures.LoadSymbol(doc, CasementFamily), sillMm: 900);
        Fixtures.InTransaction(doc, () =>
        {
            var arc = Arc.Create(Fixtures.PointMm(0, 30000), Fixtures.PointMm(6000, 30000), Fixtures.PointMm(3000, 31000));
            var wall = Wall.Create(doc, arc, Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Id, Fixtures.BaseLevel(doc).Id,
                Fixtures.Ft(3000), 0, false, false);
            doc.Regenerate();
            foreach (var (horizontal, at, z) in new[] { (false, 0.25, 1500.0), (false, 0.6, 1500.0), (true, 0.5, 2200.0) })
                wall.CurtainGrid.AddGridLine(horizontal, arc.Evaluate(at, true) + XYZ.BasisZ * Fixtures.Ft(z), false);
        });

        var report = Build(doc, Items(doc), ScheduleSettings.Default with { FloorPlan = true });

        Succeeded(report);
        foreach (var warning in report.Warnings) TestContext.WriteLine(warning.Message);
        var options = new ImageExportOptions
        {
            FilePath = Path.Combine(folder, "legend"), ExportRange = ExportRange.SetOfViews,
            HLRandWFViewsFileType = ImageFileType.PNG, ZoomType = ZoomFitType.FitToPage, PixelSize = 1600,
            FitDirection = FitDirectionType.Vertical,
        };
        options.SetViewsAndSheets(Fixtures.Legends(doc).Select(v => v.Id).ToList());
        doc.ExportImage(options);
        Assert.That(Directory.GetFiles(folder, "*.png"), Has.Length.EqualTo(3));
    });
}
