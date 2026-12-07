using System.Runtime.CompilerServices;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace DwcSchedule.Revit.Tests;

/// <summary>
/// Throwaway models for the Revit tests. Lengths are millimetres. Every method opens its own transaction
/// unless the caller already has one open.
/// </summary>
internal static class Fixtures
{
    const string Rvt = @"C:\ProgramData\Autodesk\RVT 2026";
    const string Library = Rvt + @"\Libraries\English\US";

    public const string Template = Rvt + @"\Templates\Default_M_ENU.rte";
    public const string DoorFamily = Library + @"\Doors\Commercial\M_Door-Passage-Single-Flush.rfa";
    public const string WindowFamily = Library + @"\Windows\M_Instance-Window-Fixed.rfa";
    public const string CurtainDoorFamily = Library + @"\Doors\M_Door-Curtain-Wall-Single-Glass.rfa";
    public const string CurtainWindowFamily = Library + @"\Windows\M_Curtain Wall-Awning.rfa";
    public const string EmptyPanelFamily = Library + @"\Curtain Wall Panels\M_Empty Panel.rfa";

    public static string RepoRoot { get; } = Path.GetFullPath(Path.Combine(SourceDirectory(), "..", ".."));
    public static string SeedPath => Path.Combine(RepoRoot, "assets", "DID_Seed_R2026.rvt");
    public static string LibraryFile(string relative) => Path.Combine(Library, relative);

    static string SourceDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    public static double Ft(double mm) => mm / 304.8;
    public static double Mm(double ft) => ft * 304.8;
    public static XYZ PointMm(double x, double y, double z = 0) => new(Ft(x), Ft(y), Ft(z));

    public static Document NewProject(Application app) => app.NewProjectDocument(Template);

    public static T InTransaction<T>(Document doc, Func<T> action)
    {
        if (doc.IsModifiable) return action();
        using var transaction = new Transaction(doc, "fixture");
        transaction.Start();
        SuppressDialogs(transaction);
        var result = action();
        if (transaction.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Fixture transaction not committed.");
        return result;
    }

    public static void InTransaction(Document doc, Action action) => InTransaction(doc, () => { action(); return true; });

    /// <summary>Failure messages recorded by <see cref="SuppressDialogs"/>, newest last.</summary>
    public static List<string> Failures { get; } = new();

    /// <summary>
    /// A modal failure dialog would hang the test Revit: record every failure, dismiss warnings, roll back on errors.
    /// Call after <see cref="Transaction.Start()"/>.
    /// </summary>
    public static void SuppressDialogs(Transaction transaction)
    {
        var options = transaction.GetFailureHandlingOptions();
        options.SetFailuresPreprocessor(new Silent());
        options.SetForcedModalHandling(false);
        options.SetClearAfterRollback(true);
        transaction.SetFailureHandlingOptions(options);
    }

    class Silent : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var error = false;
            foreach (var failure in accessor.GetFailureMessages())
            {
                Failures.Add($"{failure.GetSeverity()}: {failure.GetDescriptionText()}");
                if (failure.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(failure);
                else error = true;
            }
            return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }

    class UseDestinationTypes : IDuplicateTypeNamesHandler
    {
        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args) => DuplicateTypeAction.UseDestinationTypes;
    }

    public static List<View> Legends(Document doc) => new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
        .Where(v => v.ViewType == ViewType.Legend && !v.IsTemplate).ToList();

    public static List<Element> LegendComponents(View view) => new FilteredElementCollector(view.Document, view.Id)
        .OfCategory(BuiltInCategory.OST_LegendComponents).ToList();

    /// <summary>
    /// Copies the two seed legends into the project, as is (no cleanup of what the copy drags along, see SpikeTests S1).
    /// The seed file is opened and closed without saving.
    /// </summary>
    public static (View Elevation, View ElevationPlan) ImportSeed(Application app, Document doc)
    {
        var seed = app.OpenDocumentFile(SeedPath);
        try
        {
            var options = new CopyPasteOptions();
            options.SetDuplicateTypeNamesHandler(new UseDestinationTypes());
            var ids = Legends(seed).Select(v => v.Id).ToList();
            var copied = InTransaction(doc, () => ElementTransformUtils.CopyElements(seed, ids, doc, Transform.Identity, options));
            var views = copied.Select(doc.GetElement).OfType<View>().ToList();
            return (views.Single(v => v.Name == "DID_SEED_ELEV"), views.Single(v => v.Name == "DID_SEED_ELEVPLAN"));
        }
        finally { seed.Close(false); }
    }

