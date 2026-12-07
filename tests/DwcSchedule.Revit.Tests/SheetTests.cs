using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using DwcSchedule.Core;
using DwcSchedule.Revit.Build;
using DwcSchedule.Revit.Collect;
using NUnit.Framework;

namespace DwcSchedule.Revit.Tests;

public class SheetTests
{
    static readonly ScheduleSettings On = ScheduleSettings.Default with { AssemblyViews = true, Scale = 25 };

    /// <summary>A project whose only title block is the given library one (none when null).</summary>
    static void With(Application app, Action<Document> test, string? titleBlock = "A1 metric")
    {
        var doc = Fixtures.NewProject(app);
        try
        {
            var present = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsElementType().ToElementIds();
            Fixtures.InTransaction(doc, () => { if (present.Count > 0) doc.Delete(present); });
            if (titleBlock is not null) Fixtures.LoadSymbol(doc, Fixtures.LibraryFile($@"Titleblocks\{titleBlock}.rfa"));
            test(doc);
        }
        finally { doc.Close(false); }
    }

    static List<ScheduleItem> Items(Document doc) => Grouper.Group(
        OpeningCollector.Collect(doc, ScheduleCategory.Door).Instances
            .Concat(OpeningCollector.Collect(doc, ScheduleCategory.Window).Instances),
        MarkSource.TypeMark).Items.ToList();

    static BuildReport Build(Document doc, IReadOnlyList<ScheduleItem> items, ScheduleSettings? s = null,
        ExistingChoice choice = ExistingChoice.Update, Func<int, bool>? shouldContinue = null)
    {
        var report = ScheduleBuilder.Build(doc, items, s ?? On, Fixtures.SeedPath, _ => choice,
            shouldContinue ?? (_ => true));
        Assert.That(report.Failed, Is.Empty, string.Join(" | ", report.Failed.Select(f => $"{f.Code}: {f.Error}")));
        return report;
    }

    static string Warnings(BuildReport report) => string.Join(" | ", report.Warnings.Select(w => w.Message));

    static List<ViewSheet> Sheets(Document doc) => new FilteredElementCollector(doc).OfClass(typeof(ViewSheet))
        .Cast<ViewSheet>().OrderBy(v => v.Id.Value).ToList();

    static List<Viewport> Viewports(ViewSheet sheet) =>
        sheet.GetAllViewports().Select(id => (Viewport)sheet.Document.GetElement(id)).ToList();

    static List<string> Shown(ViewSheet sheet) =>
        Viewports(sheet).Select(p => ((View)sheet.Document.GetElement(p.ViewId)).Name).ToList();

    static View Named(Document doc, string name) => new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
        .Single(v => v.Name == name);

    static bool Overlap(Outline a, Outline b) =>
        a.MinimumPoint.X < b.MaximumPoint.X && b.MinimumPoint.X < a.MaximumPoint.X
        && a.MinimumPoint.Y < b.MaximumPoint.Y && b.MinimumPoint.Y < a.MaximumPoint.Y;

    static void Apart(ViewSheet sheet)
    {
        var boxes = Viewports(sheet).Select(p => p.GetBoxOutline()).ToList();
        for (var i = 0; i < boxes.Count; i++)
        for (var j = i + 1; j < boxes.Count; j++)
            Assert.That(Overlap(boxes[i], boxes[j]), Is.False, $"{sheet.SheetNumber}: viewports {i} and {j}");
    }

    static void Export(Document doc, ElementId sheet, string name)
    {
        var folder = Path.Combine(Fixtures.RepoRoot, ".superpowers", "sdd", "2026-12-08-assembly-views", "previews", "sheet");
        Directory.CreateDirectory(folder);
        var options = new ImageExportOptions
        {
            FilePath = Path.Combine(folder, name), ExportRange = ExportRange.SetOfViews,
            HLRandWFViewsFileType = ImageFileType.PNG, ShadowViewsFileType = ImageFileType.PNG,
            ZoomType = ZoomFitType.FitToPage, PixelSize = 1800
        };
        options.SetViewsAndSheets(new List<ElementId> { sheet });
        doc.ExportImage(options);
    }

