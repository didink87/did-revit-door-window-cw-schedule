using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using DwcSchedule.Core;
using DwcSchedule.Revit.Build;
using DwcSchedule.Revit.Collect;
using NUnit.Framework;

namespace DwcSchedule.Revit.Tests;

public class AssemblyViewsTests
{
    static readonly ScheduleSettings On = ScheduleSettings.Default with { AssemblyViews = true, Scale = 25 };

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

    static BuildReport Build(Document doc, IReadOnlyList<ScheduleItem> items, ScheduleSettings? s = null,
        Func<int, bool>? shouldContinue = null)
    {
        var report = ScheduleBuilder.Build(doc, items, s ?? On, Fixtures.SeedPath, _ => ExistingChoice.Update,
            shouldContinue ?? (_ => true));
        Assert.That(report.Failed, Is.Empty, string.Join(" | ", report.Failed.Select(f => $"{f.Code}: {f.Error}")));
        return report;
    }

    static string Warnings(BuildReport report) => string.Join(" | ", report.Warnings.Select(w => w.Message));

    static void Clean(BuildReport report) => Assert.That(report.Warnings, Is.Empty, Warnings(report));

    static List<AssemblyInstance> Assemblies(Document doc) => new FilteredElementCollector(doc)
        .OfClass(typeof(AssemblyInstance)).Cast<AssemblyInstance>().OrderBy(a => a.Id.Value).ToList();

    static List<View> AssemblyViewsOf(Document doc) => new FilteredElementCollector(doc).OfClass(typeof(View))
        .Cast<View>().Where(v => !v.IsTemplate && v.IsAssemblyView).OrderBy(v => v.Id.Value).ToList();

    static List<ElementId> Sheets(Document doc) => new FilteredElementCollector(doc).OfClass(typeof(ViewSheet))
        .ToElementIds().ToList();

    static View Section(Document doc) => AssemblyViewsOf(doc).Single(v => v is ViewSection);
    static View Iso(Document doc) => AssemblyViewsOf(doc).Single(v => v is View3D);

    static AssemblyInstance UserAssembly(Document doc, params Element[] members) => Fixtures.InTransaction(doc,
        () => AssemblyInstance.Create(doc, members.Select(m => m.Id).ToList(), members[0].Category.Id));

    static (string Name, ElementId Type, string Members, string Views, string Transform) State(AssemblyInstance a)
    {
        var views = AssemblyViewsOf(a.Document).Where(v => v.AssociatedAssemblyInstanceId == a.Id);
        var t = a.GetTransform();
        return (a.AssemblyTypeName, a.GetTypeId(), string.Join(",", a.GetMemberIds().Select(i => i.Value).Order()),
            string.Join(",", views.Select(v => $"{v.Id}:{v.Name}")), $"{t.BasisX} {t.BasisY} {t.Origin}");
    }

    static IReadOnlyList<ElementId> Parts(Wall wall) => wall.CurtainGrid.GetPanelIds()
        .Concat(wall.CurtainGrid.GetMullionIds())
        .Where(id => wall.Document.GetElement(id) is var e && e is not Wall
                     && CurtainCollector.Solids(e.get_Geometry(new Options())).Any())
        .ToList();

    static void Mullions(Wall wall) => Fixtures.InTransaction(wall.Document, () =>
    {
        var doc = wall.Document;
        var type = new FilteredElementCollector(doc).OfClass(typeof(MullionType)).Cast<MullionType>()
            .OrderBy(m => m.FamilyName.Contains("Rectangular") ? 0 : 1).ThenBy(m => m.Name).First();
        var grid = wall.CurtainGrid;
        foreach (var line in grid.GetUGridLineIds().Concat(grid.GetVGridLineIds()).Select(doc.GetElement).Cast<CurtainGridLine>())
            line.AddMullions(line.AllSegmentCurves.Cast<Curve>().First(), type, false);
        doc.Regenerate();
    });