    public static Family LoadFamily(Document doc, string path) => InTransaction(doc, () =>
    {
        if (doc.LoadFamily(path, out var family)) return family;
        var name = Path.GetFileNameWithoutExtension(path);
        return new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>().Single(f => f.Name == name);
    });

    /// <summary>Loads the family (or finds it) and returns its first type, activated.</summary>
    public static FamilySymbol LoadSymbol(Document doc, string path)
    {
        var family = LoadFamily(doc, path);
        return InTransaction(doc, () =>
        {
            var symbol = family.GetFamilySymbolIds().Select(doc.GetElement).Cast<FamilySymbol>().OrderBy(s => s.Name, StringComparer.Ordinal).First();
            symbol.Activate();
            doc.Regenerate();
            return symbol;
        });
    }

    /// <summary>
    /// The library door with an arched slab added that is 1600 wide and reaches 3200: wider and higher than its Width
    /// and Height parameters, as in a family that draws its arch above the opening.
    /// </summary>
    public static FamilySymbol ArchedDoor(Document doc)
    {
        var folder = Directory.CreateTempSubdirectory("did-arch").FullName;
        var path = Path.Combine(folder, "DID_Test_Arched_Door.rfa");
        var family = doc.Application.OpenDocumentFile(DoorFamily);
        try
        {
            InTransaction(family, () =>
            {
                var profile = new CurveArray();
                profile.Append(Line.CreateBound(PointMm(-800, 0), PointMm(800, 0)));
                profile.Append(Line.CreateBound(PointMm(800, 0), PointMm(800, 0, 2400)));
                profile.Append(Arc.Create(PointMm(800, 0, 2400), PointMm(-800, 0, 2400), PointMm(0, 0, 3200)));
                profile.Append(Line.CreateBound(PointMm(-800, 0, 2400), PointMm(-800, 0)));
                var profiles = new CurveArrArray();
                profiles.Append(profile);
                var plane = SketchPlane.Create(family, Plane.CreateByNormalAndOrigin(XYZ.BasisY, XYZ.Zero));
                family.FamilyCreate.NewExtrusion(true, profiles, plane, Ft(40));
            });
            family.SaveAs(path);
        }
        finally { family.Close(false); }
        return LoadSymbol(doc, path);
    }

    public static Level BaseLevel(Document doc) => new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
        .OrderBy(l => Math.Abs(l.Elevation)).First();

    public static WallType WallTypeOfKind(Document doc, WallKind kind)
    {
        var types = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().Where(t => t.Kind == kind)
            .OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        return types.FirstOrDefault(t => t.Name == "Curtain Wall" || t.Name.StartsWith("Generic - 200", StringComparison.Ordinal)) ?? types.First();
    }

    /// <summary>
    /// Straight wall on the base level, running at the given angle from +X. Without <paramref name="startMm"/> each new wall
    /// starts 5 m further along +Y, so fixture walls do not overlap.
    /// </summary>
    public static Wall AddWall(Document doc, double lengthMm = 6000, double heightMm = 3000, WallType? type = null,
        XYZ? startMm = null, double angleDegrees = 0) => InTransaction(doc, () =>
    {
        var start = startMm == null
            ? PointMm(0, 5000 * new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount())
            : PointMm(startMm.X, startMm.Y, startMm.Z);
        var radians = angleDegrees * Math.PI / 180;
        var end = start + new XYZ(Math.Cos(radians), Math.Sin(radians), 0) * Ft(lengthMm);
        var wall = Wall.Create(doc, Line.CreateBound(start, end), (type ?? WallTypeOfKind(doc, WallKind.Basic)).Id,
            BaseLevel(doc).Id, Ft(heightMm), 0, false, false);
        doc.Regenerate();
        return wall;
    });