    [Test]
    public void One_sheet_per_type_with_legend_section_and_3d(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        Fixtures.AddWindow(doc);
        var items = Items(doc);

        var report = Build(doc, items);

        Assert.That(report.Warnings, Is.Empty, Warnings(report));
        Assert.That(report.SheetsCreated, Is.EqualTo(2));
        Assert.That(Sheets(doc).Select(v => (v.SheetNumber, v.Name)),
            Is.EquivalentTo(items.Select(i => ($"DID-{i.Code}", $"{i.Category} {i.Code}"))));
        foreach (var item in items)
        {
            var sheet = Sheets(doc).Single(v => v.SheetNumber == $"DID-{item.Code}");
            var legend = LegendIdentity.Find(doc, item.GroupKey)!;
            Assert.That(Shown(sheet), Is.EquivalentTo(new[] { legend.Name, $"DID-{item.Code} Section", $"DID-{item.Code} 3D" }));
            Assert.That(Viewports(sheet).Select(p => ((View)doc.GetElement(p.ViewId)).Scale), Is.All.EqualTo(25));
            Apart(sheet);
            var title = new FilteredElementCollector(doc, sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .Single().get_BoundingBox(sheet);
            // Inside the drawn border, which is some 20 mm in from the paper edge.
            var border = Fixtures.Ft(22);
            foreach (var box in Viewports(sheet).Select(p => p.GetBoxOutline()))
                Assert.That(box.MinimumPoint.X >= title.Min.X + border && box.MaximumPoint.X <= title.Max.X - border
                            && box.MinimumPoint.Y >= title.Min.Y + border && box.MaximumPoint.Y <= title.Max.Y - border, Is.True);
            // The legend carries its own title; Revit's would be written over it.
            var onSheet = Viewports(sheet).Single(p => p.ViewId == legend.Id);
            Assert.That(doc.GetElement(onSheet.GetTypeId()).get_Parameter(BuiltInParameter.VIEWPORT_ATTR_SHOW_LABEL)
                .AsInteger(), Is.Zero);
        }
        Export(doc, Sheets(doc).First().Id, "sheet");
    });