    static Wall ArcWall(Document doc, bool flipped)
    {
        var wall = Fixtures.InTransaction(doc, () =>
        {
            var arc = Arc.Create(Fixtures.PointMm(0, 0), Fixtures.PointMm(4000, 0), Fixtures.PointMm(2000, 1200));
            var created = Wall.Create(doc, arc, Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Id,
                Fixtures.BaseLevel(doc).Id, Fixtures.Ft(3000), 0, false, false);
            doc.Regenerate();
            foreach (var t in new[] { 0.3, 0.65 })
                created.CurtainGrid.AddGridLine(false, arc.Evaluate(t, true) + XYZ.BasisZ * Fixtures.Ft(1500), false);
            created.CurtainGrid.AddGridLine(true, arc.Evaluate(0.5, true) + XYZ.BasisZ * Fixtures.Ft(2100), false);
            doc.Regenerate();
            if (flipped) created.Flip();
            doc.Regenerate();
            return created;
        });
        Mullions(wall);
        return wall;
    }

    static Wall DiagonalWall(Document doc) => Fixtures.InTransaction(doc, () =>
    {
        var type = (WallType)Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Duplicate("diag");
        type.get_Parameter(BuiltInParameter.SPACING_LAYOUT_VERT).Set(1);
        type.get_Parameter(BuiltInParameter.SPACING_LAYOUT_HORIZ).Set(1);
        type.get_Parameter(BuiltInParameter.SPACING_LENGTH_VERT).Set(Fixtures.Ft(1000));
        type.get_Parameter(BuiltInParameter.SPACING_LENGTH_HORIZ).Set(Fixtures.Ft(1000));
        var wall = Fixtures.AddWall(doc, 3000, 3000, type);
        wall.get_Parameter(BuiltInParameter.CURTAINGRID_ANGLE_VERT).Set(Math.PI / 6);
        wall.get_Parameter(BuiltInParameter.CURTAINGRID_ANGLE_HORIZ).Set(Math.PI / 6);
        doc.Regenerate();
        return wall;
    });

    /// <summary>Whether every member is inside the crop, and how far the members' middle is from the section plane.</summary>
    static (bool Framed, double OffPlaneMm) Frame(View view, AssemblyInstance assembly)
    {
        var doc = view.Document;
        var corners = assembly.GetMemberIds().Select(id => doc.GetElement(id).get_BoundingBox(null)).Where(b => b is not null)
            .SelectMany(b => new[] { b.Min, b.Max }).ToList();
        var box = view.CropBox;
        var local = corners.Select(box.Transform.Inverse.OfPoint).ToList();
        var framed = local.All(p => p.X >= box.Min.X - 0.01 && p.X <= box.Max.X + 0.01
                                    && p.Y >= box.Min.Y - 0.01 && p.Y <= box.Max.Y + 0.01);
        var middle = new XYZ((corners.Min(p => p.X) + corners.Max(p => p.X)) / 2,
            (corners.Min(p => p.Y) + corners.Max(p => p.Y)) / 2, (corners.Min(p => p.Z) + corners.Max(p => p.Z)) / 2);
        return (framed, Fixtures.Mm(Math.Abs((middle - view.Origin).DotProduct(view.ViewDirection))));
    }

    /// <summary>Deletes like a user who confirms Revit's "this also deletes the views" error.</summary>
    static void UserDeletes(Document doc, ElementId id)
    {
        using var transaction = new Transaction(doc, "user deletes");
        transaction.Start();
        var options = transaction.GetFailureHandlingOptions();
        options.SetFailuresPreprocessor(new Confirm());
        options.SetForcedModalHandling(false);
        options.SetClearAfterRollback(true);
        transaction.SetFailureHandlingOptions(options);
        doc.Delete(id);
        Assert.That(transaction.Commit(), Is.EqualTo(TransactionStatus.Committed));
    }

    class Confirm : IFailuresPreprocessor
    {
        bool _resolved;

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var errors = false;
            foreach (var failure in accessor.GetFailureMessages())
            {
                if (failure.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(failure);
                else
                {
                    errors = true;
                    if (!_resolved) accessor.ResolveFailure(failure);
                }
            }
            if (!errors) return FailureProcessingResult.Continue;
            // Never twice: a failure that stays would loop, and without a rollback show a dialog.
            if (_resolved) return FailureProcessingResult.ProceedWithRollBack;
            _resolved = true;
            return FailureProcessingResult.ProceedWithCommit;
        }
    }

    [Test]
    public void Off_by_default_creates_no_assembly(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);

        var report = Build(doc, Items(doc), ScheduleSettings.Default);

