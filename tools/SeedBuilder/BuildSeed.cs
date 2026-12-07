using System.Runtime.CompilerServices;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using NUnit.Framework;

namespace SeedBuilder;

/// <summary>Builds assets/DID_Seed_R2026.rvt from a Legend view shipped with Revit, then verifies it.</summary>
public class BuildSeed
{
    const string Rvt = @"C:\ProgramData\Autodesk\RVT 2026";
    static readonly string Root = Path.GetFullPath(Path.Combine(SourceDirectory(), "..", ".."));
    // Revit writes the save path and the temp folder into the file, so it is saved from a folder that names nobody.
    // Set TEMP and TMP to a folder under it before starting the run.
    static readonly string Staging = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DIDSeed");
    static readonly string SeedPath = Path.Combine(Root, "assets", "DID_Seed_R2026.rvt");
    static readonly string LogPath = Path.Combine(Root, "TestResults", "seed-log.txt");

    static string SourceDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    static void SaveSeed(Document doc)
    {
        Directory.CreateDirectory(Staging);
        var staged = Path.Combine(Staging, Path.GetFileName(SeedPath));
        doc.SaveAs(staged, new SaveAsOptions { OverwriteExistingFile = true, Compact = true, MaximumBackups = 1 });
        Directory.CreateDirectory(Path.GetDirectoryName(SeedPath)!);
        File.Copy(staged, SeedPath, true);
    }

    static readonly string Template = Path.Combine(Rvt, @"Templates\English\DefaultMetric.rte");
    static readonly string[] Sources =
    {
        Path.Combine(Rvt, @"Templates\English\CommercialGBRENU.rte"),
        @"C:\Program Files\Autodesk\Revit 2026\Samples\Snowdon Towers Sample Architectural.rvt",
    };

    static void Log(string s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        File.AppendAllText(LogPath, s + Environment.NewLine);
    }

