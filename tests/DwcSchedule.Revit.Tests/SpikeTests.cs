using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using NUnit.Framework;

namespace DwcSchedule.Revit.Tests;

/// <summary>
/// Pins down the Revit legend behaviour the add-in relies on. Question ids (S1..S8) and the conclusions are in
/// All lengths in mm.
/// </summary>
public class SpikeTests
{
    // LEGEND_COMPONENT_VIEW values.
    const int Exterior = -7, Interior = -6, Plan = -8;

    /// <summary>To the test output and to TestResults/spike-log.txt (the adapter drops the output of passing tests).</summary>
    static void Log(FormattableString line)
    {
        var text = FormattableString.Invariant(line);
        TestContext.WriteLine(text);
        var folder = Path.Combine(Fixtures.RepoRoot, "TestResults");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "spike-log.txt"), text + Environment.NewLine);
    }

    static void With(Application app, Action<Document, View, View> test)
    {
        var doc = Fixtures.NewProject(app);
        try
        {
            var (elevation, plan) = Fixtures.ImportSeed(app, doc);
            test(doc, elevation, plan);
        }
        finally { doc.Close(false); }
    }

    static Element Component(View view) => Fixtures.LegendComponents(view).Single();

    static int Direction(Element component) => component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW).AsInteger();

    static Parameter HostLength(Element component) => component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_LENGTH);

    static void Retarget(Element component, ElementId type, int direction) => Fixtures.InTransaction(component.Document, () =>
    {
        component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).Set(type);
        component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW).Set(direction);
        component.Document.Regenerate();
    });

    static void SetHostLength(Element component, double mm) => Fixtures.InTransaction(component.Document, () =>
    {
        HostLength(component).Set(Fixtures.Ft(mm));
        component.Document.Regenerate();
    });

    /// <summary>Extents in mm.</summary>
    record Extents(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ)
    {
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
        public double CenterX => (MinX + MaxX) / 2;
        public static Extents Of(XYZ min, XYZ max) => new(Fixtures.Mm(min.X), Fixtures.Mm(min.Y), Fixtures.Mm(min.Z),
            Fixtures.Mm(max.X), Fixtures.Mm(max.Y), Fixtures.Mm(max.Z));
        public static Extents Of(BoundingBoxXYZ box) => Of(box.Min, box.Max);
    }

    static IEnumerable<XYZ> Points(GeometryElement? geometry)
    {
        if (geometry == null) yield break;
        foreach (var item in geometry)
        {
            var points = item switch
            {
                GeometryInstance instance => Points(instance.GetInstanceGeometry()),
                Solid solid => solid.Edges.Cast<Edge>().SelectMany(e => e.Tessellate()),
                Curve { IsBound: true } curve => curve.Tessellate(),
                Mesh mesh => mesh.Vertices,
                _ => Enumerable.Empty<XYZ>(),
            };
            foreach (var point in points) yield return point;
        }
    }

    static Extents? ExtentsOf(IEnumerable<XYZ> points)
    {
        var list = points.ToList();
        return list.Count == 0 ? null : Extents.Of(
            new XYZ(list.Min(p => p.X), list.Min(p => p.Y), list.Min(p => p.Z)),
            new XYZ(list.Max(p => p.X), list.Max(p => p.Y), list.Max(p => p.Z)));
    }

    /// <summary>What the component draws in the legend (invisible objects excluded), in view coordinates.</summary>
    static Extents? Visible(Element component, View view) => ExtentsOf(Points(component.get_Geometry(new Options { View = view })));

    static GeometryInstance DrawnInstance(Element component, View view) =>
        component.get_Geometry(new Options { View = view }).OfType<GeometryInstance>().Single();

    static List<Element> Everything(Document doc) => new FilteredElementCollector(doc)
        .WherePasses(new LogicalOrFilter(new ElementIsElementTypeFilter(false), new ElementIsElementTypeFilter(true))).ToList();

    // ---------------------------------------------------------------- S1

    [Test]
    public void S1_seed_views_arrive_with_contents_but_drag_in_a_view_title_family(Application app)
    {
        var doc = Fixtures.NewProject(app);
        try
        {
            var before = Everything(doc).Select(e => e.Id).ToHashSet();
            Fixtures.Failures.Clear();
            var (elevation, plan) = Fixtures.ImportSeed(app, doc);

            Assert.That(Fixtures.LegendComponents(elevation).Select(Direction), Is.EqualTo(new[] { Exterior }));
            Assert.That(Fixtures.LegendComponents(plan).Select(Direction), Is.EquivalentTo(new[] { Exterior, Plan }));
            Assert.That(new[] { elevation.Scale, plan.Scale }, Is.All.EqualTo(50));

            foreach (var failure in Fixtures.Failures) Log($"S1 {failure}");
            Assert.That(Fixtures.Failures.Count(f => f.StartsWith("Warning") && f.Contains("M_View Title")), Is.EqualTo(2));
            var added = Everything(doc).Where(e => !before.Contains(e.Id)).ToList();
            var families = added.OfType<Family>().ToList();
            var types = added.OfType<ElementType>().ToList();
            var assets = added.OfType<PropertySetElement>().ToList();
            Log($"S1 new families: {string.Join(", ", families.Select(f => f.Name))}");
            Log($"S1 new types: {string.Join(", ", types.Select(t => $"{t.FamilyName}:{t.Name}"))}");
            Log($"S1 new property sets: {string.Join(", ", assets.Select(a => a.Name))}");
            Assert.That(families.Select(f => f.Name), Is.EqualTo(new[] { "M_View Title1" }));
            Assert.That(types.Select(t => t.Name), Is.EqualTo(new[] { "M_View Title 2" }));
            Assert.That(assets.Select(a => a.Name), Is.EqualTo(new[] { "Steel(2)" }));

            var junk = families.Select(f => f.Id).Concat(types.Select(t => t.Id)).Concat(assets.Select(a => a.Id)).ToHashSet();
            var references = Everything(doc).Where(e => !junk.Contains(e.Id))
                .SelectMany(e => e.Parameters.Cast<Parameter>()
                    .Where(p => p.StorageType == StorageType.ElementId && junk.Contains(p.AsElementId()))
                    .Select(p => $"{e.Id.Value} {e.Name} / {p.Definition.Name}"))
                .ToList();
            Assert.That(references, Is.Empty, "no element parameter points at the dragged-in family, type or asset");
        }
        finally { doc.Close(false); }
    }

    /// <summary>The cleanup recommended for SeedProvider.Import: drop everything the copy added besides the views.</summary>
    static (View Elevation, View Plan) ImportAndClean(Application app, Document doc)
    {
        var before = Everything(doc).Select(e => e.Id).ToHashSet();
        var (elevation, plan) = Fixtures.ImportSeed(app, doc);
        var junk = Everything(doc).Where(e => !before.Contains(e.Id))
            .Where(e => e is Family or PropertySetElement
                        || (e.Category?.BuiltInCategory == BuiltInCategory.OST_LegendComponents && e.OwnerViewId == ElementId.InvalidElementId))
            .Select(e => e.Id).ToList();
        Log($"S1 cleanup removes: {string.Join(" | ", junk.Select(id => $"{doc.GetElement(id).GetType().Name} {doc.GetElement(id).Name}"))}");
        Assert.That(junk.Select(doc.GetElement).OfType<Family>().Select(f => f.Name), Is.EqualTo(new[] { "M_View Title1" }));
        var removed = Fixtures.InTransaction(doc, () => doc.Delete(junk));
        Assert.That(removed.Where(before.Contains), Is.Empty, "cleanup must not remove anything the project already had");
        var leftovers = Everything(doc).Where(e => !before.Contains(e.Id))
            .Where(e => e is Family or ElementType or PropertySetElement
                        || (e.Category?.BuiltInCategory == BuiltInCategory.OST_LegendComponents && e.OwnerViewId == ElementId.InvalidElementId));
        Assert.That(leftovers, Is.Empty);
        return (elevation, plan);
    }

    [Test]
    public void S1_cleanup_after_import_leaves_only_the_seed_views(Application app)
    {
        var doc = Fixtures.NewProject(app);
        try
        {
            var door = Fixtures.LoadSymbol(doc, Fixtures.DoorFamily);
            var before = Everything(doc).Select(e => e.Id).ToHashSet();
            // Twice: a second run of the add-in must behave like the first.
            for (var run = 1; run <= 2; run++)
            {
                var (elevation, plan) = ImportAndClean(app, doc);
                var added = Everything(doc).Where(e => !before.Contains(e.Id)).ToList();
                Assert.That(added.Where(e => e is Family or ElementType or PropertySetElement), Is.Empty);
                Assert.That(added.OfType<View>().Select(v => v.Id), Is.EquivalentTo(new[] { elevation.Id, plan.Id }));
                Assert.That(Fixtures.LegendComponents(elevation).Count, Is.EqualTo(1));
                Assert.That(Fixtures.LegendComponents(plan).Count, Is.EqualTo(2));
                Retarget(Component(elevation), door.Id, Exterior);
                Assert.That(Visible(Component(elevation), elevation)!.Width, Is.EqualTo(1150).Within(1));
                Fixtures.InTransaction(doc, () => { doc.Delete(new List<ElementId> { elevation.Id, plan.Id }); });
                var left = Everything(doc).Where(e => !before.Contains(e.Id) && e.Category?.BuiltInCategory == BuiltInCategory.OST_LegendComponents)
                    .ToList();
                Log($"S1 run {run}: legend components left after removing the seed views: {string.Join(" | ", left.Select(e => $"{e.Name} owner={e.OwnerViewId.Value}"))}");
                Assert.That(left.Where(e => e.Name.Contains("Basic Wall")), Is.Empty);
            }
        }
        finally { doc.Close(false); }
    }

    [Test]
    public void S1_cleanup_works_on_an_untouched_project(Application app)
    {
        var doc = Fixtures.NewProject(app);
        try
        {
            var (elevation, plan) = ImportAndClean(app, doc);
            Assert.That(Fixtures.LegendComponents(elevation).Count, Is.EqualTo(1));
            Assert.That(Fixtures.LegendComponents(plan).Count, Is.EqualTo(2));
        }
        finally { doc.Close(false); }
    }

    // ---------------------------------------------------------------- S2

    [Test]
    public void S2_duplicate_with_detailing_copies_components(Application app) => With(app, (doc, _, plan) =>
    {
        Assert.That(plan.CanViewBeDuplicated(ViewDuplicateOption.AsDependent), Is.False);
        var bare = Fixtures.InTransaction(doc, () => (View)doc.GetElement(plan.Duplicate(ViewDuplicateOption.Duplicate)));
        Assert.That(Fixtures.LegendComponents(bare), Is.Empty, "plain Duplicate drops the components");

        var copy = Fixtures.InTransaction(doc, () => (View)doc.GetElement(plan.Duplicate(ViewDuplicateOption.WithDetailing)));
        Assert.That(copy.ViewType, Is.EqualTo(ViewType.Legend));
        Assert.That(Fixtures.LegendComponents(copy).Select(Direction), Is.EquivalentTo(new[] { Exterior, Plan }));

        var door = Fixtures.LoadSymbol(doc, Fixtures.DoorFamily);
        Retarget(Fixtures.LegendComponents(copy).Single(c => Direction(c) == Exterior), door.Id, Exterior);
        Assert.That(Fixtures.LegendComponents(plan).Select(c => c.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).AsElementId()),
            Has.None.EqualTo(door.Id), "the copy is independent");
    });

    // ---------------------------------------------------------------- S3

    // ricaun does not inject Application into [TestCase] methods, hence one [Test] per family.
    [Test]
    public void S3_component_accepts_door_types(Application app) => AcceptsType(app, Fixtures.DoorFamily);

    [Test]
    public void S3_component_accepts_window_types(Application app) => AcceptsType(app, Fixtures.WindowFamily);

    static void AcceptsType(Application app, string familyPath) => With(app, (doc, elevation, _) =>
    {
        var symbol = Fixtures.LoadSymbol(doc, familyPath);
        var component = Component(elevation);
        var names = new Dictionary<int, string>
        {
            [-4] = "Ceiling Plan", [-5] = "Section", [Interior] = "Elevation : Back", [Exterior] = "Elevation : Front",
            [Plan] = "Floor Plan", [-9] = "Elevation : Right", [-10] = "Elevation : Left",
        };
        foreach (var (value, name) in names)
        {
            Retarget(component, symbol.Id, value);
            var parameter = component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW);
            Assert.That(parameter.AsInteger(), Is.EqualTo(value));
            Assert.That(parameter.AsValueString(), Is.EqualTo(name));
            Assert.That(component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).AsElementId(), Is.EqualTo(symbol.Id));
            Assert.That(Visible(component, elevation), Is.Not.Null, name);
        }
        using var transaction = new Transaction(doc, "invalid direction");
        transaction.Start();
        Assert.That(() =>
        {
            component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW).Set(0);
            doc.Regenerate();
        }, Throws.Exception, "0 is not a view direction");
        transaction.RollBack();
    });

    [Test]
    public void S3_instance_sized_window_is_drawn_at_family_default_size(Application app) => With(app, (doc, elevation, _) =>
    {
        var symbol = Fixtures.LoadSymbol(doc, Fixtures.WindowFamily);
        var window = Fixtures.AddWindow(doc, symbol);
        var component = Component(elevation);
        Retarget(component, symbol.Id, Exterior);
        var drawn = Visible(component, elevation)!;

        Fixtures.InTransaction(doc, () =>
        {
            Assert.That(window.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM).Set(Fixtures.Ft(1750)), Is.True);
            doc.Regenerate();
        });
        Retarget(component, Fixtures.WallTypeOfKind(doc, WallKind.Basic).Id, Exterior);
        Retarget(component, symbol.Id, Exterior);

        var instanceBox = Extents.Of(window.get_BoundingBox(null));
        var after = Visible(component, elevation)!;
        var typeWidth = symbol.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM)?.AsDouble();
        Log($"S3 instance window: instance {instanceBox.Width:F0} wide, legend {drawn.Width:F0} x {drawn.Height:F0} before, {after.Width:F0} x {after.Height:F0} after; type width param = {(typeWidth is { } w ? Fixtures.Mm(w) : double.NaN):F0}");
        Assert.That(instanceBox.Width, Is.EqualTo(1750).Within(1));
        Assert.That(after.Width, Is.EqualTo(406).Within(1));
        Assert.That(after.Height, Is.EqualTo(610).Within(1));
        Assert.That(typeWidth ?? 0, Is.Zero, "the type carries no usable width for an instance-sized family");
    });

    // ---------------------------------------------------------------- S4

    /// <summary>Single flush door with a block far to +X, and one below the level on the +Y face.</summary>
    static FamilySymbol AsymmetricDoor(Document doc)
    {
        var family = doc.EditFamily(Fixtures.LoadSymbol(doc, Fixtures.DoorFamily).Family);
        var path = Path.Combine(Path.GetTempPath(), "DID_Spike_AsymDoor.rfa");
        try
        {
            var exterior = new FilteredElementCollector(family).OfClass(typeof(View)).Cast<View>().Single(v => v.Name == "Exterior");
            Assert.That(exterior.ViewDirection.Y, Is.EqualTo(1).Within(1e-6), "the family's exterior side is +Y");
            Fixtures.InTransaction(family, () =>
            {
                void Block(double x0, double x1, double y0, double y1, double z0, double z1)
                {
                    var corners = new[] { Fixtures.PointMm(x0, y0, z0), Fixtures.PointMm(x1, y0, z0), Fixtures.PointMm(x1, y1, z0), Fixtures.PointMm(x0, y1, z0) };
                    var loop = new CurveArray();
                    for (var i = 0; i < 4; i++) loop.Append(Line.CreateBound(corners[i], corners[(i + 1) % 4]));
                    var profile = new CurveArrArray();
                    profile.Append(loop);
                    var sketch = SketchPlane.Create(family, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, corners[0]));
                    family.FamilyCreate.NewExtrusion(true, profile, sketch, Fixtures.Ft(z1 - z0));
                }
                Block(800, 1000, -25, 25, 500, 700);
                Block(-100, 0, 400, 600, -150, -50);
            });
            family.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = true });
        }
        finally { family.Close(false); }
        return Fixtures.LoadSymbol(doc, path);
    }

    [Test]
    public void S4_exterior_is_front_and_mirrored_interior_and_plan_are_not(Application app) => With(app, (doc, elevation, _) =>
    {
        var symbol = AsymmetricDoor(doc);
        Fixtures.AddDoor(doc, symbol);
        var family = Extents.Of(symbol.get_BoundingBox(null));
        Log($"S4 asymmetric family box x[{family.MinX:F1},{family.MaxX:F1}] y[{family.MinY:F1},{family.MaxY:F1}] z[{family.MinZ:F1},{family.MaxZ:F1}]");
        Assert.That(family.MinX, Is.EqualTo(-575).Within(1));
        Assert.That(family.MaxX, Is.GreaterThan(700), "block widens the family on +X only");
        Assert.That(family.MinZ, Is.EqualTo(-150).Within(1));

        var component = Component(elevation);
        foreach (var direction in new[] { Exterior, Interior, Plan })
        {
            Retarget(component, symbol.Id, direction);
            if (direction == Plan) SetHostLength(component, 10); // shrink the host wall to the family itself
            var drawn = Visible(component, elevation)!;
            var anchor = Fixtures.Mm(DrawnInstance(component, elevation).Transform.Origin.X);
            var (min, max) = direction == Exterior ? (-family.MaxX, -family.MinX) : (family.MinX, family.MaxX);
            Log($"S4 direction {direction}: drawn x[{drawn.MinX - anchor:F1},{drawn.MaxX - anchor:F1}] about the anchor");
            Assert.That(drawn.MinX - anchor, Is.EqualTo(min).Within(1), $"direction {direction}");
            Assert.That(drawn.MaxX - anchor, Is.EqualTo(max).Within(1), $"direction {direction}");
        }
    });

    // Expected opening bottom in family coordinates: 0 for doors, the family's default sill height for windows.
    [Test]
    public void S4_anchor_single_flush_door(Application app) => OpeningAnchor(app, Fixtures.DoorFamily, 0);

    [Test]
    public void S4_anchor_uneven_door(Application app) =>
        OpeningAnchor(app, Fixtures.LibraryFile(@"Doors\Commercial\M_Door-Passage-Uneven-Flush.rfa"), 0);

    [Test]
    public void S4_anchor_side_lite_door(Application app) =>
        OpeningAnchor(app, Fixtures.LibraryFile(@"Doors\Residential\M_Door-Exterior-Side_Lite-Full Flat Glass-Wood_Clad.rfa"), 0);

    [Test]
    public void S4_anchor_casement_window(Application app) =>
        OpeningAnchor(app, Fixtures.LibraryFile(@"Windows\M_Window-Casement-Single_Left.rfa"), 900);

    [Test]
    public void S4_anchor_instance_sized_window(Application app) => OpeningAnchor(app, Fixtures.WindowFamily, 915);

    /// <summary>
    /// The anchor rule for LegendComposer: x of the family origin = origin of the drawn geometry instance; family level
    /// z = 0 is at component box bottom minus family box bottom; opening bottom comes from a placed instance.
    /// </summary>
    static void OpeningAnchor(Application app, string familyPath, double openingBottom) =>
        With(app, (doc, elevation, _) =>
        {
            const double sill = 1200;
            var symbol = Fixtures.LoadSymbol(doc, familyPath);
            var wall = Fixtures.AddWall(doc);
            var isWindow = symbol.Category.BuiltInCategory == BuiltInCategory.OST_Windows;
            var instance = isWindow ? Fixtures.AddWindow(doc, symbol, wall, sillMm: sill) : Fixtures.AddDoor(doc, symbol, wall);
            var level = (Level)doc.GetElement(instance.LevelId);

            // Opening bottom in family coordinates, from the instance alone.
            var instanceSill = isWindow ? sill : 0;
            var derived = instanceSill - Fixtures.Mm(instance.GetTransform().Origin.Z - level.Elevation);
            Assert.That(derived, Is.EqualTo(openingBottom).Within(0.5));
            // Ground truth: the hole actually cut in the wall starts at the sill.
            var heights = Points(wall.get_Geometry(new Options())).Select(p => Math.Round(Fixtures.Mm(p.Z))).Distinct().OrderBy(z => z).ToList();
            Assert.That(heights, Does.Contain(instanceSill));

            var familyBox = Extents.Of(symbol.get_BoundingBox(null));
            var component = Component(elevation);
            foreach (var direction in new[] { Exterior, Interior })
            {
                Retarget(component, symbol.Id, direction);
                var box = Extents.Of(component.get_BoundingBox(elevation));
                var drawn = Visible(component, elevation)!;
                var instanceGeometry = DrawnInstance(component, elevation);
                var anchorX = Fixtures.Mm(instanceGeometry.Transform.Origin.X);
                var floorY = box.MinY - familyBox.MinZ;
                // The y of the transform alone is unusable; transform + symbol geometry differ from family z by a constant.
                var shift = ExtentsOf(Points(instanceGeometry.GetSymbolGeometry()))!.MinY - familyBox.MinZ;
                Log($"S4 {symbol.FamilyName} {direction}: bbox {box.Width:F1} x {box.Height:F1}, drawn {drawn.Width:F1} x {drawn.Height:F1}, family box x[{familyBox.MinX:F1},{familyBox.MaxX:F1}] z[{familyBox.MinZ:F1},{familyBox.MaxZ:F1}]; drawn about anchor x[{drawn.MinX - anchorX:F1},{drawn.MaxX - anchorX:F1}] y[{drawn.MinY - floorY:F1},{drawn.MaxY - floorY:F1}]; symbol y shift {shift:F1}");
                Assert.That(drawn.CenterX, Is.EqualTo(anchorX).Within(1), "these library families draw symmetrically about the anchor");
                Assert.That(drawn.MinY, Is.EqualTo(box.MinY).Within(1));
                Assert.That(drawn.MinY - floorY, Is.EqualTo(familyBox.MinZ).Within(1));
                Assert.That(drawn.MaxY - floorY, Is.EqualTo(familyBox.MaxZ).Within(1));
                Assert.That(shift, Is.EqualTo(1524731.5).Within(1));
            }
        });

    [Test]
    public void S4_plan_host_length_is_writable_and_survives_retargeting(Application app) => With(app, (doc, elevation, _) =>
    {
        var door = Fixtures.LoadSymbol(doc, Fixtures.DoorFamily);
        var component = Component(elevation);
        Assert.That(HostLength(component).IsReadOnly, Is.True, "read-only for a wall type in elevation (the seed state)");
        Retarget(component, door.Id, Plan);
        Assert.That(HostLength(component).IsReadOnly, Is.False);
        Log($"S4 default host length {Fixtures.Mm(HostLength(component).AsDouble()):F1}");
        foreach (var length in new[] { 1500.0, 3000.0 })
        {
            SetHostLength(component, length);
            Assert.That(Visible(component, elevation)!.Width, Is.EqualTo(length).Within(1));
        }
        Retarget(component, Fixtures.LoadSymbol(doc, Fixtures.WindowFamily).Id, Plan);
        Assert.That(Fixtures.Mm(HostLength(component).AsDouble()), Is.EqualTo(3000).Within(1));
        Retarget(component, door.Id, Plan);
        SetHostLength(component, 10);
        Assert.That(Visible(component, elevation)!.Width, Is.EqualTo(1150).Within(1), "never narrower than the family");
        // Wall centre line (family y = 0) in plan is the y of the drawn instance origin.
        var drawn = Visible(component, elevation)!;
        var originY = Fixtures.Mm(DrawnInstance(component, elevation).Transform.Origin.Y);
        Log($"S4 plan drawn y about origin [{drawn.MinY - originY:F1},{drawn.MaxY - originY:F1}]");
        Assert.That(drawn.MinY - originY, Is.EqualTo(-101.6).Within(1));
        Assert.That(drawn.MaxY - originY, Is.EqualTo(1126.6).Within(1));
    });

    // ---------------------------------------------------------------- S5

    [Test]
    public void S5_detail_lines_dimension_and_text_in_legend(Application app) => With(app, (doc, elevation, _) =>
        Fixtures.InTransaction(doc, () =>
        {
            var a = doc.Create.NewDetailCurve(elevation, Line.CreateBound(new XYZ(0, 0, 0), new XYZ(0, 3, 0)));
            var b = doc.Create.NewDetailCurve(elevation, Line.CreateBound(new XYZ(4, 0, 0), new XYZ(4, 3, 0)));
            var offered = a.GetLineStyleIds().Select(doc.GetElement).Cast<GraphicsStyle>().ToList();
            var all = new FilteredElementCollector(doc).OfClass(typeof(GraphicsStyle)).Cast<GraphicsStyle>()
                .Where(s => s.Name.Contains("nvisible")
                            || s.GraphicsStyleCategory?.Id.Value == (long)BuiltInCategory.OST_InvisibleLines).ToList();
            Log($"S5 offered line styles: {string.Join(";", offered.Select(s => s.Name))}");
            Log($"S5 invisible styles in the document: {string.Join(";", all.Select(s => $"{s.Name} #{s.Id.Value} {s.GraphicsStyleType}"))}");
            Assert.That(offered.Select(s => s.GraphicsStyleCategory.Id.Value), Has.None.EqualTo((long)BuiltInCategory.OST_InvisibleLines));
            Assert.That(Category.GetCategory(doc, BuiltInCategory.OST_InvisibleLines), Is.Null);

            var references = new ReferenceArray();
            references.Append(a.GeometryCurve.Reference);
            references.Append(b.GeometryCurve.Reference);
            var dimension = doc.Create.NewDimension(elevation, Line.CreateBound(new XYZ(0, 1, 0), new XYZ(4, 1, 0)), references);
            var text = TextNote.Create(doc, elevation.Id, new XYZ(0, 5, 0), "spike", doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType));
            doc.Regenerate();
            Assert.That(Fixtures.Mm(dimension.Value!.Value), Is.EqualTo(4 * 304.8).Within(0.1));
            Assert.That(text.Text.Trim(), Is.EqualTo("spike"));

            // The legend does not offer the style, but the collector finds it and it can still be assigned and dimensioned.
            var invisible = all.Single(s => s.GraphicsStyleType == GraphicsStyleType.Projection);
            a.LineStyle = invisible;
            b.LineStyle = invisible;
            doc.Regenerate();
            Assert.That(new[] { a.LineStyle.Id, b.LineStyle.Id }, Is.All.EqualTo(invisible.Id));
            var hidden = new ReferenceArray();
            hidden.Append(a.GeometryCurve.Reference);
            hidden.Append(b.GeometryCurve.Reference);
            var second = doc.Create.NewDimension(elevation, Line.CreateBound(new XYZ(0, 2, 0), new XYZ(4, 2, 0)), hidden);
            doc.Regenerate();
            Assert.That(Fixtures.Mm(second.Value!.Value), Is.EqualTo(4 * 304.8).Within(0.1));
        }));

    // ---------------------------------------------------------------- S6, S6b

    [Test]
    public void S6_curtain_wall_type_draws_nothing_in_elevation(Application app) => With(app, (doc, elevation, _) =>
    {
        var component = Component(elevation);
        var type = Fixtures.WallTypeOfKind(doc, WallKind.Curtain);
        foreach (var direction in new[] { Exterior, Interior })
        {
            Retarget(component, type.Id, direction);
            Assert.That(Direction(component), Is.EqualTo(direction), "the value is accepted");
            Assert.That(Visible(component, elevation), Is.Null, "but nothing is drawn");
            Assert.That(HostLength(component).IsReadOnly, Is.True);
        }
        Retarget(component, type.Id, Plan);
        var kinds = component.get_Geometry(new Options { View = elevation, IncludeNonVisibleObjects = true });
        var plan = Visible(component, elevation);
        Log($"S6 plan: geometry [{(kinds == null ? "none" : string.Join(",", kinds.Select(g => g.GetType().Name)))}], points {(plan == null ? "none" : $"{plan.Width:F0} x {plan.Height:F0}")}");
        var options = new ImageExportOptions
        {
            FilePath = Path.Combine(Fixtures.RepoRoot, "TestResults", "curtain-plan"), ExportRange = ExportRange.SetOfViews,
            HLRandWFViewsFileType = ImageFileType.PNG, ZoomType = ZoomFitType.FitToPage, PixelSize = 600,
        };
        options.SetViewsAndSheets(new List<ElementId> { elevation.Id });
        doc.ExportImage(options);
    });

    [Test]
    public void S6b_curtain_window_draws_square_only(Application app) => CurtainPanelType(app, Fixtures.CurtainWindowFamily);

    [Test]
    public void S6b_curtain_door_height_cannot_be_chosen(Application app) => CurtainPanelType(app, Fixtures.CurtainDoorFamily);

    static void CurtainPanelType(Application app, string familyPath) => With(app, (doc, elevation, _) =>
    {
        var symbol = Fixtures.LoadSymbol(doc, familyPath);
        var component = Component(elevation);
        Retarget(component, symbol.Id, Exterior);
        Assert.That(Direction(component), Is.EqualTo(Exterior));
        foreach (var length in new[] { 900.0, 2133.6, 4000.0 })
        {
            SetHostLength(component, length);
            var drawn = Visible(component, elevation)!;
            Log($"S6b {symbol.FamilyName} host length {length:F0}: drawn {drawn.Width:F1} x {drawn.Height:F1}");
            Assert.That(drawn.Width, Is.EqualTo(length).Within(1), "host length drives the width");
            if (familyPath == Fixtures.CurtainWindowFamily || length > 2000)
                Assert.That(drawn.Height, Is.EqualTo(length).Within(1), "and the height follows it: always square");
        }
        var sizes = component.Parameters.Cast<Parameter>().Where(p => !p.IsReadOnly && p.StorageType == StorageType.Double)
            .Select(p => ((InternalDefinition)p.Definition).BuiltInParameter);
        Assert.That(sizes, Is.EqualTo(new[] { BuiltInParameter.LEGEND_COMPONENT_LENGTH }), "there is no height to set");
    });

    // ---------------------------------------------------------------- S7

    [Test]
    public void S7_storage_survives_reopen_and_is_copied_to_duplicates(Application app)
    {
        // Spike-only schema. Public access: Vendor access would tie it to the VendorId in the .addin manifest.
        var guid = new Guid("0f2d7a64-9b1e-4c53-8a0e-51b7d2c94e17");
        var schema = Schema.Lookup(guid);
        if (schema == null)
        {
            var builder = new SchemaBuilder(guid);
            builder.SetSchemaName("DidDwcSpike");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField("GroupKey", typeof(string));
            builder.AddSimpleField("OwnerView", typeof(string));
            builder.AddArrayField("Owned", typeof(string));
            schema = builder.Finish();
        }
        var folder = Path.Combine(Path.GetTempPath(), "DID_Spike_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "storage.rvt");
            string viewId, copyId;
            var doc = Fixtures.NewProject(app);
            try
            {
                var (elevation, _) = Fixtures.ImportSeed(app, doc);
                viewId = elevation.UniqueId;
                Fixtures.InTransaction(doc, () =>
                {
                    var entity = new Entity(schema);
                    entity.Set("GroupKey", "Door|abc|900x2100");
                    entity.Set("OwnerView", elevation.UniqueId);
                    entity.Set<IList<string>>("Owned", new List<string> { Component(elevation).UniqueId });
                    elevation.SetEntity(entity);
                });
                var copy = Fixtures.InTransaction(doc, () => (View)doc.GetElement(elevation.Duplicate(ViewDuplicateOption.WithDetailing)));
                copyId = copy.UniqueId;
                var copied = copy.GetEntity(schema);
                Assert.That(copied.IsValid(), Is.True, "a duplicate inherits the entity");
                Assert.That(copied.Get<string>("OwnerView"), Is.EqualTo(viewId), "unchanged, so it identifies the copy as foreign");
                Assert.That(copied.Get<IList<string>>("Owned"), Does.Not.Contain(Component(copy).UniqueId));
                doc.SaveAs(file);
            }
            finally { doc.Close(false); }

            var reopened = app.OpenDocumentFile(file);
            try
            {
                var entity = ((View)reopened.GetElement(viewId)).GetEntity(schema);
                Assert.That(entity.IsValid(), Is.True);
                Assert.That(entity.Get<string>("GroupKey"), Is.EqualTo("Door|abc|900x2100"));
                Assert.That(reopened.GetElement(entity.Get<IList<string>>("Owned").Single()), Is.Not.Null);
                Assert.That(((View)reopened.GetElement(copyId)).GetEntity(schema).IsValid(), Is.True);
            }
            finally { reopened.Close(false); }
        }
        finally { Directory.Delete(folder, true); }
    }

    // ---------------------------------------------------------------- S8

    [Test]
    public void S8_every_cell_has_a_rectangle_whatever_fills_it(Application app)
    {
        var doc = Fixtures.NewProject(app);
        try
        {
            var empty = Fixtures.LoadSymbol(doc, Fixtures.EmptyPanelFamily);
            var door = Fixtures.LoadSymbol(doc, Fixtures.CurtainDoorFamily);
            var window = Fixtures.LoadSymbol(doc, Fixtures.CurtainWindowFamily);
            var wall = Fixtures.AddCurtainWall(doc, 3000, 3000, new[] { 1000.0 }, new[] { 2200.0 }, startMm: XYZ.Zero);
            var grid = wall.CurtainGrid;

            var horizontal = ((CurtainGridLine)doc.GetElement(grid.GetUGridLineIds().Single())).FullCurve;
            var vertical = ((CurtainGridLine)doc.GetElement(grid.GetVGridLineIds().Single())).FullCurve;
            Assert.That(horizontal.GetEndPoint(0).Z, Is.EqualTo(horizontal.GetEndPoint(1).Z).Within(1e-9), "U lines are horizontal");
            Assert.That(vertical.GetEndPoint(0).X, Is.EqualTo(vertical.GetEndPoint(1).X).Within(1e-9), "V lines are vertical");

            var original = grid.GetPanelIds().ToList();
            Assert.That(original.Count, Is.EqualTo(4));
            Fixtures.SetPanel(doc, wall, original[0], empty);
            Fixtures.SetPanel(doc, wall, original[1], door);
            Fixtures.SetPanel(doc, wall, original[2], window);
            var inner = Fixtures.SetPanel(doc, wall, original[3], Fixtures.WallTypeOfKind(doc, WallKind.Basic));

            var panels = grid.GetPanelIds().Select(doc.GetElement).ToList();
            Assert.That(panels.Count, Is.EqualTo(4));
            Assert.That(grid.GetCurtainCells().Count, Is.EqualTo(4));

            var found = new Dictionary<ElementId, Extents>();
            foreach (var u in grid.GetUGridLineIds().Prepend(ElementId.InvalidElementId))
                foreach (var v in grid.GetVGridLineIds().Prepend(ElementId.InvalidElementId))
                {
                    var points = grid.GetCell(u, v).CurveLoops.Cast<CurveArray>().SelectMany(l => l.Cast<Curve>()).SelectMany(c => c.Tessellate());
                    var rectangle = ExtentsOf(points)!;
                    var panel = grid.GetPanel(u, v);
                    found.Add(panel.Id, rectangle);
                    var asPanel = panel as Panel;
                    Log($"S8 cell: {panel.GetType().Name} {doc.GetElement(panel.GetTypeId()).Name} x[{rectangle.MinX:F0},{rectangle.MaxX:F0}] z[{rectangle.MinZ:F0},{rectangle.MaxZ:F0}] hostPanel={asPanel?.FindHostPanel().Value}");
                    if (asPanel == null) continue;
                    ElementId refU = ElementId.InvalidElementId, refV = ElementId.InvalidElementId;
                    asPanel.GetRefGridLines(ref refU, ref refV);
                    Assert.That((refU, refV), Is.EqualTo((u, v)), "Panel.GetRefGridLines names the same cell");
                }
            Assert.That(found.Keys, Is.EquivalentTo(panels.Select(p => p.Id)), "GetPanel over all line pairs reaches every panel id");
            Assert.That(found.Values.Select(r => (Math.Round(r.MinX), Math.Round(r.MaxX), Math.Round(r.MinZ), Math.Round(r.MaxZ))),
                Is.EquivalentTo(new[] { (0.0, 1000.0, 0.0, 2200.0), (1000.0, 3000.0, 0.0, 2200.0), (0.0, 1000.0, 2200.0, 3000.0), (1000.0, 3000.0, 2200.0, 3000.0) }));

            var emptyPanel = panels.OfType<Panel>().Single(p => p.GetTypeId() == empty.Id);
            var emptyGeometry = ExtentsOf(Points(emptyPanel.get_Geometry(new Options())));
            Assert.That(emptyGeometry == null || emptyGeometry.MaxZ - emptyGeometry.MinZ < 1, Is.True, "an empty panel has no area of its own");

            // The same ids differ in CLR type by route: grid.GetPanel above gave Panel wrappers (GetRefGridLines works),
            // doc.GetElement gives plain family instances for door and window panels.
            Assert.That(panels.Where(p => p is FamilyInstance and not Panel).Select(p => p.GetTypeId()), Is.EquivalentTo(new[] { door.Id, window.Id }));
            // A wall used as panel: the grid keeps a placeholder Panel that points at the real wall.
            Assert.That(inner, Is.InstanceOf<Wall>());
            Assert.That(panels.Select(p => p.Id), Has.None.EqualTo(inner.Id));
            Assert.That(panels.OfType<Panel>().Count(p => p.FindHostPanel() == inner.Id), Is.EqualTo(1));
        }
        finally { doc.Close(false); }
    }
}