        Assert.That((report.Created, report.ElementsAssembled), Is.EqualTo((1, 0)));
        Assert.That(Assemblies(doc), Is.Empty);
    });

    [Test]
    public void Door_gets_section_and_iso(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc, host: Fixtures.AddWall(doc, angleDegrees: 30));
        var items = Items(doc);

        var report = Build(doc, items);

        Clean(report);
        Assert.That(report.ElementsAssembled, Is.EqualTo(1));
        var assembly = Assemblies(doc).Single();
        Assert.That(assembly.GetMemberIds(), Is.EqualTo(new[] { door.Id }));
        Assert.That(assembly.AssemblyTypeName, Is.EqualTo($"DID-{items[0].Code}"));
        Assert.That(AssemblyViewsOf(doc).Select(v => v.Name),
            Is.EquivalentTo(new[] { $"DID-{items[0].Code} Section", $"DID-{items[0].Code} 3D" }));
        foreach (var view in AssemblyViewsOf(doc))
        {
            Assert.That((view.Scale, view.DetailLevel, view.CropBoxActive),
                Is.EqualTo((25, ViewDetailLevel.Fine, true)), view.Name);
            foreach (var category in new[] { BuiltInCategory.OST_Sections, BuiltInCategory.OST_Viewers, BuiltInCategory.OST_Elev })
                if (view.CanCategoryBeHidden(new ElementId(category)))
                    Assert.That(view.GetCategoryHidden(new ElementId(category)), Is.True, $"{view.Name} {category}");
            Assert.That(Frame(view, assembly).Framed, Is.True, view.Name);
        }
        var section = Section(doc);
        Assert.That(section.GetCategoryHidden(new ElementId(BuiltInCategory.OST_Sections)), Is.True);
        var tangent = ((Line)((LocationCurve)door.Host.Location).Curve).Direction;
        Assert.That(Math.Abs(section.ViewDirection.DotProduct(tangent)), Is.EqualTo(1).Within(0.001));
        Assert.That(Frame(section, assembly).OffPlaneMm, Is.LessThan(100));
    });

    [Test]
    public void Curtain_arc_assembles_panels_and_mullions_only(Application app) =>
        With(app, doc => Curtain(doc, ArcWall(doc, false)));

    [Test]
    public void Curtain_flipped_arc_assembles_panels_and_mullions_only(Application app) =>
        With(app, doc => Curtain(doc, ArcWall(doc, true)));

    [Test]
    public void Curtain_diagonal_grid_assembles_only_parts_with_geometry(Application app) => With(app, doc =>
    {
        var wall = DiagonalWall(doc);
        Assert.That(Parts(wall), Has.Count.LessThan(wall.CurtainGrid.GetPanelIds().Count), "some panels are empty");
        Curtain(doc, wall);
    });

    static void Curtain(Document doc, Wall wall)
    {
        var report = Build(doc, Items(doc));

        Clean(report);
        var assembly = Assemblies(doc).Single();
        Assert.That(assembly.GetMemberIds(), Is.EquivalentTo(Parts(wall)));
        Assert.That(assembly.GetMemberIds().Select(doc.GetElement).OfType<Wall>(), Is.Empty);
        Assert.That(wall.AssemblyInstanceId, Is.EqualTo(ElementId.InvalidElementId));
        Assert.That(report.ElementsAssembled, Is.EqualTo(Parts(wall).Count));
        Assert.That(AssemblyViewsOf(doc), Has.Count.EqualTo(2));
        foreach (var view in AssemblyViewsOf(doc)) Assert.That(Frame(view, assembly).Framed, Is.True, view.Name);
    }

    [Test]
    public void Orientation_follows_interior_setting(Application app)
    {
        foreach (var curtain in new[] { false, true })
        foreach (var interior in new[] { false, true })
            With(app, doc => Orientation(doc, interior, curtain));
    }

    static void Orientation(Document doc, bool interior, bool curtain)
    {
        XYZ exterior;
        if (curtain)
        {
            var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 }, angleDegrees: 30);
            var tangent = ((Line)((LocationCurve)wall.Location).Curve).Direction;
            exterior = XYZ.BasisZ.CrossProduct(tangent);
        }
        else
            exterior = ((Wall)Fixtures.AddDoor(doc, host: Fixtures.AddWall(doc, angleDegrees: 30)).Host).Orientation;

        Build(doc, Items(doc), On with { Interior = interior });

        var transform = Assemblies(doc).Single().GetTransform();
        var front = interior ? -exterior : exterior;
        // An assembly's front elevation looks along +BasisY, so its viewer stands at -BasisY.
        Assert.That(transform.BasisY.DotProduct(-front), Is.EqualTo(1).Within(0.001));
        Assert.That(transform.BasisZ.DotProduct(XYZ.BasisZ), Is.EqualTo(1).Within(0.001));
    }

    [Test]
    public void Rerun_keeps_view_ids_and_sheet_viewport(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Build(doc, items);
        var ids = AssemblyViewsOf(doc).Select(v => v.Id).ToList();
        var assembly = Assemblies(doc).Single().Id;
        var viewports = Fixtures.InTransaction(doc, () =>
        {
            doc.Delete(Sheets(doc));
            var sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
            return ids.Select((id, i) => Viewport.Create(doc, sheet.Id, id, new XYZ(i, 0, 0)).Id).ToList();
        });

        var report = Build(doc, items);

        Assert.That(Warnings(report), Does.Contain("already on sheet"));
        Assert.That((report.Updated, report.ElementsAssembled), Is.EqualTo((1, 0)));
        Assert.That(Assemblies(doc).Single().Id, Is.EqualTo(assembly));
        Assert.That(AssemblyViewsOf(doc).Select(v => v.Id), Is.EqualTo(ids));
        Assert.That(viewports.Select(doc.GetElement), Is.All.Not.Null);
    });

    [Test]
    public void Moved_door_stays_framed(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc);
        var items = Items(doc);
        Build(doc, items);
        // Along the wall, so out of the section plane.
        Fixtures.InTransaction(doc, () => ElementTransformUtils.MoveElement(doc, door.Id, new XYZ(Fixtures.Ft(1500), 0, 0)));

        var report = Build(doc, items);

        var assembly = Assemblies(doc).Single();
        Assert.That(Frame(Iso(doc), assembly).Framed, Is.True);
        var section = Frame(Section(doc), assembly);
        Assert.That(section.Framed, Is.True);
        TestContext.WriteLine($"section off plane {section.OffPlaneMm:0} mm; {Warnings(report)}");
        Assert.That(section.OffPlaneMm < 100 || report.Warnings.Any(w => w.Message.Contains("section")), Is.True,
            "a section that no longer cuts the door must be fixed or reported");
    });

    [Test]
    public void Sample_in_user_assembly_uses_other_instance(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddWall(doc, 12000);
        var door = Fixtures.AddDoor(doc, host: wall, alongMm: 2000);
        var other = Fixtures.AddDoor(doc, host: wall, alongMm: 5000);
        var free = Fixtures.AddDoor(doc, host: wall, alongMm: 9000);
        // Two doors, so that one free door does not match the user's type.
        var users = UserAssembly(doc, door, other);
        var before = State(users);

        var report = Build(doc, Items(doc));

        Clean(report);
        Assert.That(free.AssemblyInstanceId, Is.Not.EqualTo(ElementId.InvalidElementId));
        Assert.That(State(users), Is.EqualTo(before));
        Assert.That(AssemblyViewsOf(doc), Has.Count.EqualTo(2));
    });

    [Test]
    public void All_instances_unavailable_warns_and_keeps_legend(Application app) => With(app, doc =>
    {
        var users = UserAssembly(doc, Fixtures.AddDoor(doc));
        var before = State(users);

        var report = Build(doc, Items(doc));

        Assert.That((report.Created, report.ElementsAssembled), Is.EqualTo((1, 0)));
        Assert.That(report.Warnings.Single().Message, Does.Contain("assembly"));
        Assert.That(Fixtures.Legends(doc), Has.Count.EqualTo(1));
        Assert.That(State(Assemblies(doc).Single()), Is.EqualTo(before));
    });

    [Test]
    public void Identical_to_user_assembly_type_is_refused_with_warning(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddWall(doc, 12000);
        var door = Fixtures.AddDoor(doc, host: wall, alongMm: 2000);
        var twin = Fixtures.AddDoor(doc, host: wall, alongMm: 6000);
        var users = UserAssembly(doc, door);
        Fixtures.InTransaction(doc, () => { users.AssemblyTypeName = "Mine"; });
        Fixtures.InTransaction(doc, () => AssemblyViewUtils.CreateDetailSection(doc, users.Id,
            AssemblyDetailViewOrientation.ElevationFront));
        var before = State(users);

        var report = Build(doc, Items(doc));

        Assert.That(report.Warnings.Single().Message, Does.Contain("Mine"));
        Assert.That(report.ElementsAssembled, Is.Zero);
        Assert.That(twin.AssemblyInstanceId, Is.EqualTo(ElementId.InvalidElementId));
        Assert.That(State(Assemblies(doc).Single()), Is.EqualTo(before));
    });

    [Test]
    public void Identical_to_user_assembly_without_views_is_refused(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddWall(doc, 12000);
        var door = Fixtures.AddDoor(doc, host: wall, alongMm: 2000);
        var twin = Fixtures.AddDoor(doc, host: wall, alongMm: 6000);
        var users = UserAssembly(doc, door);
        var before = State(users);

        var report = Build(doc, Items(doc));

        Assert.That(report.Warnings.Single().Message, Does.Contain("did not make"));
        Assert.That(twin.AssemblyInstanceId, Is.EqualTo(ElementId.InvalidElementId));
        Assert.That(State(Assemblies(doc).Single()), Is.EqualTo(before));
    });

    [Test]
    public void Type_of_a_disassembled_user_assembly_is_gone(Application app) => With(app, doc =>
    {
        // So no type of the user can be left without an assembly and be joined (and renamed) by one of ours.
        var users = UserAssembly(doc, Fixtures.AddDoor(doc));
        var type = users.GetTypeId();
        Fixtures.InTransaction(doc, () => { users.Disassemble(); });

        Assert.That(doc.GetElement(type), Is.Null);
    });

    [Test]
    public void Door_in_model_group_works(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddWall(doc);
        var door = Fixtures.AddDoor(doc, host: wall);
        var group = Fixtures.InTransaction(doc, () => doc.Create.NewGroup(new List<ElementId> { wall.Id, door.Id }));

        var report = Build(doc, Items(doc));

        Clean(report);
        Assert.That(Assemblies(doc).Single().GetMemberIds(), Is.EqualTo(new[] { door.Id }));
        Assert.That(group.GetMemberIds(), Is.EquivalentTo(new[] { wall.Id, door.Id }));
        Assert.That(AssemblyViewsOf(doc), Has.Count.EqualTo(2));
    });

    [Test]
    public void Two_items_one_assembly_type_share_views(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddWall(doc, 12000);
        var door = Fixtures.AddDoor(doc, host: wall, alongMm: 2000);
        var twin = Fixtures.AddDoor(doc, host: wall, alongMm: 6000);
        var item = Items(doc).Single();
        var items = new[]
        {
            item with { GroupKey = "a", Code = "D-A", SampleElementId = door.Id.Value, ElementIds = new[] { door.Id.Value } },
            item with { GroupKey = "b", Code = "D-B", SampleElementId = twin.Id.Value, ElementIds = new[] { twin.Id.Value } }
        };

        // The shared views go on the first item's sheet only.
        Assert.That(Build(doc, items).Warnings.Select(w => w.Code), Is.EqualTo(new[] { "D-B" }));
        var ids = AssemblyViewsOf(doc).Select(v => v.Id).ToList();
        Assert.That(ids, Has.Count.EqualTo(2));
        Assert.That(Assemblies(doc).Select(a => a.AssemblyTypeName), Is.All.EqualTo("DID-D-A"));

        Assert.That(Build(doc, items).Warnings.Select(w => w.Code), Is.EqualTo(new[] { "D-B" }));
        Assert.That(AssemblyViewsOf(doc).Select(v => v.Id), Is.EqualTo(ids));
        Assert.That(Assemblies(doc), Has.Count.EqualTo(2));
    });

    [Test]
    public void Regridded_wall_reuses_assembly_and_adds_new_parts(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 }, rowsMm: new[] { 2100.0 });
        Mullions(wall);
        Build(doc, Items(doc));
        var assembly = Assemblies(doc).Single().Id;
        var ids = AssemblyViewsOf(doc).Select(v => v.Id).ToList();
        var count = Parts(wall).Count;
        Fixtures.InTransaction(doc, () =>
        {
            var line = (Line)((LocationCurve)wall.Location).Curve;
            wall.CurtainGrid.AddGridLine(false, line.GetEndPoint(0) + line.Direction * Fixtures.Ft(2000)
                                                + XYZ.BasisZ * Fixtures.Ft(1500), false);
        });
        Assert.That(Parts(wall).Count, Is.GreaterThan(count));

        var report = Build(doc, Items(doc));

        var after = Assemblies(doc).Single();
        Assert.That(after.Id, Is.EqualTo(assembly));
        Assert.That(after.GetMemberIds(), Is.EquivalentTo(Parts(wall)), Warnings(report));
        Assert.That(report.ElementsAssembled, Is.GreaterThan(0));
        Assert.That(AssemblyViewsOf(doc).Select(v => v.Id), Is.EqualTo(ids));
    });

    [Test]
    public void Deleted_sample_recreates_and_warns(Application app) => With(app, doc =>
    {
        var wall = Fixtures.AddWall(doc, 12000);
        Fixtures.AddDoor(doc, host: wall, alongMm: 2000);
        Fixtures.AddDoor(doc, host: wall, alongMm: 6000);
        Build(doc, Items(doc));
        var sample = Assemblies(doc).Single().GetMemberIds().Single();
        UserDeletes(doc, sample);
        Assert.That(Assemblies(doc), Is.Empty);

        var report = Build(doc, Items(doc));

        Assert.That(report.Warnings.Single().Message, Does.Contain("The section and 3D views are new"));
        Assert.That(Assemblies(doc), Has.Count.EqualTo(1));
        Assert.That(AssemblyViewsOf(doc), Has.Count.EqualTo(2));
        Clean(Build(doc, Items(doc)));
    });

    [Test]
    public void Cancel_leaves_no_assembly(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc);
        var items = Items(doc);

        var report = Build(doc, items, shouldContinue: done => done < items.Count);

        Assert.That((report.Cancelled, report.ElementsAssembled), Is.EqualTo((true, 0)));
        Assert.That(Assemblies(doc), Is.Empty);
        Assert.That(AssemblyViewsOf(doc), Is.Empty);
        Assert.That(door.AssemblyInstanceId, Is.EqualTo(ElementId.InvalidElementId));
    });

    [Test]
    public void SafeDelete_refuses_assembly(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc);
        var assembly = UserAssembly(doc, door);
        var spare = Fixtures.AddWall(doc).Id;

        foreach (var id in new[] { assembly.Id, assembly.GetTypeId() })
            Assert.That(() => Fixtures.InTransaction(doc, () => { SafeDelete.Run(doc, new[] { spare, id }); }),
                Throws.InvalidOperationException);

        Assert.That(new[] { door.Id, assembly.Id, spare }.Select(doc.GetElement), Is.All.Not.Null);
        Fixtures.InTransaction(doc, () => { SafeDelete.Run(doc, new[] { spare }); });
        Assert.That(doc.GetElement(spare), Is.Null);
    });

    [Test]
    public void Remove_deletes_views_and_keeps_members(Application app) => With(app, doc =>
    {
        var window = Fixtures.AddWindow(doc);
        var users = UserAssembly(doc, window);
        Fixtures.InTransaction(doc, () => AssemblyViewUtils.CreateDetailSection(doc, users.Id,
            AssemblyDetailViewOrientation.ElevationFront));
        var before = State(users);
        var door = Fixtures.AddDoor(doc);
        var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 });
        Mullions(wall);
        var parts = Parts(wall);
        Build(doc, Items(doc).Where(i => i.Category != ScheduleCategory.Window).ToList());

        Assert.That(AssemblyRemover.Count(doc), Is.EqualTo((2, 4, 2)), "the user's assembly and view do not count");

        var removed = AssemblyRemover.Remove(doc);

        Assert.That(removed, Is.EqualTo((2, 4, 2)));
        Assert.That(State(Assemblies(doc).Single()), Is.EqualTo(before));
        Assert.That(parts.Append(door.Id).Select(doc.GetElement), Is.All.Not.Null);
    });

    [Test]
    public void Remove_leaves_a_users_copy_and_views(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc);
        Build(doc, Items(doc));
        var own = Assemblies(doc).Single();
        // The trial in Remove invalidates element objects held across it.
        var ownId = own.Id;
        // With its host: a door cannot be copied without one.
        var copyId = Fixtures.InTransaction(doc, () => ElementTransformUtils
            .CopyElements(doc, new[] { door.Host.Id, own.Id }, new XYZ(0, 20, 0))
            .Select(doc.GetElement).OfType<AssemblyInstance>().Single().Id);
        Assert.That(AssemblyIdentity.Role(doc.GetElement(copyId)), Is.Null, "a copy is the user's");
        var mine = Fixtures.InTransaction(doc, () => AssemblyViewUtils.CreateDetailSection(doc, own.Id,
            AssemblyDetailViewOrientation.ElevationFront).Id);
        var kept = new List<string>();

        var removed = AssemblyRemover.Remove(doc, kept);

        // The user's own view on our assembly would go with it, so the assembly stays.
        Assert.That(removed, Is.EqualTo((0, 2, 1)));
        Assert.That(kept, Has.Count.EqualTo(1));
        Assert.That(new[] { ownId, copyId, mine, door.Id }.Select(doc.GetElement), Is.All.Not.Null);

        Fixtures.InTransaction(doc, () => { doc.Delete(mine); });
        Assert.That(AssemblyRemover.Remove(doc), Is.EqualTo((1, 0, 0)));
        Assert.That(Assemblies(doc).Select(a => a.Id), Is.EqualTo(new[] { copyId }));
        Assert.That(doc.GetElement(door.Id), Is.Not.Null);
    });

    [Test]
    public void Remove_keeps_a_view_with_a_user_note(Application app) => With(app, doc =>
        KeepsSection(doc, section => TextNote.Create(doc, section.Id, section.Origin, "mine",
            doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType)).Id));

    [Test]
    public void Remove_keeps_a_view_with_a_callout(Application app) => With(app, doc =>
        KeepsSection(doc, section =>
        {
            // Assembly views cannot be duplicated, so a callout is the view that can hang on one.
            Assert.That(section.CanViewBeDuplicated(ViewDuplicateOption.AsDependent), Is.False);
            var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .First(t => t.ViewFamily == ViewFamily.Detail);
            var box = section.CropBox;
            return ViewSection.CreateCallout(doc, section.Id, type.Id, box.Transform.OfPoint(box.Min),
                box.Transform.OfPoint(new XYZ(box.Max.X, box.Max.Y, box.Min.Z))).Id;
        }));

    static void KeepsSection(Document doc, Func<View, ElementId> userAdds)
    {
        var door = Fixtures.AddDoor(doc);
        Build(doc, Items(doc));
        var assembly = Assemblies(doc).Single().Id;
        var section = Section(doc);
        var added = Fixtures.InTransaction(doc, () => userAdds(section));
        var kept = new List<string>();

        var removed = AssemblyRemover.Remove(doc, kept);

        Assert.That(removed, Is.EqualTo((0, 1, 0)), string.Join(" | ", kept));
        Assert.That(new[] { assembly, section.Id, added, door.Id }.Select(doc.GetElement), Is.All.Not.Null);
        Assert.That(kept.First(), Does.Contain(section.Name).And.Contain("would also delete"));
        // The view, its assembly, and the DID sheet that still shows it.
        Assert.That(kept, Has.Count.EqualTo(3));
        Assert.That(kept.Last(), Does.Contain("Sheet '").And.Contain($"the kept view '{section.Name}'"));
    }

    static (ScheduleItem Old, ScheduleItem New, List<ElementId> Views) Retype(Document doc, Action? before = null)
    {
        var door = Fixtures.AddDoor(doc);
        var old = Items(doc).Single();
        Build(doc, new[] { old });
        var views = AssemblyViewsOf(doc).Select(v => v.Id).ToList();
        before?.Invoke();
        Fixtures.InTransaction(doc, () =>
        {
            var other = (FamilySymbol)door.Symbol.Duplicate("other");
            other.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK).Set("Z9");
            other.Activate();
            door.ChangeTypeId(other.Id);
        });
        return (old, Items(doc).Single(), views);
    }

    [Test]
    public void Reused_for_another_item_takes_its_name_and_warns(Application app) => With(app, doc =>
    {
        var (old, item, views) = Retype(doc);
        Assert.That(item.GroupKey, Is.Not.EqualTo(old.GroupKey));

        var report = Build(doc, new[] { item });

        Assert.That(Warnings(report), Does.Contain($"now show {item.Code}"));
        Assert.That(Assemblies(doc).Single().AssemblyTypeName, Is.EqualTo($"DID-{item.Code}"));
        Assert.That(AssemblyViewsOf(doc).Select(v => v.Id), Is.EqualTo(views));
        Assert.That(AssemblyViewsOf(doc).Select(v => v.Name),
            Is.EquivalentTo(new[] { $"DID-{item.Code} Section", $"DID-{item.Code} 3D" }));
        Assert.That(Warnings(Build(doc, new[] { item })), Does.Not.Contain("now show"));
    });

    [Test]
    public void Reused_for_another_item_keeps_names_the_user_gave(Application app) => With(app, doc =>
    {
        var (_, item, _) = Retype(doc, () => Fixtures.InTransaction(doc, () =>
        {
            Assemblies(doc).Single().AssemblyTypeName = "DID-front";
            Section(doc).Name = "My section";
        }));

        var report = Build(doc, new[] { item });

        Assert.That(Warnings(report), Does.Contain($"now show {item.Code}"));
        Assert.That(Assemblies(doc).Single().AssemblyTypeName, Is.EqualTo("DID-front"));
        Assert.That(Section(doc).Name, Is.EqualTo("My section"));
        Assert.That(Iso(doc).Name, Is.EqualTo($"DID-{item.Code} 3D"));
    });

    [Test]
    public void Remove_keeps_a_tagged_assembly_and_its_views(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc);
        Build(doc, Items(doc));
        var assembly = Assemblies(doc).Single();
        var (id, name) = (assembly.Id, assembly.AssemblyTypeName);
        var views = AssemblyViewsOf(doc).Select(v => v.Id).ToList();
        Fixtures.LoadSymbol(doc, Fixtures.LibraryFile(@"Annotations\M_Assembly Tag.rfa"));
        var plan = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .First(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.GenLevel?.Id == door.LevelId);
        var tag = Fixtures.InTransaction(doc, () => IndependentTag.Create(doc, plan.Id, new Reference(assembly), false,
            TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, ((LocationPoint)door.Location).Point).Id);
        var kept = new List<string>();

        var removed = AssemblyRemover.Remove(doc, kept);

        Assert.That(removed, Is.EqualTo((0, 0, 0)), string.Join(" | ", kept));
        Assert.That(views.Append(tag).Append(id).Select(doc.GetElement), Is.All.Not.Null);
        Assert.That(kept, Has.Count.EqualTo(2), "the assembly, and the DID sheet that still shows its views");
        Assert.That(kept[0], Does.Contain(name).And.Contain($"id {tag.Value}"));
        Assert.That(kept[1], Does.Contain("Sheet '").And.Contain("the kept view"));

        // Without the tag it goes, also when its views are placed on a sheet.
        Fixtures.InTransaction(doc, () =>
        {
            doc.Delete(tag);
            doc.Delete(Sheets(doc));
            var sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
            foreach (var view in views) Viewport.Create(doc, sheet.Id, view, XYZ.Zero);
        });
        kept.Clear();
        Assert.That(AssemblyRemover.Remove(doc, kept), Is.EqualTo((1, 2, 0)), string.Join(" | ", kept));
        Assert.That(doc.GetElement(door.Id), Is.Not.Null);
    });

    [Test]
    public void V1_legend_updates_after_upgrade(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Build(doc, items, ScheduleSettings.Default);
        var legend = Fixtures.Legends(doc).Single().Id;

        var report = Build(doc, items);

        Clean(report);
        Assert.That((report.Created, report.Updated), Is.EqualTo((0, 1)));
        Assert.That(Fixtures.Legends(doc).Single().Id, Is.EqualTo(legend));
        Assert.That(AssemblyViewsOf(doc), Has.Count.EqualTo(2));
    });

    [Test]
    public void Exports_assembly_previews(Application app) => With(app, doc =>
    {
        var folder = Path.Combine(Fixtures.RepoRoot, ".superpowers", "sdd", "2026-12-08-assembly-views", "previews", "assembly");
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
        var host = Fixtures.AddWall(doc, startMm: new XYZ(0, 8000, 0));
        Fixtures.AddDoor(doc, host: host);
        ArcWall(doc, false);

        Clean(Build(doc, Items(doc)));

        foreach (var view in AssemblyViewsOf(doc))
        {
            var owner = (AssemblyInstance)doc.GetElement(view.AssociatedAssemblyInstanceId);
            var tag = owner.GetMemberIds().Count == 1 ? "door" : "arcwall";
            var options = new ImageExportOptions
            {
                FilePath = Path.Combine(folder, $"{tag}-{(view is View3D ? "3d" : "section")}"),
                ExportRange = ExportRange.SetOfViews, HLRandWFViewsFileType = ImageFileType.PNG,
                ShadowViewsFileType = ImageFileType.PNG, ZoomType = ZoomFitType.FitToPage, PixelSize = 1000
            };
            options.SetViewsAndSheets(new List<ElementId> { view.Id });
            doc.ExportImage(options);
        }
        Assert.That(Directory.GetFiles(folder, "*.png"), Has.Length.EqualTo(4));
    });
}