    class UseDestination : IDuplicateTypeNamesHandler
    {
        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs a) => DuplicateTypeAction.UseDestinationTypes;
    }

    static CopyPasteOptions Options()
    {
        var o = new CopyPasteOptions();
        o.SetDuplicateTypeNamesHandler(new UseDestination());
        return o;
    }

    static List<View> Legends(Document d) => new FilteredElementCollector(d).OfClass(typeof(View)).Cast<View>()
        .Where(v => v.ViewType == ViewType.Legend && !v.IsTemplate).ToList();

    static List<Element> Components(Document d, View v) =>
        new FilteredElementCollector(d, v.Id).OfCategory(BuiltInCategory.OST_LegendComponents).ToList();

    static void InTransaction(Document d, string name, Action a)
    {
        using var t = new Transaction(d, name);
        t.Start();
        a();
        Assert.That(t.Commit(), Is.EqualTo(TransactionStatus.Committed), name);
    }

    static HashSet<ElementId> TypeIds(Document d) => new FilteredElementCollector(d).WhereElementIsElementType().ToElementIds()
        .Concat(d.Settings.Categories.get_Item(BuiltInCategory.OST_Lines).SubCategories.Cast<Category>().Select(c => c.Id)).ToHashSet();

    static void LogDirections(Document d, View v)
    {
        foreach (var c in Components(d, v))
        {
            var p = c.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW);
            Log($"{v.Name}: direction {p.AsInteger()} '{p.AsValueString()}' y={c.get_BoundingBox(v).Min.Y * 304.8:F0} mm");
        }
    }

    static ElementId BasicWallType(Document d) => new FilteredElementCollector(d).OfClass(typeof(WallType)).Cast<WallType>()
        .First(w => w.Kind == WallKind.Basic).Id;

    [Test, Order(1)]
    public void Build_seed(Application app)
    {
        File.Delete(LogPath);
        foreach (var path in Sources)
        {
            var source = app.OpenDocumentFile(path);
            try
            {
                var candidates = Legends(source).Select(v => (View: v, Count: Components(source, v).Count))
                    .Where(x => x.Count > 0).OrderBy(x => x.Count).ToList();
                Log($"{Path.GetFileName(path)}: {Legends(source).Count} legends, {candidates.Count} with legend components");
                if (candidates.Count == 0) continue;
                Create(app, source, candidates[0].View);
                return;
            }
            finally { source.Close(false); }
        }
        Assert.Fail("No shipped file has a legend view with a legend component.");
    }

    static void Create(Application app, Document source, View sourceView)
    {
        Log($"source view: {sourceView.Name}");
        var doc = app.NewProjectDocument(Template);
        try
        {
            var familiesBefore = new FilteredElementCollector(doc).OfClass(typeof(Family)).ToElementIds().ToHashSet();
            var typesBefore = TypeIds(doc);
            var legendsBefore = Legends(doc).Select(v => v.Id).ToHashSet();
            InTransaction(doc, "copy legend", () =>
                ElementTransformUtils.CopyElements(source, new List<ElementId> { sourceView.Id }, doc, Transform.Identity, Options()));
            var elev = Legends(doc).Single(v => !legendsBefore.Contains(v.Id));
            Log($"S1 components after cross-document view copy: {Components(doc, elev).Count}");
            if (Components(doc, elev).Count == 0)
            {
                var ids = Components(source, sourceView).Take(1).Select(e => e.Id).ToList();
                InTransaction(doc, "copy component", () =>
                    ElementTransformUtils.CopyElements(sourceView, ids, elev, Transform.Identity, Options()));
                Log($"S1 components after view-to-view copy: {Components(doc, elev).Count}");
            }
            var keep = Components(doc, elev).First();

            InTransaction(doc, "strip", () =>
            {
                var others = new FilteredElementCollector(doc, elev.Id).WhereElementIsNotElementType()
                    .Where(e => e.Id != keep.Id && e.Id != elev.Id && e.Category != null && e.OwnerViewId == elev.Id)
                    .Select(e => e.Id).ToList();
                foreach (var id in others)
                    if (doc.GetElement(id) != null) doc.Delete(id);
                keep.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).Set(BasicWallType(doc));
            });

            InTransaction(doc, "purge copied families", () =>
            {
                var added = new FilteredElementCollector(doc).OfClass(typeof(Family)).ToElementIds()
                    .Where(id => !familiesBefore.Contains(id)).ToList();
                Log($"families brought in by copy: {added.Count}");
                foreach (var id in added)
                    if (doc.GetElement(id) != null) doc.Delete(id);
            });

            InTransaction(doc, "purge copied types", () =>
            {
                int deleted = 0, kept = 0;
                var used = keep.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).AsElementId();
                foreach (var id in TypeIds(doc).Where(i => !typesBefore.Contains(i) && i != used).ToList())
                {
                    if (doc.GetElement(id) == null) continue;
                    using var sub = new SubTransaction(doc);
                    sub.Start();
                    try
                    {
                        var removed = doc.Delete(id);
                        if (removed.Contains(keep.Id) || removed.Contains(elev.Id)) { sub.RollBack(); kept++; }
                        else { sub.Commit(); deleted++; }
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException) { sub.RollBack(); kept++; }
                }
                Log($"copied types: {deleted} deleted, {kept} kept; view template: {elev.ViewTemplateId != ElementId.InvalidElementId}");
                elev.ViewTemplateId = ElementId.InvalidElementId;
            });

            InTransaction(doc, "make pair", () =>
            {
                elev.Name = "DID_SEED_ELEV";
                elev.Scale = 50;
                var plan = (View)doc.GetElement(elev.Duplicate(ViewDuplicateOption.WithDetailing));
                plan.Name = "DID_SEED_ELEVPLAN";
                plan.Scale = 50;
                var first = Components(doc, plan).Single();
                var second = doc.GetElement(ElementTransformUtils.CopyElement(doc, first.Id, new XYZ(0, -10, 0)).Single());
                Components(doc, elev).Single().get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW).Set(-7);
                first.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW).Set(-7);
                second.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW).Set(-8);
                doc.Regenerate();
                LogDirections(doc, elev);
                LogDirections(doc, plan);
            });

            SaveSeed(doc);
            Log("saved");
        }
        finally { doc.Close(false); }
    }

    /// <summary>Saves the existing seed again, to drop paths of the machine that built it. Run it alone.</summary>
    [Test, Explicit]
    public void Resave_seed(Application app)
    {
        Directory.CreateDirectory(Staging);
        var input = Path.Combine(Staging, "input.rvt");
        File.Copy(SeedPath, input, true);
        var seed = app.OpenDocumentFile(input);
        try { SaveSeed(seed); }
        finally { seed.Close(false); }
    }

    [Test, Order(2)]
    public void Seed_works_in_a_new_project(Application app)
    {
        var seed = app.OpenDocumentFile(SeedPath);
        var doc = app.NewProjectDocument(Template);
        try
        {
            foreach (var v in Legends(seed)) LogDirections(seed, v);
            var ys = Components(seed, Legends(seed).Single(v => v.Name == "DID_SEED_ELEVPLAN"))
                .Select(c => c.get_BoundingBox((View)seed.GetElement(c.OwnerViewId)).Min.Y).ToList();
            Assert.That(Math.Abs(ys[0] - ys[1]), Is.GreaterThan(1.0), "plan pair is vertically separated");
            var familiesBefore = new FilteredElementCollector(doc).OfClass(typeof(Family)).GetElementCount();
            var typesBefore = TypeIds(doc);
            var names = Legends(seed).Select(v => v.Name).OrderBy(n => n).ToArray();
            Assert.That(names, Is.EqualTo(new[] { "DID_SEED_ELEV", "DID_SEED_ELEVPLAN" }));
            Assert.That(Components(seed, Legends(seed).Single(v => v.Name == "DID_SEED_ELEV")).Count, Is.EqualTo(1));
            Assert.That(Components(seed, Legends(seed).Single(v => v.Name == "DID_SEED_ELEVPLAN")).Count, Is.EqualTo(2));

            InTransaction(doc, "import seed", () =>
                ElementTransformUtils.CopyElements(seed, Legends(seed).Select(v => v.Id).ToList(), doc, Transform.Identity, Options()));
            var elev = Legends(doc).Single(v => v.Name == "DID_SEED_ELEV");
            var plan = Legends(doc).Single(v => v.Name == "DID_SEED_ELEVPLAN");
            Assert.That(Components(doc, elev).Count, Is.EqualTo(1), "elevation component imported");
            Assert.That(Components(doc, plan).Count, Is.EqualTo(2), "plan components imported");

            var newFamilies = new FilteredElementCollector(doc).OfClass(typeof(Family)).GetElementCount() - familiesBefore;
            var newTypes = TypeIds(doc).Where(i => !typesBefore.Contains(i))
                .Select(i => doc.GetElement(i)?.Name ?? Category.GetCategory(doc, i)?.Name).ToList();
            Log($"import into fresh project: {newFamilies} new families, new types: {string.Join("; ", newTypes)}");
            Assert.That(newFamilies, Is.Zero);

            FamilySymbol door = null!;
            InTransaction(doc, "load door", () =>
            {
                doc.LoadFamily(Path.Combine(Rvt, @"Libraries\English\US\Doors\Commercial\M_Door-Passage-Single-Flush.rfa"), out var f);
                door = (FamilySymbol)doc.GetElement(f.GetFamilySymbolIds().First());
                door.Activate();
            });
            var width = door.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM)?.AsDouble() ?? 0;
            var height = door.get_Parameter(BuiltInParameter.FAMILY_HEIGHT_PARAM)?.AsDouble() ?? 0;
            Log($"door nominal mm: {width * 304.8:F0} x {height * 304.8:F0}");

            var comp = Components(doc, elev).Single();
            InTransaction(doc, "retarget", () => comp.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).Set(door.Id));
            foreach (var direction in new[] { -5, -6, -7, -8 })
            {
                using var t = new Transaction(doc, "direction");
                t.Start();
                try
                {
                    var ok = comp.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW).Set(direction);
                    doc.Regenerate();
                    var b = comp.get_BoundingBox(elev);
                    var p = comp.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW);
                    Log($"S3/S4 door view {direction}: set={ok} now={p.AsInteger()} '{p.AsValueString()}' box mm x[{b.Min.X * 304.8:F0},{b.Max.X * 304.8:F0}] y[{b.Min.Y * 304.8:F0},{b.Max.Y * 304.8:F0}]");
                    t.Commit();
                }
                catch (Exception ex) { Log($"S3 door view {direction}: {ex.Message}"); t.RollBack(); }
            }

            var curtain = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().FirstOrDefault(w => w.Kind == WallKind.Curtain);
            if (curtain != null)
            {
                using var t = new Transaction(doc, "curtain");
                t.Start();
                try
                {
                    comp.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).Set(curtain.Id);
                    doc.Regenerate();
                    var p = comp.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW);
                    var b = comp.get_BoundingBox(elev);
                    Log($"S6 curtain wall type accepted, view='{p.AsValueString()}' box={(b == null ? "none" : $"{(b.Max.X - b.Min.X) * 304.8:F0} x {(b.Max.Y - b.Min.Y) * 304.8:F0} mm")}");
                }
                catch (Exception ex) { Log($"S6 curtain wall type: {ex.Message}"); }
                t.RollBack();
            }

            InTransaction(doc, "annotate", () =>
            {
                var a = doc.Create.NewDetailCurve(elev, Line.CreateBound(new XYZ(0, 0, 0), new XYZ(0, 3, 0)));
                var b = doc.Create.NewDetailCurve(elev, Line.CreateBound(new XYZ(4, 0, 0), new XYZ(4, 3, 0)));
                var refs = new ReferenceArray();
                refs.Append(a.GeometryCurve.Reference);
                refs.Append(b.GeometryCurve.Reference);
                var dim = doc.Create.NewDimension(elev, Line.CreateBound(new XYZ(0, 1, 0), new XYZ(4, 1, 0)), refs);
                var type = doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
                TextNote.Create(doc, elev.Id, new XYZ(0, 5, 0), "seed check", type);
                Log($"S5 detail curves, dimension ({dim.Value * 304.8:F0} mm) and text created in legend");
            });
        }
        finally
        {
            doc.Close(false);
            seed.Close(false);
        }
    }
}
