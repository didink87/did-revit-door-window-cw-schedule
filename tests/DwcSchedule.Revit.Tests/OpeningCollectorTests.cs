using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using DwcSchedule.Core;
using DwcSchedule.Revit.Collect;
using NUnit.Framework;

namespace DwcSchedule.Revit.Tests;

public class OpeningCollectorTests
{
    static void With(Application app, Action<Document> test)
    {
        var doc = Fixtures.NewProject(app);
        try { test(doc); }
        finally { doc.Close(false); }
    }

    static double SizeMm(FamilyInstance instance, BuiltInParameter parameter)
    {
        var own = instance.get_Parameter(parameter);
        return Fixtures.Mm(own is { HasValue: true } && own.AsDouble() > 0 ? own.AsDouble() : instance.Symbol.get_Parameter(parameter).AsDouble());
    }

    static Phase LastPhase(Document doc) => doc.Phases.Cast<Phase>().Last();

    [Test]
    public void Reads_type_sized_door(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc);
        Fixtures.InTransaction(doc, () =>
        {
            door.get_Parameter(BuiltInParameter.ALL_MODEL_MARK).Set("101");
            door.Symbol.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK).Set("P1");
        });

        var result = OpeningCollector.Collect(doc, ScheduleCategory.Door);

        Assert.That(result.Skipped, Is.Empty);
        var item = result.Instances.Single();
        Assert.That(item.ElementId, Is.EqualTo(door.Id.Value));
        Assert.That(item.TypeUid, Is.EqualTo(door.Symbol.UniqueId));
        Assert.That(item.Category, Is.EqualTo(ScheduleCategory.Door));
        Assert.That(item.FamilyName, Is.EqualTo(door.Symbol.FamilyName));
        Assert.That(item.TypeName, Is.EqualTo(door.Symbol.Name));
        Assert.That(item.Mark, Is.EqualTo("101"));
        Assert.That(item.TypeMark, Is.EqualTo("P1"));
        Assert.That(item.WidthMm, Is.GreaterThan(0).And.EqualTo(SizeMm(door, BuiltInParameter.FAMILY_WIDTH_PARAM)).Within(0.5));
        Assert.That(item.HeightMm, Is.GreaterThan(0).And.EqualTo(SizeMm(door, BuiltInParameter.FAMILY_HEIGHT_PARAM)).Within(0.5));
        Assert.That(item.SillMm, Is.EqualTo(0).Within(0.5));
        Assert.That(item.Rooms, Is.Empty);
        Assert.That(item.Layout, Is.Null);
        Assert.That(OpeningCollector.Collect(doc, ScheduleCategory.Window).Instances, Is.Empty);
    });

    [Test]
    public void Reads_instance_sized_window(Application app) => With(app, doc =>
    {
        var window = Fixtures.AddWindow(doc, sillMm: 1100);
        Fixtures.InTransaction(doc, () => { window.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM).Set(Fixtures.Ft(1750)); });

        var item = OpeningCollector.Collect(doc, ScheduleCategory.Window).Instances.Single();

        Assert.That(item.Category, Is.EqualTo(ScheduleCategory.Window));
        Assert.That(item.WidthMm, Is.EqualTo(1750).Within(0.5));
        Assert.That(item.HeightMm, Is.GreaterThan(0));
        Assert.That(item.SillMm, Is.EqualTo(1100).Within(0.5));
    });

    [Test]
    public void Reads_builtin_and_shared_fields(Application app)
    {
        var previous = app.SharedParametersFilename;
        var file = Path.Combine(Path.GetTempPath(), $"DID_Test_Shared_{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(file, "");
            app.SharedParametersFilename = file;
            With(app, doc =>
            {
                var door = Fixtures.AddDoor(doc);
                var group = app.OpenSharedParameterFile().Groups.Create("Test");
                Definition Define(string name) => group.Definitions.Create(new ExternalDefinitionCreationOptions(name, SpecTypeId.String.Text));
                Fixtures.InTransaction(doc, () =>
                {
                    var categories = app.Create.NewCategorySet();
                    categories.Insert(door.Category);
                    doc.ParameterBindings.Insert(Define("DID Instance Note"), app.Create.NewInstanceBinding(categories));
                    doc.ParameterBindings.Insert(Define("DID Type Note"), app.Create.NewTypeBinding(categories));
                    doc.Regenerate();
                    door.LookupParameter("DID Instance Note").Set("left");
                    door.Symbol.LookupParameter("DID Type Note").Set("oak");
                    void Type(BuiltInParameter id, string value) => door.Symbol.get_Parameter(id).Set(value);
                    Type(BuiltInParameter.ALL_MODEL_MODEL, "M-1");
                    Type(BuiltInParameter.ALL_MODEL_MANUFACTURER, "Acme");
                    Type(BuiltInParameter.ALL_MODEL_DESCRIPTION, "Flush door");
                    Type(BuiltInParameter.ALL_MODEL_TYPE_COMMENTS, "Painted");
                    door.Symbol.get_Parameter(BuiltInParameter.ALL_MODEL_COST).Set(1250);
                    // By name: this is what the user sees in the type properties.
                    door.Symbol.LookupParameter("Fire Rating").Set("60 min");
                });

                var fields = OpeningCollector.Collect(doc, ScheduleCategory.Door).Instances.Single().Fields;

                Assert.That(fields["Model"], Is.EqualTo("M-1"));
                Assert.That(fields["Manufacturer"], Is.EqualTo("Acme"));
                Assert.That(fields["Description"], Is.EqualTo("Flush door"));
                Assert.That(fields["TypeComments"], Is.EqualTo("Painted"));
                Assert.That(fields["Cost"], Does.Contain("1250").Or.Contain("1,250"));
                Assert.That(fields["FireRating"], Is.EqualTo("60 min"));
                Assert.That(fields["param:DID Instance Note"], Is.EqualTo("left"));
                Assert.That(fields["param:DID Type Note"], Is.EqualTo("oak"));
            });
        }
        finally
        {
            // The setting is persisted in the user's Revit.ini: put it back.
            app.SharedParametersFilename = previous;
            File.Delete(file);
        }
    }

    [Test]
    public void Reads_rooms_on_both_sides(Application app) => With(app, doc =>
    {
        void Wall(double x0, double y0, double length, double angle) =>
            Fixtures.AddWall(doc, length, startMm: new XYZ(x0, y0, 0), angleDegrees: angle);
        Wall(0, 0, 8000, 0);
        Wall(0, 4000, 8000, 0);
        Wall(0, 0, 4000, 90);
        Wall(8000, 0, 4000, 90);
        var divider = Fixtures.AddWall(doc, 4000, startMm: new XYZ(4000, 0, 0), angleDegrees: 90);
        var door = Fixtures.AddDoor(doc, host: divider, alongMm: 2000);
        var names = Fixtures.InTransaction(doc, () =>
        {
            var rooms = new[] { 2000, 6000 }.Select(x =>
                doc.Create.NewRoom(Fixtures.BaseLevel(doc), new UV(Fixtures.Ft(x), Fixtures.Ft(2000)))).ToList();
            doc.Regenerate();
            return rooms.Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        });
        Assert.That(door.get_FromRoom(LastPhase(doc)), Is.Not.Null);

        var item = OpeningCollector.Collect(doc, ScheduleCategory.Door).Instances.Single();

        Assert.That(item.Rooms, Is.EqualTo(names));
    });

    [Test]
    public void Curtain_panel_door_is_skipped_with_reason(Application app) => With(app, doc =>
    {
        var symbol = Fixtures.LoadSymbol(doc, Fixtures.CurtainDoorFamily);
        var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1500.0 });
        var panel = Fixtures.SetPanel(doc, wall, wall.CurtainGrid.GetPanelIds().First(), symbol);

        var result = OpeningCollector.Collect(doc, ScheduleCategory.Door);

        Assert.That(result.Instances, Is.Empty);
        var skipped = result.Skipped.Single();
        Assert.That(skipped.ElementId, Is.EqualTo(panel.Id.Value));
        Assert.That(skipped.Reason, Is.EqualTo(SkipReason.CurtainPanelHosted));
        Assert.That(skipped.Label, Is.EqualTo($"{symbol.FamilyName}: {symbol.Name}"));
    });

    [Test]
    public void Demolished_is_skipped(Application app) => With(app, doc =>
    {
        var door = Fixtures.AddDoor(doc);
        Fixtures.InTransaction(doc, () => { door.DemolishedPhaseId = LastPhase(doc).Id; });

        var result = OpeningCollector.Collect(doc, ScheduleCategory.Door);

        Assert.That(result.Instances, Is.Empty);
        Assert.That(result.Skipped.Single().Reason, Is.EqualTo(SkipReason.Demolished));
    });

    [Test]
    public void Empty_project_returns_empty(Application app) => With(app, doc =>
    {
        foreach (var category in new[] { ScheduleCategory.Door, ScheduleCategory.Window })
        {
            var result = OpeningCollector.Collect(doc, category);
            Assert.That(result.Instances, Is.Empty);
            Assert.That(result.Skipped, Is.Empty);
        }
    });

    [Test]
    public void Collect_does_not_modify_document(Application app)
    {
        var path = Path.Combine(Path.GetTempPath(), $"DID_Test_Collect_{Guid.NewGuid():N}.rvt");
        try
        {
            With(app, doc =>
            {
                Fixtures.AddDoor(doc);
                Fixtures.AddWindow(doc);
                doc.SaveAs(path);
                Assert.That(doc.IsModified, Is.False);

                Assert.That(OpeningCollector.Collect(doc, ScheduleCategory.Door).Instances, Has.Count.EqualTo(1));
                Assert.That(OpeningCollector.Collect(doc, ScheduleCategory.Window).Instances, Has.Count.EqualTo(1));

                Assert.That(doc.IsModified, Is.False);
            });
        }
        finally { File.Delete(path); }
    }
}