    static FamilyInstance Hosted(Document doc, FamilySymbol symbol, Wall host, double alongMm) => InTransaction(doc, () =>
    {
        var line = (Line)((LocationCurve)host.Location).Curve;
        var level = (Level)doc.GetElement(host.LevelId);
        if (!symbol.IsActive) symbol.Activate();
        var point = line.GetEndPoint(0) + line.Direction * Ft(alongMm);
        var instance = doc.Create.NewFamilyInstance(new XYZ(point.X, point.Y, level.Elevation), symbol, host, level, StructuralType.NonStructural);
        doc.Regenerate();
        return instance;
    });

    /// <summary>Door in <paramref name="host"/> (a new 6 m wall when null), centred <paramref name="alongMm"/> from the wall start.</summary>
    public static FamilyInstance AddDoor(Document doc, FamilySymbol? type = null, Wall? host = null, double alongMm = 3000) =>
        Hosted(doc, type ?? LoadSymbol(doc, DoorFamily), host ?? AddWall(doc), alongMm);

    public static FamilyInstance AddWindow(Document doc, FamilySymbol? type = null, Wall? host = null, double alongMm = 3000,
        double sillMm = 900)
    {
        var window = Hosted(doc, type ?? LoadSymbol(doc, WindowFamily), host ?? AddWall(doc), alongMm);
        InTransaction(doc, () =>
        {
            window.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM).Set(Ft(sillMm));
            doc.Regenerate();
        });
        return window;
    }

    /// <summary>Door or window, chosen by the symbol's category.</summary>
    public static FamilyInstance AddDoorOrWindow(Document doc, FamilySymbol symbol) =>
        symbol.Category.BuiltInCategory == BuiltInCategory.OST_Windows ? AddWindow(doc, symbol, sillMm: 900) : AddDoor(doc, symbol);

    /// <summary>
    /// Curtain wall with vertical grid lines at <paramref name="columnsMm"/> (distance from the wall start) and horizontal
    /// grid lines at <paramref name="rowsMm"/> (height above the base).
    /// </summary>
    public static Wall AddCurtainWall(Document doc, double lengthMm = 3000, double heightMm = 3000,
        IReadOnlyList<double>? columnsMm = null, IReadOnlyList<double>? rowsMm = null, XYZ? startMm = null, double angleDegrees = 0)
    {
        var wall = AddWall(doc, lengthMm, heightMm, WallTypeOfKind(doc, WallKind.Curtain), startMm, angleDegrees);
        InTransaction(doc, () =>
        {
            var line = (Line)((LocationCurve)wall.Location).Curve;
            var start = line.GetEndPoint(0);
            // A "U" grid line is horizontal and a "V" grid line vertical (asserted in SpikeTests, S8).
            foreach (var column in columnsMm ?? Array.Empty<double>())
                wall.CurtainGrid.AddGridLine(false, start + line.Direction * Ft(column) + XYZ.BasisZ * Ft(heightMm / 2), false);
            foreach (var row in rowsMm ?? Array.Empty<double>())
                wall.CurtainGrid.AddGridLine(true, start + line.Direction * Ft(lengthMm / 2) + XYZ.BasisZ * Ft(row), false);
            doc.Regenerate();
        });
        return wall;
    }

    /// <summary>
    /// Swaps one curtain panel to another type: a curtain panel/door/window <see cref="FamilySymbol"/>, the empty panel
    /// (<see cref="LoadSymbol"/> of <see cref="EmptyPanelFamily"/>) or a basic <see cref="WallType"/>.
    /// Returns the element Revit reports for the change. Door, window and empty panels keep the panel id; for a wall
    /// type it is the new <see cref="Wall"/>, while the grid keeps a placeholder <see cref="Panel"/> (see FindHostPanel).
    /// </summary>
    public static Element SetPanel(Document doc, Wall curtainWall, ElementId panelId, ElementType type) => InTransaction(doc, () =>
    {
        if (type is FamilySymbol { IsActive: false } symbol) symbol.Activate();
        var panel = doc.GetElement(panelId);
        if (panel.Pinned) panel.Pinned = false;
        var changed = panel.ChangeTypeId(type.Id);
        doc.Regenerate();
        return doc.GetElement(changed == ElementId.InvalidElementId ? panelId : changed);
    });
}