    [Test]
    public void Taken_number_gets_a_suffix(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var item = Items(doc).Single();
        var mine = Fixtures.InTransaction(doc, () =>
        {
            var sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
            sheet.SheetNumber = $"DID-{item.Code}";
            sheet.Name = "Mine";
            return sheet;
        });

        Build(doc, new[] { item });

        Assert.That((mine.SheetNumber, mine.Name, mine.GetAllViewports().Count),
            Is.EqualTo(($"DID-{item.Code}", "Mine", 0)));
        Assert.That(Sheets(doc).Single(v => v.Id != mine.Id).SheetNumber, Is.EqualTo($"DID-{item.Code} (2)"));
    });

    [Test]
    public void Rerun_keeps_moved_viewports_and_adds_only_what_is_missing(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Build(doc, items);
        var sheet = Sheets(doc).Single();
        var shown = Shown(sheet);
        var (moved, removed) = (Viewports(sheet)[0], Viewports(sheet)[1]);
        var at = new XYZ(0.2, 0.2, 0);
        Fixtures.InTransaction(doc, () =>
        {
            moved.SetBoxCenter(at);
            doc.Delete(removed.Id);
        });
        var movedId = moved.Id;

        var report = Build(doc, items);

        Assert.That(report.SheetsCreated, Is.Zero);
        Assert.That(Sheets(doc).Single().Id, Is.EqualTo(sheet.Id));
        Assert.That(Shown(sheet), Is.EquivalentTo(shown));
        Assert.That(((Viewport)doc.GetElement(movedId)).GetBoxCenter().DistanceTo(at), Is.LessThan(0.001));
    });

    [Test]
    public void View_already_on_a_users_sheet_is_skipped_with_a_warning(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Build(doc, items);
        var code = items[0].Code;
        var users = Fixtures.InTransaction(doc, () =>
        {
            doc.Delete(Sheets(doc).Single().Id);
            var sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
            sheet.SheetNumber = "A-9";
            Viewport.Create(doc, sheet.Id, Named(doc, $"DID-{code} Section").Id, XYZ.Zero);
            return sheet;
        });
        var viewport = users.GetAllViewports().Single();

        var report = Build(doc, items);

        Assert.That(report.Warnings.Single().Message, Does.Contain($"DID-{code} Section").And.Contain("A-9"));
        Assert.That(users.GetAllViewports(), Is.EqualTo(new[] { viewport }));
        var own = Sheets(doc).Single(v => v.Id != users.Id);
        Assert.That(Shown(own), Has.Count.EqualTo(2).And.None.EqualTo($"DID-{code} Section"));
    });

    [Test]
    public void Existing_views_without_a_sheet_get_one(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Build(doc, items);
        Fixtures.InTransaction(doc, () => { doc.Delete(Sheets(doc).Single().Id); });

        var report = Build(doc, items);

        Assert.That(report.SheetsCreated, Is.EqualTo(1), Warnings(report));
        Assert.That(Shown(Sheets(doc).Single()), Has.Count.EqualTo(3));
    });

    [Test]
    public void Keep_still_makes_the_sheet_from_existing_views(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Build(doc, items);
        Fixtures.InTransaction(doc, () => { doc.Delete(Sheets(doc).Single().Id); });

        var report = Build(doc, items, choice: ExistingChoice.Keep);

        Assert.That((report.Kept, report.SheetsCreated), Is.EqualTo((1, 1)), Warnings(report));
        Assert.That(Shown(Sheets(doc).Single()), Has.Count.EqualTo(3));
        Assert.That(Fixtures.Legends(doc), Has.Count.EqualTo(1), "the seed legends are gone");
    });

    [Test]
    public void Keep_without_assembly_views_makes_no_sheet(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);
        Build(doc, items, ScheduleSettings.Default);
        Assert.That(Sheets(doc), Is.Empty, "off: no sheet");

        var report = Build(doc, items, choice: ExistingChoice.Keep);

        Assert.That(report.SheetsCreated, Is.Zero);
        Assert.That(Sheets(doc), Is.Empty);
    });

    [Test]
    public void Cancel_leaves_no_sheet(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        var items = Items(doc);

        var report = Build(doc, items, shouldContinue: done => done < items.Count);

        Assert.That((report.Cancelled, report.SheetsCreated), Is.EqualTo((true, 0)));
        Assert.That(Sheets(doc), Is.Empty);
    });

    [Test]
    public void Without_a_title_block_the_sheet_is_still_made(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);

        var report = Build(doc, Items(doc));

        Assert.That(report.Warnings, Is.Empty, Warnings(report));
        var sheet = Sheets(doc).Single();
        Assert.That(Shown(sheet), Has.Count.EqualTo(3));
        Apart(sheet);
    }, titleBlock: null);

    [Test]
    public void A_title_block_too_small_is_warned_about(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);

        var report = Build(doc, Items(doc), On with { Scale = 10 });

        Assert.That(report.Warnings.Single().Message, Does.Contain("title block"));
        Assert.That(Shown(Sheets(doc).Single()), Has.Count.EqualTo(3));
        Apart(Sheets(doc).Single());
    }, titleBlock: "A4 metric");

    [Test]
    public void Remove_deletes_DID_sheets_only(Application app) => With(app, doc =>
    {
        Fixtures.AddDoor(doc);
        Build(doc, Items(doc));
        var own = Sheets(doc).Single().Id;
        var (copy, mine) = Fixtures.InTransaction(doc, () => (
            Sheets(doc).Single().Duplicate(SheetDuplicateOption.DuplicateEmptySheet),
            ViewSheet.Create(doc, ElementId.InvalidElementId).Id));

        Assert.That(AssemblyRemover.Count(doc), Is.EqualTo((1, 2, 1)));
        var kept = new List<string>();
        var removed = AssemblyRemover.Remove(doc, kept);

        Assert.That(removed, Is.EqualTo((1, 2, 1)), string.Join(" | ", kept));
        Assert.That(doc.GetElement(own), Is.Null);
        Assert.That(new[] { copy, mine }.Select(doc.GetElement), Is.All.Not.Null, "a copy is the user's");
        Assert.That(Fixtures.Legends(doc), Has.Count.EqualTo(1));
        Assert.That(AssemblyRemover.Count(doc), Is.EqualTo((0, 0, 0)));
    });

    static void KeepsSheet(Document doc, string reason, Func<ViewSheet, ElementId> userAdds)
    {
        Fixtures.AddDoor(doc);
        Build(doc, Items(doc));
        var sheet = Sheets(doc).Single();
        var (id, number) = (sheet.Id, sheet.SheetNumber);
        var added = Fixtures.InTransaction(doc, () => userAdds(sheet));
        var kept = new List<string>();

        var removed = AssemblyRemover.Remove(doc, kept);

        Assert.That(removed, Is.EqualTo((1, 2, 0)), string.Join(" | ", kept));
        Assert.That(new[] { id, added }.Select(doc.GetElement), Is.All.Not.Null);
        Assert.That(kept.Single(), Does.Contain($"Sheet '{number}' was kept").And.Contain(reason)
            .And.Not.Contain(", "), "only what the user added");
    }

    [Test]
    public void Remove_keeps_a_sheet_with_a_user_note(Application app) => With(app, doc =>
        KeepsSheet(doc, "Text Notes", sheet => TextNote.Create(doc, sheet.Id, XYZ.Zero, "mine",
            doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType)).Id));

    [Test]
    public void Remove_keeps_a_sheet_with_a_user_viewport(Application app) => With(app, doc =>
        KeepsSheet(doc, "Viewports", sheet =>
        {
            var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .First(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            var view = View3D.CreateIsometric(doc, type.Id);
            doc.Regenerate();
            return Viewport.Create(doc, sheet.Id, view.Id, XYZ.Zero).Id;
        }));

    [Test]
    public void Remove_keeps_a_sheet_with_a_user_schedule(Application app) => With(app, doc =>
        KeepsSheet(doc, "Schedule Graphics", sheet =>
        {
            var schedule = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_Doors));
            schedule.Definition.AddField(schedule.Definition.GetSchedulableFields().First());
            return ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, XYZ.Zero).Id;
        }));

    [Test]
    public void Remove_keeps_a_sheet_with_a_revision(Application app) => With(app, doc =>
        KeepsSheet(doc, "revisions", sheet =>
        {
            var revision = Revision.Create(doc).Id;
            sheet.SetAdditionalRevisionIds(new List<ElementId> { revision });
            return revision;
        }));
}
