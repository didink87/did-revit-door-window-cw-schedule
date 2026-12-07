using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using NUnit.Framework;

namespace DwcSchedule.Revit.Tests;

/// <summary>
/// Throwaway probes: can assembly views serve the schedule? Nothing is asserted; every result goes to
/// TestResults/assembly-spike-log.txt, views to .superpowers/sdd/assembly-spike.
/// </summary>
[NUnit.Framework.Explicit("Throwaway spike, about 25 minutes")]
public class AssemblySpikeTests
{
    static string PngFolder => Path.Combine(Fixtures.RepoRoot, ".superpowers", "sdd", "assembly-spike");

    static void Log(string text)
    {
        var folder = Path.Combine(Fixtures.RepoRoot, "TestResults");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "assembly-spike-log.txt"), text + Environment.NewLine);
    }

    static bool Probe(string id, Action action)
    {
        Fixtures.Failures.Clear();
        try
        {
            action();
            Log($"PASS {id}");
            foreach (var f in Fixtures.Failures.Distinct()) Log($"     {f}");
            return true;
        }
        catch (Exception e)
        {
            Log($"FAIL {id}: {e.GetType().Name}: {e.Message.Replace("\r", "").Replace("\n", " ")}");
            foreach (var f in Fixtures.Failures.Distinct()) Log($"     {f}");
            return false;
        }
    }

    static void With(Application app, string name, Action<Document> test)
    {
        Log($"=== {name}");
        var doc = Fixtures.NewProject(app);
        try { Probe(name + " (whole test)", () => test(doc)); }
        finally { doc.Close(false); }
    }

    static T Tx<T>(Document doc, Func<T> f) => Fixtures.InTransaction(doc, f);
    static void Tx(Document doc, Action a) => Fixtures.InTransaction(doc, a);

    static string Name(Document doc, ElementId id)
    {
        var e = doc.GetElement(id);
        return e == null ? $"{id}:<gone>" : $"{id}:{e.Category?.Name ?? e.GetType().Name}";
    }

    static string Summary(Document doc, IEnumerable<ElementId> ids) => string.Join(", ", ids.Select(doc.GetElement)
        .GroupBy(e => e == null ? "<gone>" : e.Category?.Name ?? e.GetType().Name).OrderBy(g => g.Key).Select(g => $"{g.Key} x{g.Count()}"));

    static string V(XYZ p) => FormattableString.Invariant($"({p.X:F2},{p.Y:F2},{p.Z:F2})");

    static AssemblyInstance? Assemble(Document doc, string id, ElementId category, params ElementId[] members)
    {
        AssemblyInstance? assembly = null;
        Probe(id, () =>
        {
            var list = members.ToList();
            Log($"  [{id}] AreElementsValid={AssemblyInstance.AreElementsValidForAssembly(doc, list, ElementId.InvalidElementId)}" +
                $" namingValid={AssemblyInstance.IsValidNamingCategory(doc, category, list)} passed: {Summary(doc, list)}");
            assembly = Tx(doc, () => AssemblyInstance.Create(doc, list, category));
            Log($"  [{id}] type={assembly.GetTypeId()} '{assembly.AssemblyTypeName}' members: {Summary(doc, assembly.GetMemberIds())}" +
                $" allowsViews={assembly.AllowsAssemblyViewCreation()}");
        });
        return assembly is { IsValidObject: true } ? assembly : null;
    }

    static ElementId Cat(Element e) => e.Category.Id;

    static ElementId[] CurtainAll(Wall w) => new[] { w.Id }.Concat(w.CurtainGrid.GetPanelIds()).Concat(w.CurtainGrid.GetMullionIds()).ToArray();

    static void Mullions(Document doc, Wall wall) => Tx(doc, () =>
    {
        var type = new FilteredElementCollector(doc).OfClass(typeof(MullionType)).Cast<MullionType>()
            .OrderBy(m => m.Name.Contains("50 x 150") ? 0 : m.Name.Contains("Rectangular") ? 1 : 2).ThenBy(m => m.Name).First();
        Log($"  mullion type '{type.FamilyName} : {type.Name}'");
        var grid = wall.CurtainGrid;
        foreach (var line in grid.GetUGridLineIds().Concat(grid.GetVGridLineIds()).Select(doc.GetElement).Cast<CurtainGridLine>())
            line.AddMullions(line.AllSegmentCurves.Cast<Curve>().First(), type, false);
        doc.Regenerate();
    });

    static Wall ArcCurtain(Document doc) => Tx(doc, () =>
    {
        var arc = Arc.Create(Fixtures.PointMm(0, 0), Fixtures.PointMm(4000, 0), Fixtures.PointMm(2000, 1200));
        var wall = Wall.Create(doc, arc, Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Id, Fixtures.BaseLevel(doc).Id,
            Fixtures.Ft(3000), 0, false, false);
        doc.Regenerate();
        var length = arc.Length;
        foreach (var t in new[] { 0.25, 0.5, 0.75 })
            wall.CurtainGrid.AddGridLine(false, arc.Evaluate(t, true) + XYZ.BasisZ * Fixtures.Ft(1500), false);
        wall.CurtainGrid.AddGridLine(true, arc.Evaluate(0.5, true) + XYZ.BasisZ * Fixtures.Ft(2100), false);
        doc.Regenerate();
        return wall;
    });

    static Dictionary<string, View> Views(Document doc, AssemblyInstance assembly, string tag)
    {
        var views = new Dictionary<string, View>();
        var wanted = new AssemblyDetailViewOrientation?[]
        {
            AssemblyDetailViewOrientation.HorizontalDetail, AssemblyDetailViewOrientation.ElevationTop,
            AssemblyDetailViewOrientation.ElevationFront, AssemblyDetailViewOrientation.DetailSectionA,
            AssemblyDetailViewOrientation.DetailSectionB, null,
        };
        foreach (var o in wanted)
            Probe($"{tag} view {o?.ToString() ?? "3D"}", () =>
            {
                var view = Tx(doc, () =>
                {
                    View v = o == null
                        ? AssemblyViewUtils.Create3DOrthographic(doc, assembly.Id)
                        : AssemblyViewUtils.CreateDetailSection(doc, assembly.Id, o.Value);
                    v.DetailLevel = ViewDetailLevel.Fine;
                    return v;
                });
                views[o?.ToString() ?? "3D"] = view;
                var seen = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                    .Where(e => e.Category != null).Select(e => e.Id).ToList();
                Log($"  {tag} {o?.ToString() ?? "3D"}: {view.ViewType} dir={V(view.ViewDirection)} up={V(view.UpDirection)} scale={view.Scale}" +
                    $" assemblyView={view.IsAssemblyView} sees: {Summary(doc, seen)}");
                if (view is ViewSection)
                {
                    var box = view.CropBox;
                    var origin = box.Transform.Origin;
                    Log($"    crop origin={V(origin)} min={V(box.Min)} max={V(box.Max)} (ft)");
                }
            });
        return views;
    }

    static void Export(Document doc, string tag, Dictionary<string, View> views)
    {
        foreach (var (o, view) in views)
            Png(doc, $"{tag}-{o}", view);
    }

    static void Png(Document doc, string name, View view) => Probe($"png {name}", () =>
    {
        Directory.CreateDirectory(PngFolder);
        var options = new ImageExportOptions
        {
            FilePath = Path.Combine(PngFolder, name), ExportRange = ExportRange.SetOfViews,
            HLRandWFViewsFileType = ImageFileType.PNG, ShadowViewsFileType = ImageFileType.PNG,
            ZoomType = ZoomFitType.FitToPage, PixelSize = 1000,
        };
        options.SetViewsAndSheets(new List<ElementId> { view.Id });
        doc.ExportImage(options);
    });

    // ---------- Q1

    [Test]
    public void A1_door_window_identical(Application app) => With(app, "Q1 door/window", doc =>
    {
        var door = Fixtures.AddDoor(doc);
        var wallCategory = new ElementId(BuiltInCategory.OST_Walls);
        Log($"  naming Walls for a lone door valid={AssemblyInstance.IsValidNamingCategory(doc, wallCategory, new List<ElementId> { door.Id })}");
        var a1 = Assemble(doc, "wall-hosted door", Cat(door), door.Id);
        Assemble(doc, "element already in an assembly", Cat(door), door.Id);
        var window = Fixtures.AddWindow(doc);
        var w1 = Assemble(doc, "window", Cat(window), window.Id);

        var door2 = Fixtures.AddDoor(doc);
        var a2 = Assemble(doc, "identical second door", Cat(door2), door2.Id);
        var window2 = Fixtures.AddWindow(doc, sillMm: 1200);
        var w2 = Assemble(doc, "window with other sill", Cat(window2), window2.Id);
        Log($"  after commit: door types {a1!.GetTypeId()} / {a2!.GetTypeId()} same={a1.GetTypeId() == a2.GetTypeId()};" +
            $" window types same={w1!.GetTypeId() == w2!.GetTypeId()}");

        Probe("views on first of two identical", () => Tx(doc, () =>
            AssemblyViewUtils.CreateDetailSection(doc, a1.Id, AssemblyDetailViewOrientation.ElevationFront)));
        Log($"  second instance allowsViews={a2.AllowsAssemblyViewCreation()}");
        Probe("views on second identical instance", () => Tx(doc, () =>
            AssemblyViewUtils.CreateDetailSection(doc, a2.Id, AssemblyDetailViewOrientation.ElevationFront)));
        Probe("rename second identical assembly type", () => Tx(doc, () => a2.AssemblyTypeName = "D-OTHER"));
        Log($"  names now '{a1.AssemblyTypeName}' / '{a2.AssemblyTypeName}'");
    });

    [Test]
    public void A2_curtain_walls(Application app) => With(app, "Q1 curtain", doc =>
    {
        var straight = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0, 2000 }, rowsMm: new[] { 2100.0 });
        Mullions(doc, straight);
        Log($"  straight grid: panels {straight.CurtainGrid.GetPanelIds().Count} mullions {straight.CurtainGrid.GetMullionIds().Count}");
        var only = Assemble(doc, "curtain straight, wall only", Cat(straight), straight.Id);
        if (only != null)
        {
            Probe("add panel+mullions to wall-only assembly", () => Tx(doc, () =>
                only.AddMemberIds(CurtainAll(straight).Skip(1).ToList())));
            Log($"  after add: {Summary(doc, only.GetMemberIds())}");
            Tx(doc, () => only.Disassemble());
        }
        var full = Assemble(doc, "curtain straight, wall+panels+mullions", Cat(straight), CurtainAll(straight));
        if (full != null) Tx(doc, () => full.Disassemble());
        Assemble(doc, "curtain mullions/panels without the wall", new ElementId(BuiltInCategory.OST_CurtainWallPanels),
            straight.CurtainGrid.GetPanelIds().ToArray());

        var arc = ArcCurtain(doc);
        Mullions(doc, arc);
        Assemble(doc, "curtain arc, wall only", Cat(arc), arc.Id);

        var diagonal = Tx(doc, () =>
        {
            var type = (WallType)Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Duplicate("diag");
            foreach (var (p, v) in new[] { (BuiltInParameter.SPACING_LAYOUT_VERT, 1), (BuiltInParameter.SPACING_LAYOUT_HORIZ, 1) })
                type.get_Parameter(p).Set(v);
            type.get_Parameter(BuiltInParameter.SPACING_LENGTH_VERT).Set(Fixtures.Ft(1000));
            type.get_Parameter(BuiltInParameter.SPACING_LENGTH_HORIZ).Set(Fixtures.Ft(1000));
            var wall = Fixtures.AddWall(doc, 3000, 3000, type);
            wall.get_Parameter(BuiltInParameter.CURTAINGRID_ANGLE_VERT).Set(Math.PI / 6);
            wall.get_Parameter(BuiltInParameter.CURTAINGRID_ANGLE_HORIZ).Set(Math.PI / 6);
            doc.Regenerate();
            return wall;
        });
        Log($"  diagonal: panels {diagonal.CurtainGrid.GetPanelIds().Count}, angle1={diagonal.CurtainGrid.Grid1Angle:F3}");
        var diag = Assemble(doc, "curtain diagonal grid, wall only", Cat(diagonal), diagonal.Id);
        if (diag != null) Export(doc, "cwdiag", Views(doc, diag, "cwdiag"));

        var profile = Tx(doc, () =>
        {
            XYZ P(double x, double z) => Fixtures.PointMm(x, 20000, z);
            var points = new[] { P(0, 0), P(4000, 0), P(4000, 2000), P(2000, 3500), P(0, 3000) };
            var curves = points.Select((p, i) => (Curve)Line.CreateBound(p, points[(i + 1) % points.Length])).ToList();
            var wall = Wall.Create(doc, curves, Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Id, Fixtures.BaseLevel(doc).Id, false);
            doc.Regenerate();
            wall.CurtainGrid.AddGridLine(false, P(2000, 1500), false);
            doc.Regenerate();
            return wall;
        });
        var prof = Assemble(doc, "curtain edited profile, wall only", Cat(profile), profile.Id);
        if (prof != null) Export(doc, "cwprofile", Views(doc, prof, "cwprofile"));
    });

    [Test]
    public void A3_curtain_panel_door_window(Application app) => With(app, "Q1 curtain panel door/window", doc =>
    {
        foreach (var (family, tag) in new[] { (Fixtures.CurtainDoorFamily, "panel-door"), (Fixtures.CurtainWindowFamily, "panel-window") })
        {
            var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0, 2000 }, rowsMm: new[] { 2100.0 });
            var panel = Fixtures.SetPanel(doc, wall, wall.CurtainGrid.GetPanelIds().First(), Fixtures.LoadSymbol(doc, family));
            var assembly = Assemble(doc, tag, Cat(panel), panel.Id);
            if (assembly != null) Export(doc, tag, Views(doc, assembly, tag));
            Assemble(doc, tag + ": host curtain wall afterwards", Cat(wall), wall.Id);
        }
    });

    [Test]
    public void A4_group_and_nested(Application app) => With(app, "Q1 group/nested", doc =>
    {
        var wall = Fixtures.AddWall(doc);
        var door = Fixtures.AddDoor(doc, host: wall);
        var group = Tx(doc, () => doc.Create.NewGroup(new List<ElementId> { wall.Id, door.Id }));
        var member = group.GetMemberIds().Select(doc.GetElement).OfType<FamilyInstance>().First();
        Assemble(doc, "door inside a model group", Cat(member), member.Id);
        Assemble(doc, "the model group itself", Cat(member), group.Id);

        var temp = Path.Combine(Path.GetTempPath(), "dwc-assembly-spike");
        Directory.CreateDirectory(temp);
        FamilyInstance? outer = null;
        Probe("build shared nested door family", () =>
        {
            var save = new SaveAsOptions { OverwriteExistingFile = true };
            var childPath = Path.Combine(temp, "SpikeChildDoor.rfa");
            var child = app.OpenDocumentFile(Fixtures.DoorFamily);
            Tx(child, () => child.OwnerFamily.get_Parameter(BuiltInParameter.FAMILY_SHARED).Set(1));
            child.SaveAs(childPath, save);
            child.Close(false);
            var parent = app.OpenDocumentFile(Fixtures.DoorFamily);
            try
            {
                var symbol = Fixtures.LoadSymbol(parent, childPath);
                Tx(parent, () =>
                {
                    var host = new FilteredElementCollector(parent).OfClass(typeof(Wall)).Cast<Wall>().First();
                    parent.FamilyCreate.NewFamilyInstance(Fixtures.PointMm(1100, 0), symbol, host, StructuralType.NonStructural);
                });
                parent.SaveAs(Path.Combine(temp, "SpikeParentDoor.rfa"), save);
            }
            finally { parent.Close(false); }
            outer = Fixtures.AddDoor(doc, Fixtures.LoadSymbol(doc, Path.Combine(temp, "SpikeParentDoor.rfa")));
        });
        if (outer == null) return;
        var subs = outer.GetSubComponentIds();
        Log($"  sub components: {Summary(doc, subs)}");
        if (subs.Count == 0) return;
        Assemble(doc, "shared nested door alone", Cat(outer), subs.First());
        var parentAssembly = Assemble(doc, "outer door with shared nested", Cat(outer), outer.Id);
        if (parentAssembly != null) Log($"  nested sub is member={parentAssembly.IsMember(subs.First())} " +
            $"subAssemblyId={doc.GetElement(subs.First()).AssemblyInstanceId}");
    });

    [Test]
    public void A5_design_option_sample(Application app)
    {
        Log("=== Q1 design option (temp copy of Autodesk samples)");
        foreach (var name in new[] { "Snowdon Towers Sample Architectural.rvt" })
        {
            var copy = Path.Combine(Path.GetTempPath(), "dwc-option-sample.rvt");
            Probe($"design option in {name}", () =>
            {
                File.Copy(Path.Combine(@"C:\Program Files\Autodesk\Revit 2026\Samples", name), copy, true);
                new FileInfo(copy).IsReadOnly = false;
                var doc = app.OpenDocumentFile(copy);
                try
                {
                    var options = new FilteredElementCollector(doc).OfClass(typeof(DesignOption)).ToElements();
                    Log($"  design options: {options.Count}");
                    var inOption = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<Element>()
                        .Concat(new FilteredElementCollector(doc).OfClass(typeof(Wall)))
                        .Where(e => e.DesignOption != null && e.Category != null && e.GroupId == ElementId.InvalidElementId).ToList();
                    Log($"  walls/instances in options: {inOption.Count}");
                    foreach (var element in inOption.GroupBy(e => (e.Category.Name, e.DesignOption.IsPrimary)).Select(g => g.First()).Take(8))
                        Assemble(doc, $"in option (primary={element.DesignOption.IsPrimary}) {element.Category.Name}", Cat(element), element.Id);
                }
                finally { doc.Close(false); }
            });
        }
    }

    // ---------- Q2

    [Test]
    public void B1_views_door_window(Application app) => With(app, "Q2 door/window views", doc =>
    {
        foreach (var (element, tag) in new[] { (Fixtures.AddDoor(doc), "door"), (Fixtures.AddWindow(doc), "window") })
        {
            var assembly = Assemble(doc, tag, Cat(element), element.Id)!;
            var views = Views(doc, assembly, tag);
            Export(doc, tag, views);
            foreach (var (o, view) in views.Where(p => p.Key != "3D"))
                Log($"  {tag} {o}: host wall in view={new FilteredElementCollector(doc, view.Id).ToElementIds().Contains(element.Host.Id)}");
            var plan = views["HorizontalDetail"];
            Probe($"{tag} set scale", () => Tx(doc, () => plan.Scale = 25));
            Probe($"{tag} set detail level", () => Tx(doc, () => plan.DetailLevel = ViewDetailLevel.Medium));
            Probe($"{tag} set crop active/visible", () => Tx(doc, () => { plan.CropBoxActive = true; plan.CropBoxVisible = false; }));
            Probe($"{tag} set crop box", () => Tx(doc, () =>
            {
                var box = plan.CropBox;
                var pad = new XYZ(1, 1, 0);
                box.Min -= pad;
                box.Max += pad;
                plan.CropBox = box;
            }));
            Probe($"{tag} set annotation crop", () => Tx(doc, () =>
            {
                var p = plan.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
                if (!p.Set(1)) throw new InvalidOperationException("Set returned false");
            }));
            Log($"  {tag} scale={plan.Scale} detail={plan.DetailLevel}");
            Png(doc, $"{tag}-HorizontalDetail-widecrop", plan);

            Probe($"{tag} unhide host: add host wall to assembly", () => Tx(doc, () =>
                assembly.AddMemberIds(new List<ElementId> { element.Host.Id })));
            if (assembly.IsMember(element.Host.Id))
            {
                Png(doc, $"{tag}-withhost-plan", plan);
                Png(doc, $"{tag}-withhost-sectionA", views["DetailSectionA"]);
            }
        }
    });

    [Test]
    public void B2_views_curtain(Application app) => With(app, "Q2 curtain views", doc =>
    {
        foreach (var (wall, tag) in new[]
                 {
                     (Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0, 2000 }, rowsMm: new[] { 2100.0 }, startMm: new XYZ(0, 10000, 0)), "cwstraight"),
                     (ArcCurtain(doc), "cwarc"),
                 })
        {
            Mullions(doc, wall);
            var assembly = Assemble(doc, tag, Cat(wall), wall.Id)!;
            var views = Views(doc, assembly, tag);
            Export(doc, tag, views);
        }
    });

    // ---------- Q3

    [Test]
    public void C_orientation(Application app) => With(app, "Q3 orientation", doc =>
    {
        var cases = new List<(string, Element, Wall)>();
        void Door(string tag, double angle, bool flip, double y)
        {
            var wall = Fixtures.AddWall(doc, startMm: new XYZ(0, y, 0), angleDegrees: angle);
            if (flip) Tx(doc, () => { wall.Flip(); doc.Regenerate(); });
            var line = (Line)((LocationCurve)wall.Location).Curve;
            var door = Tx(doc, () =>
            {
                var symbol = Fixtures.LoadSymbol(doc, Fixtures.DoorFamily);
                var d = doc.Create.NewFamilyInstance(line.Evaluate(0.5, true), symbol, wall, (Level)doc.GetElement(wall.LevelId),
                    StructuralType.NonStructural);
                doc.Regenerate();
                return d;
            });
            cases.Add((tag, door, wall));
        }
        Door("straight", 0, false, 0);
        Door("flipped", 0, true, 8000);
        Door("rot30", 30, false, 16000);
        var arc = ArcCurtain(doc);
        Mullions(doc, arc);
        cases.Add(("arc", arc, arc));
        var diag = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 }, startMm: new XYZ(10000, 30000, 0), angleDegrees: 45);
        cases.Add(("cw45", diag, diag));

        foreach (var (tag, element, wall) in cases)
        {
            var assembly = Assemble(doc, tag, Cat(element), element.Id)!;
            View Front() => Tx(doc, () => (View)AssemblyViewUtils.CreateDetailSection(doc, assembly.Id, AssemblyDetailViewOrientation.ElevationFront));
            var t0 = assembly.GetTransform();
            var before = Front();
            XYZ orientation = XYZ.Zero;
            Probe($"{tag} Wall.Orientation", () => orientation = wall.Orientation);
            if (wall.Location is LocationCurve { Curve: Arc curve })
            {
                var mid = curve.ComputeDerivatives(0.5, true);
                var radial = (mid.Origin - curve.Center).Normalize();
                Log($"  arc mid radial={V(radial)} tangent={V(mid.BasisX.Normalize())}");
                if (orientation.IsZeroLength()) orientation = wall.Flipped ? -radial : radial;
            }
            Log($"  {tag}: default transform X={V(t0.BasisX)} Y={V(t0.BasisY)} wallOrientation={V(orientation)} frontDir={V(before.ViewDirection)}" +
                $" dot={before.ViewDirection.DotProduct(orientation):F2}");
            Probe($"{tag} SetTransform", () => Tx(doc, () =>
            {
                var t = Transform.Identity;
                t.Origin = t0.Origin;
                t.BasisZ = XYZ.BasisZ;
                t.BasisY = -orientation;
                t.BasisX = t.BasisY.CrossProduct(t.BasisZ);
                assembly.SetTransform(t);
            }));
            Log($"  {tag}: existing front view after SetTransform dir={V(before.ViewDirection)} dot={before.ViewDirection.DotProduct(orientation):F2}");
            Probe($"{tag} front after SetTransform", () =>
            {
                Tx(doc, () => doc.Delete(before.Id));
                var after = Front();
                Log($"  {tag}: new front view dir={V(after.ViewDirection)} dot={after.ViewDirection.DotProduct(orientation):F2}");
                Png(doc, $"orient-{tag}-front", after);
            });
        }
    });

    // ---------- Q4

    [Test]
    public void D_sheet_with_legend(Application app) => With(app, "Q4 sheet", doc =>
    {
        var (legend, _) = Fixtures.ImportSeed(app, doc);
        var door = Fixtures.AddDoor(doc);
        var assembly = Assemble(doc, "door", Cat(door), door.Id)!;
        var views = Views(doc, assembly, "sheet-door");
        var titleBlock = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsElementType()
            .FirstElementId();
        var sheet = Tx(doc, () => ViewSheet.Create(doc, titleBlock));
        var i = 0;
        foreach (var view in views.Values.Prepend(legend))
        {
            var point = new XYZ(0.3 + 0.55 * (i % 4), 0.4 + 0.6 * (i / 4), 0);
            i++;
            Probe($"normal sheet <- {view.ViewType} {view.Name}", () =>
            {
                Log($"  CanAddViewToSheet={Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id)}");
                Tx(doc, () => Viewport.Create(doc, sheet.Id, view.Id, point));
            });
        }
        Png(doc, "sheet-normal-with-legend", sheet);
        Probe("assembly sheet <- legend", () =>
        {
            var assemblySheet = Tx(doc, () => AssemblyViewUtils.CreateSheet(doc, assembly.Id, titleBlock));
            Log($"  assembly sheet CanAdd legend={Viewport.CanAddViewToSheet(doc, assemblySheet.Id, legend.Id)}");
        });
    });

    // ---------- Q5

    static Dictionary<string, string> Snapshot(Element e)
    {
        var values = e.Parameters.Cast<Parameter>().GroupBy(p => p.Definition.Name)
            .ToDictionary(g => g.Key, g => string.Join("|", g.Select(p => p.AsValueString() ?? p.AsString() ?? "")));
        values["<GroupId>"] = e.GroupId.ToString();
        values["<AssemblyInstanceId>"] = e.AssemblyInstanceId.ToString();
        values["<Pinned>"] = e.Pinned.ToString();
        var box = e.get_BoundingBox(null);
        values["<bbox>"] = box == null ? "" : V(box.Min) + V(box.Max);
        return values;
    }

    static string Diff(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        var changes = a.Keys.Union(b.Keys).Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k))
            .Select(k => $"{k}: '{a.GetValueOrDefault(k)}' -> '{b.GetValueOrDefault(k)}'").ToList();
        return changes.Count == 0 ? "none" : string.Join("; ", changes);
    }

    static (FamilyInstance Door, Wall Host, AssemblyInstance Assembly, List<ElementId> Views, ElementId Sheet) Setup(Document doc)
    {
        var door = Fixtures.AddDoor(doc);
        var host = (Wall)door.Host;
        var assembly = Assemble(doc, "setup", Cat(door), door.Id)!;
        var views = Views(doc, assembly, "safety").Values.Select(v => v.Id).ToList();
        var title = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsElementType().FirstElementId();
        var sheet = Tx(doc, () =>
        {
            var s = ViewSheet.Create(doc, title);
            Viewport.Create(doc, s.Id, views[0], new XYZ(1, 1, 0));
            return s.Id;
        });
        return (door, host, assembly, views, sheet);
    }

    static void State(Document doc, FamilyInstance door, ElementId doorId, ElementId assemblyId, List<ElementId> views, ElementId sheet)
    {
        Log($"  door alive={doc.GetElement(doorId) != null} assemblyAlive={doc.GetElement(assemblyId) != null}" +
            $" views alive {views.Count(v => doc.GetElement(v) != null)}/{views.Count}" +
            $" viewports on sheet={(doc.GetElement(sheet) as ViewSheet)?.GetAllViewports().Count}");
        if (door.IsValidObject) Log($"  door assemblyInstanceId={door.AssemblyInstanceId}");
        if (doc.GetElement(assemblyId) is AssemblyInstance a) Log($"  members: {Summary(doc, a.GetMemberIds())}");
    }

    [Test]
    public void E1_delete_vs_disassemble(Application app)
    {
        foreach (var how in new[] { "Delete", "Disassemble", "Delete views then Disassemble", "Delete last member" })
            With(app, "Q5 " + how, doc =>
            {
                var s = Setup(doc);
                var (doorId, assemblyId, typeId) = (s.Door.Id, s.Assembly.Id, s.Assembly.GetTypeId());
                Probe(how, () => Tx(doc, () =>
                {
                    ICollection<ElementId>? deleted = null;
                    if (how == "Delete") deleted = doc.Delete(assemblyId);
                    else if (how == "Delete last member") deleted = doc.Delete(doorId);
                    else
                    {
                        if (how.StartsWith("Delete views")) doc.Delete(s.Views);
                        s.Assembly.Disassemble();
                    }
                    if (deleted != null)
                        Log($"  doc.Delete returned {deleted.Count}: door={deleted.Contains(doorId)} host={deleted.Contains(s.Host.Id)}" +
                            $" assembly={deleted.Contains(assemblyId)} views={s.Views.Count(deleted.Contains)}");
                }));
                State(doc, s.Door, doorId, assemblyId, s.Views, s.Sheet);
                Log($"  assembly type alive={doc.GetElement(typeId) != null} host alive={doc.GetElement(s.Host.Id) != null}");
            });
    }

    [Test]
    public void E2_edit_member(Application app)
    {
        With(app, "Q5 parameters, move, resize, host", doc =>
        {
            var door = Fixtures.AddDoor(doc);
            var host = (Wall)door.Host;
            double Area() => host.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED).AsDouble();
            var (doorBefore, hostBefore, areaBefore) = (Snapshot(door), Snapshot(host), Area());
            var assembly = Assemble(doc, "door", Cat(door), door.Id)!;
            Log($"  door diff after assembling: {Diff(doorBefore, Snapshot(door))}");
            Log($"  host diff after assembling: {Diff(hostBefore, Snapshot(host))}; area {areaBefore:F2} -> {Area():F2}");
            var views = Views(doc, assembly, "edit").Values.ToList();
            string Crop(View v) => v is ViewSection ? V(v.CropBox.Transform.Origin) + V(v.CropBox.Min) + V(v.CropBox.Max) : "3D";
            void Report(string what)
            {
                Log($"  after {what}: assembly valid={assembly.IsValidObject} type='{assembly.AssemblyTypeName}'" +
                    $" origin={V(assembly.GetTransform().Origin)} views alive={views.Count(v => v.IsValidObject)}/{views.Count}");
                Log($"    front crop {Crop(views[2])}");
            }
            Report("creation");
            Png(doc, "edit-front-0", views[2]);
            Probe("move door 1000", () => Tx(doc, () => ElementTransformUtils.MoveElement(doc, door.Id, Fixtures.PointMm(1000, 0))));
            Report("move");
            Png(doc, "edit-front-1-moved", views[2]);
            Probe("resize door (new type 1500x2400)", () => Tx(doc, () =>
            {
                var type = (FamilySymbol)door.Symbol.Duplicate("big");
                type.get_Parameter(BuiltInParameter.DOOR_WIDTH).Set(Fixtures.Ft(1500));
                type.get_Parameter(BuiltInParameter.DOOR_HEIGHT).Set(Fixtures.Ft(2400));
                door.Symbol = type;
            }));
            Report("resize");
            Png(doc, "edit-front-2-resized", views[2]);
            Probe("flip door", () => Tx(doc, () => { door.flipFacing(); door.flipHand(); }));
            Probe("copy member door", () =>
            {
                var copy = Tx(doc, () => ElementTransformUtils.CopyElement(doc, door.Id, Fixtures.PointMm(-2000, 0)));
                Log($"  copy assemblyInstanceId={doc.GetElement(copy.First()).AssemblyInstanceId}");
            });
            Probe("delete host wall", () => Tx(doc, () =>
            {
                var ids = doc.Delete(host.Id);
                Log($"  delete host: removed assembly={ids.Contains(assembly.Id)} views={views.Count(v => !v.IsValidObject || ids.Contains(v.Id))}");
            }));
        });

        With(app, "Q5 two identical instances, edit one", doc =>
        {
            var d1 = Fixtures.AddDoor(doc);
            var d2 = Fixtures.AddDoor(doc);
            var a1 = Assemble(doc, "first", Cat(d1), d1.Id)!;
            var a2 = Assemble(doc, "second", Cat(d2), d2.Id)!;
            var view = Tx(doc, () => AssemblyViewUtils.CreateDetailSection(doc, a1.Id, AssemblyDetailViewOrientation.ElevationFront));
            Probe("disassemble the instance owning views (twin remains)", () => Tx(doc, () => { a1.Disassemble(); }));
            Log($"  view alive={view.IsValidObject} twin alive={a2.IsValidObject}" +
                (view.IsValidObject ? $" view now on {view.AssociatedAssemblyInstanceId} (twin {a2.Id})" : ""));
        });

        With(app, "Q5 curtain wall delete assembly", doc =>
        {
            var wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0, 2000 }, rowsMm: new[] { 2100.0 });
            Mullions(doc, wall);
            var parts = CurtainAll(wall);
            var assembly = Assemble(doc, "cw", Cat(wall), wall.Id)!;
            Probe("delete curtain assembly", () => Tx(doc, () => doc.Delete(assembly.Id)));
            Log($"  curtain parts surviving {parts.Count(id => doc.GetElement(id) != null)}/{parts.Length}");
        });
    }

    // ---------- Q5 again, answering Revit's resolvable errors the way the "Delete" button of the dialog would

    class Resolve : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var resolved = false;
            foreach (var f in accessor.GetFailureMessages())
            {
                var text = f.GetDescriptionText().Replace("\r", "").Replace("\n", " ");
                if (f.GetSeverity() == FailureSeverity.Warning) { Fixtures.Failures.Add("Warning: " + text); accessor.DeleteWarning(f); continue; }
                var has = f.HasResolutions();
                Fixtures.Failures.Add($"{f.GetSeverity()} resolvable={has}{(has ? $" ({f.GetCurrentResolutionType()}: {f.GetDefaultResolutionCaption()})" : "")}: {text}");
                if (!has) return FailureProcessingResult.ProceedWithRollBack;
                accessor.ResolveFailure(f);
                resolved = true;
            }
            return resolved ? FailureProcessingResult.ProceedWithCommit : FailureProcessingResult.Continue;
        }
    }

    static void Forced(Document doc, string id, Action action) => Probe(id, () =>
    {
        using var transaction = new Transaction(doc, id);
        transaction.Start();
        var options = transaction.GetFailureHandlingOptions();
        options.SetFailuresPreprocessor(new Resolve());
        options.SetForcedModalHandling(false);
        options.SetClearAfterRollback(true);
        transaction.SetFailureHandlingOptions(options);
        action();
        var status = transaction.Commit();
        if (status != TransactionStatus.Committed) throw new InvalidOperationException("status " + status);
    });

    [Test]
    public void E3_forced(Application app)
    {
        foreach (var how in new[] { "doc.Delete(assembly)", "Disassemble", "doc.Delete(member door)", "doc.Delete(host wall)" })
            With(app, "Q5 forced " + how, doc =>
            {
                var s = Setup(doc);
                var (doorId, assemblyId, typeId, hostId) = (s.Door.Id, s.Assembly.Id, s.Assembly.GetTypeId(), s.Host.Id);
                Forced(doc, how, () =>
                {
                    ICollection<ElementId>? deleted = null;
                    if (how == "doc.Delete(assembly)") deleted = doc.Delete(assemblyId);
                    else if (how == "Disassemble") s.Assembly.Disassemble();
                    else deleted = doc.Delete(how.Contains("host") ? hostId : doorId);
                    if (deleted != null)
                        Log($"  returned {deleted.Count}: door={deleted.Contains(doorId)} host={deleted.Contains(hostId)}" +
                            $" assembly={deleted.Contains(assemblyId)} views={s.Views.Count(deleted.Contains)}");
                });
                State(doc, s.Door, doorId, assemblyId, s.Views, s.Sheet);
                Log($"  assembly type alive={doc.GetElement(typeId) != null} host alive={doc.GetElement(hostId) != null}");
            });
    }

    [Test]
    public void E4_types_merge_and_split(Application app)
    {
        View Front(Document doc, AssemblyInstance a) => Tx(doc, () =>
            (View)AssemblyViewUtils.CreateDetailSection(doc, a.Id, AssemblyDetailViewOrientation.ElevationFront));
        string Where(View v) => v.IsValidObject ? $"alive on {v.AssociatedAssemblyInstanceId} '{v.Name}'" : "DELETED";

        With(app, "Q5 two identical: resize one", doc =>
        {
            foreach (var resizeOwner in new[] { true, false })
            {
                var d1 = Fixtures.AddDoor(doc);
                var d2 = Fixtures.AddDoor(doc);
                var a1 = Assemble(doc, "first", Cat(d1), d1.Id)!;
                var a2 = Assemble(doc, "second", Cat(d2), d2.Id)!;
                var view = Front(doc, a1);
                var big = Tx(doc, () =>
                {
                    var type = (FamilySymbol)d1.Symbol.Duplicate("big" + resizeOwner);
                    type.get_Parameter(BuiltInParameter.DOOR_WIDTH).Set(Fixtures.Ft(1500));
                    return type;
                });
                Forced(doc, $"swap type of {(resizeOwner ? "view owner" : "twin")} (twins)", () => (resizeOwner ? d1 : d2).Symbol = big);
                Log($"  a1 {a1.Id} type {a1.GetTypeId()} '{a1.AssemblyTypeName}', a2 {a2.Id} type {a2.GetTypeId()} '{a2.AssemblyTypeName}', view {Where(view)}");
                Tx(doc, () => { });
            }
        });

        With(app, "Q5 two different become identical", doc =>
        {
            var d1 = Fixtures.AddDoor(doc);
            var big = Tx(doc, () =>
            {
                var type = (FamilySymbol)d1.Symbol.Duplicate("big");
                type.get_Parameter(BuiltInParameter.DOOR_WIDTH).Set(Fixtures.Ft(1500));
                return type;
            });
            var d2 = Fixtures.AddDoor(doc, big);
            var a1 = Assemble(doc, "first", Cat(d1), d1.Id)!;
            var a2 = Assemble(doc, "second (bigger)", Cat(d2), d2.Id)!;
            var (v1, v2) = (Front(doc, a1), Front(doc, a2));
            Log($"  types {a1.GetTypeId()} '{a1.AssemblyTypeName}' / {a2.GetTypeId()} '{a2.AssemblyTypeName}'");
            Probe("make second identical, strict preprocessor", () => Tx(doc, () => d2.Symbol = d1.Symbol));
            Log($"  v1 {Where(v1)}; v2 {Where(v2)}");
            Forced(doc, "make second identical, resolving", () => d2.Symbol = d1.Symbol);
            Log($"  types {a1.GetTypeId()} / {a2.GetTypeId()}; v1 {Where(v1)}; v2 {Where(v2)}");
        });

        With(app, "Q5 acquire views before disassembling the owner", doc =>
        {
            var d1 = Fixtures.AddDoor(doc);
            var d2 = Fixtures.AddDoor(doc);
            var a1 = Assemble(doc, "first", Cat(d1), d1.Id)!;
            var a2 = Assemble(doc, "second", Cat(d2), d2.Id)!;
            var view = Front(doc, a1);
            Probe("AcquireAssemblyViews to twin, then Disassemble owner", () =>
            {
                Tx(doc, () => AssemblyViewUtils.AcquireAssemblyViews(doc, a1.Id, a2.Id));
                Tx(doc, () => { a1.Disassemble(); });
            });
            Log($"  view {Where(view)} (twin {a2.Id})");
        });
    }

    // ---------- round 3: curtain walls through panels + mullions (the Wall itself is refused)

    static ElementId[] Parts(Wall w) => w.CurtainGrid.GetPanelIds().Concat(w.CurtainGrid.GetMullionIds()).ToArray();

    static void Declutter(Document doc, IEnumerable<View> views) => Probe("hide section/view markers", () => Tx(doc, () =>
    {
        foreach (var view in views.OfType<ViewSection>())
            foreach (var category in new[] { BuiltInCategory.OST_Sections, BuiltInCategory.OST_Viewers, BuiltInCategory.OST_Elev })
                if (view.CanCategoryBeHidden(new ElementId(category))) view.SetCategoryHidden(new ElementId(category), true);
    }));

    static Wall CurtainCase(Document doc, string tag)
    {
        Wall wall;
        if (tag == "arc") wall = ArcCurtain(doc);
        else if (tag == "straight") wall = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0, 2000 }, rowsMm: new[] { 2100.0 });
        else if (tag == "diagonal")
            wall = Tx(doc, () =>
            {
                var type = (WallType)Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Duplicate("diag");
                type.get_Parameter(BuiltInParameter.SPACING_LAYOUT_VERT).Set(1);
                type.get_Parameter(BuiltInParameter.SPACING_LAYOUT_HORIZ).Set(1);
                type.get_Parameter(BuiltInParameter.SPACING_LENGTH_VERT).Set(Fixtures.Ft(1000));
                type.get_Parameter(BuiltInParameter.SPACING_LENGTH_HORIZ).Set(Fixtures.Ft(1000));
                var w = Fixtures.AddWall(doc, 3000, 3000, type);
                w.get_Parameter(BuiltInParameter.CURTAINGRID_ANGLE_VERT).Set(Math.PI / 6);
                w.get_Parameter(BuiltInParameter.CURTAINGRID_ANGLE_HORIZ).Set(Math.PI / 6);
                doc.Regenerate();
                return w;
            });
        else
            wall = Tx(doc, () =>
            {
                XYZ P(double x, double z) => Fixtures.PointMm(x, 20000, z);
                var points = new[] { P(0, 0), P(4000, 0), P(4000, 2000), P(2000, 3500), P(0, 3000) };
                var curves = points.Select((p, i) => (Curve)Line.CreateBound(p, points[(i + 1) % points.Length])).ToList();
                var w = Wall.Create(doc, curves, Fixtures.WallTypeOfKind(doc, WallKind.Curtain).Id, Fixtures.BaseLevel(doc).Id, false);
                doc.Regenerate();
                w.CurtainGrid.AddGridLine(false, P(2000, 1500), false);
                doc.Regenerate();
                return w;
            });
        // Border and interior mullions on every grid line and border.
        if (tag is "straight" or "arc") Mullions(doc, wall);
        return wall;
    }

    [Test]
    public void F1_curtain_by_parts(Application app)
    {
        foreach (var tag in new[] { "straight", "arc", "diagonal", "profile" })
            With(app, "R3 curtain " + tag, doc =>
            {
                var wall = CurtainCase(doc, tag);
                var parts = Parts(wall);
                var category = new ElementId(BuiltInCategory.OST_CurtainWallPanels);
                var assembly = Assemble(doc, $"cw {tag} panels+mullions", category, parts)!;
                var views = Views(doc, assembly, "cw" + tag);
                Declutter(doc, views.Values);
                Export(doc, "cw" + tag, views);
                if (tag != "straight") return;

                Log($"  naming by mullion category valid={AssemblyInstance.IsValidNamingCategory(doc, new ElementId(BuiltInCategory.OST_CurtainWallMullions), parts)}" +
                    $" by Walls valid={AssemblyInstance.IsValidNamingCategory(doc, new ElementId(BuiltInCategory.OST_Walls), parts)}");
                var before = assembly.GetMemberIds().Count;
                Forced(doc, "add a grid line to the assembled curtain wall", () =>
                    wall.CurtainGrid.AddGridLine(false, Fixtures.PointMm(500, 0, 1500), false));
                if (assembly.IsValidObject)
                    Log($"  members {before} -> {assembly.GetMemberIds().Count}; wall now has {Parts(wall).Length} parts, " +
                        $"{Parts(wall).Count(assembly.IsMember)} of them members; views alive {views.Values.Count(v => v.IsValidObject)}/{views.Count}");
                else Log("  assembly gone");
                var now = Parts(wall);
                var deletedCount = 0;
                Forced(doc, "doc.Delete(curtain assembly)", () => deletedCount = doc.Delete(assembly.Id).Count);
                Log($"  deleted {deletedCount}; wall alive={wall.IsValidObject}; parts before {now.Length}, surviving ids {now.Count(id => doc.GetElement(id) != null)}," +
                    $" wall parts now {(wall.IsValidObject ? Parts(wall).Length : 0)}");
            });

        With(app, "R3 curtain disassemble", doc =>
        {
            var wall = CurtainCase(doc, "straight");
            var parts = Parts(wall);
            var assembly = Assemble(doc, "cw", new ElementId(BuiltInCategory.OST_CurtainWallPanels), parts)!;
            Forced(doc, "disassemble curtain", () => assembly.Disassemble());
            Log($"  surviving {parts.Count(id => doc.GetElement(id) != null)}/{parts.Length}");
        });
    }

    /// <summary>Wall.Orientation is wrong on curtain walls: left of the location curve, reversed if flipped.</summary>
    static XYZ CurtainExterior(Wall wall)
    {
        var tangent = ((LocationCurve)wall.Location).Curve.ComputeDerivatives(0.5, true).BasisX.Normalize();
        var left = XYZ.BasisZ.CrossProduct(tangent);
        return wall.Flipped ? -left : left;
    }

    [Test]
    public void F2_orientation(Application app)
    {
        foreach (var tag in new[] { "flipped", "rot30", "arc", "cw45" })
            With(app, "R3 orientation " + tag, doc =>
            {
                Wall wall;
                AssemblyInstance assembly;
                if (tag is "flipped" or "rot30")
                {
                    wall = Fixtures.AddWall(doc, startMm: new XYZ(0, 0, 0), angleDegrees: tag == "rot30" ? 30 : 0);
                    if (tag == "flipped") Tx(doc, () => { wall.Flip(); doc.Regenerate(); });
                    var line = (Line)((LocationCurve)wall.Location).Curve;
                    var symbol = Fixtures.LoadSymbol(doc, Fixtures.DoorFamily);
                    var door = Tx(doc, () => doc.Create.NewFamilyInstance(line.Evaluate(0.5, true), symbol, wall,
                        (Level)doc.GetElement(wall.LevelId), StructuralType.NonStructural));
                    Log($"  door facing={V(door.FacingOrientation)}");
                    assembly = Assemble(doc, tag, Cat(door), door.Id)!;
                }
                else
                {
                    wall = tag == "arc" ? CurtainCase(doc, "arc")
                        : Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 }, startMm: new XYZ(0, 0, 0), angleDegrees: 45);
                    assembly = Assemble(doc, tag, new ElementId(BuiltInCategory.OST_CurtainWallPanels), Parts(wall))!;
                }
                XYZ orientation;
                try { orientation = wall.Orientation; Log($"  Wall.Orientation={V(orientation)}"); }
                catch (Exception e)
                {
                    Log($"  Wall.Orientation threw {e.GetType().Name}: {e.Message}");
                    orientation = XYZ.Zero;
                }
                if (wall.WallType.Kind == WallKind.Curtain)
                {
                    orientation = CurtainExterior(wall);
                    Log($"  curtain exterior (S9 rule)={V(orientation)} flipped={wall.Flipped}");
                }
                View Front() => Tx(doc, () => (View)AssemblyViewUtils.CreateDetailSection(doc, assembly.Id, AssemblyDetailViewOrientation.ElevationFront));
                var t0 = assembly.GetTransform();
                var before = Front();
                Log($"  default X={V(t0.BasisX)} Y={V(t0.BasisY)} frontDir={V(before.ViewDirection)} dot={before.ViewDirection.DotProduct(orientation):F2}");
                Forced(doc, tag + " SetTransform", () =>
                {
                    var t = Transform.Identity;
                    t.Origin = t0.Origin;
                    t.BasisZ = XYZ.BasisZ;
                    t.BasisY = -orientation;
                    t.BasisX = t.BasisY.CrossProduct(t.BasisZ);
                    assembly.SetTransform(t);
                });
                Log($"  existing view alive={before.IsValidObject}" + (before.IsValidObject ? $" dir={V(before.ViewDirection)}" : ""));
                if (before.IsValidObject) Tx(doc, () => doc.Delete(before.Id));
                var after = Front();
                Log($"  new front dir={V(after.ViewDirection)} dot={after.ViewDirection.DotProduct(orientation):F2}");
                Declutter(doc, new[] { after });
                Png(doc, $"orient-{tag}-front", after);
            });
    }

    [Test]
    public void F3_misc(Application app)
    {
        With(app, "R3 acquire views", doc =>
        {
            var d1 = Fixtures.AddDoor(doc);
            var d2 = Fixtures.AddDoor(doc);
            var a1 = Assemble(doc, "first", Cat(d1), d1.Id)!;
            var a2 = Assemble(doc, "second", Cat(d2), d2.Id)!;
            Tx(doc, () => AssemblyViewUtils.CreateDetailSection(doc, a1.Id, AssemblyDetailViewOrientation.ElevationFront));
            List<View> AssemblyViews() => new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => v.IsAssemblyView).ToList();
            string Owners() => string.Join(", ", AssemblyViews().Select(v => $"{v.Id}->{v.AssociatedAssemblyInstanceId}"));
            Log($"  a1={a1.Id} a2={a2.Id}; views {Owners()}");
            Forced(doc, "AcquireAssemblyViews a1 -> a2", () => AssemblyViewUtils.AcquireAssemblyViews(doc, a1.Id, a2.Id));
            Log($"  views {Owners()}");
            Forced(doc, "disassemble former owner", () => a1.Disassemble());
            Log($"  views {Owners()}");
        });

        With(app, "R3 group membership", doc =>
        {
            var wall = Fixtures.AddWall(doc);
            var door = Fixtures.AddDoor(doc, host: wall);
            var group = Tx(doc, () => doc.Create.NewGroup(new List<ElementId> { wall.Id, door.Id }));
            var member = group.GetMemberIds().Select(doc.GetElement).OfType<FamilyInstance>().First();
            var assembly = Assemble(doc, "grouped door", Cat(member), member.Id)!;
            Log($"  door groupId={member.GroupId} (group {group.Id})");
            Forced(doc, "disassemble grouped door", () => assembly.Disassemble());
            Log($"  door alive={member.IsValidObject} group alive={group.IsValidObject}");
        });

        With(app, "R3 clean door views", doc =>
        {
            var door = Fixtures.AddDoor(doc);
            var assembly = Assemble(doc, "door", Cat(door), door.Id)!;
            var views = Views(doc, assembly, "clean");
            Declutter(doc, views.Values);
            Tx(doc, () => { foreach (var v in views.Values.OfType<ViewSection>()) v.Scale = 20; });
            Export(doc, "clean-door", views);
        });
    }

    [Test]
    public void G1_diagonal_and_arc_radial(Application app)
    {
        With(app, "R4 diagonal panel by panel", doc =>
        {
            var wall = CurtainCase(doc, "diagonal");
            var parts = Parts(wall);
            bool Valid(ElementId id) => AssemblyInstance.AreElementsValidForAssembly(doc, new List<ElementId> { id }, ElementId.InvalidElementId);
            var valid = parts.Where(Valid).ToArray();
            Log($"  panels {parts.Length}, individually valid {valid.Length}");
            foreach (var group in parts.Select(doc.GetElement).GroupBy(e => $"{e.GetType().Name} '{e.Name}' bbox={(e.get_BoundingBox(null) == null ? "none" : "yes")} valid={Valid(e.Id)}"))
                Log($"    {group.Key} x{group.Count()}");
            if (valid.Length > 0) Assemble(doc, "diagonal, valid panels only", new ElementId(BuiltInCategory.OST_CurtainWallPanels), valid);
        });

        With(app, "R4 arc front by mid radial", doc =>
        {
            var wall = CurtainCase(doc, "arc");
            var arc = (Arc)((LocationCurve)wall.Location).Curve;
            var radial = (arc.Evaluate(0.5, true) - arc.Center).Normalize();
            foreach (var end in new[] { 0, 1 })
                Log($"  end{end}={V(arc.GetEndPoint(end))} orientation.radial={wall.Orientation.DotProduct((arc.GetEndPoint(end) - arc.Center).Normalize()):F2}");
            var exterior = CurtainExterior(wall);
            var panels = wall.CurtainGrid.GetPanelIds().Select(doc.GetElement).OfType<Panel>().ToList();
            Log($"  mid radial={V(radial)} exterior={V(exterior)} flipped={wall.Flipped}; panel facing.exterior-at-panel: " + string.Join(" ", panels.Select(p =>
            {
                var box = p.get_BoundingBox(null);
                var at = (box.Min + box.Max) / 2 - arc.Center;
                var r = new XYZ(at.X, at.Y, 0).Normalize();
                return $"{p.FacingOrientation.DotProduct(r):F2}";
            })));
            var assembly = Assemble(doc, "arc", new ElementId(BuiltInCategory.OST_CurtainWallPanels), Parts(wall))!;
            Tx(doc, () =>
            {
                var t = Transform.Identity;
                t.Origin = assembly.GetTransform().Origin;
                t.BasisY = -exterior;
                t.BasisX = t.BasisY.CrossProduct(XYZ.BasisZ);
                assembly.SetTransform(t);
            });
            var views = Views(doc, assembly, "arcradial");
            Declutter(doc, views.Values);
            Tx(doc, () => { foreach (var v in views.Values.OfType<ViewSection>()) v.Scale = 20; });
            Export(doc, "cwarc-radial", views);
        });
    }

    /// <summary>Which side of an arc wall is exterior: ground truth from the exterior side face of a basic wall.</summary>
    [Test]
    public void G2_arc_exterior_side(Application app) => With(app, "R5 arc exterior side", doc =>
    {
        foreach (var flip in new[] { false, true })
        {
            var wall = Tx(doc, () =>
            {
                var arc = Arc.Create(Fixtures.PointMm(0, 0), Fixtures.PointMm(4000, 0), Fixtures.PointMm(2000, 1200));
                var w = Wall.Create(doc, arc, Fixtures.WallTypeOfKind(doc, WallKind.Basic).Id, Fixtures.BaseLevel(doc).Id,
                    Fixtures.Ft(3000), flip ? 10 : 0, false, false);
                if (flip) w.Flip();
                doc.Regenerate();
                return w;
            });
            var curve = (Arc)((LocationCurve)wall.Location).Curve;
            var face = (CylindricalFace)wall.GetGeometryObjectFromReference(
                HostObjectUtils.GetSideFaces(wall, ShellLayerType.Exterior).First());
            var radius = Math.Abs(face.get_Radius(0).GetLength());
            var radial = (curve.GetEndPoint(0) - curve.Center).Normalize();
            Log($"  flipped={wall.Flipped} centreline radius={curve.Radius:F3} exterior face radius={radius:F3}" +
                $" => exterior is {(radius > curve.Radius ? "CONVEX" : "CONCAVE")}; Orientation.radialAtStart={wall.Orientation.DotProduct(radial):F2}");
        }
        var straight = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 }, startMm: new XYZ(0, 20000, 0));
        var panel = (Panel)doc.GetElement(straight.CurtainGrid.GetPanelIds().First());
        Log($"  straight curtain: Orientation={V(straight.Orientation)} panel facing={V(panel.FacingOrientation)}");
        var infill = Fixtures.SetPanel(doc, straight, panel.Id, Fixtures.WallTypeOfKind(doc, WallKind.Basic)) as Wall;
        if (infill != null)
        {
            var side = (PlanarFace)infill.GetGeometryObjectFromReference(HostObjectUtils.GetSideFaces(infill, ShellLayerType.Exterior).First());
            Log($"  basic-wall infill panel: exterior face normal={V(side.FaceNormal)} Orientation={V(infill.Orientation)}");
        }
        var door = Fixtures.AddCurtainWall(doc, columnsMm: new[] { 1000.0 }, startMm: new XYZ(0, 40000, 0));
        var swing = (FamilyInstance)Fixtures.SetPanel(doc, door, door.CurtainGrid.GetPanelIds().First(),
            Fixtures.LoadSymbol(doc, Fixtures.CurtainDoorFamily));
        Log($"  curtain door panel: wall Orientation={V(door.Orientation)} door facing={V(swing.FacingOrientation)} flippedWall={door.Flipped}");
    });
}
