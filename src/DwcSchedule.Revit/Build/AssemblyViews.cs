using Autodesk.Revit.DB;
using DwcSchedule.Core;
using DwcSchedule.Revit.Collect;

namespace DwcSchedule.Revit.Build;

/// <param name="ElementsAssembled">Model elements put into an assembly by this call.</param>
public record AssemblyResult(int ElementsAssembled, string? Warning);

/// <summary>
/// Puts one element of a schedule item into an assembly and gives that a section and a 3D view. Only assemblies the
/// add-in marked are ever changed.
/// </summary>
public static class AssemblyViews
{
    private const double CropMarginMm = 300;

    private static readonly BuiltInCategory[] Markers =
        [BuiltInCategory.OST_Sections, BuiltInCategory.OST_Viewers, BuiltInCategory.OST_Elev];

    /// <summary>An expected refusal; its message completes "No section and 3D views: ".</summary>
    private sealed class Refused(string message) : Exception(message);

    /// <summary>
    /// Call after the item's legend is committed. Never throws for what Revit does not allow: everything done for this
    /// item is rolled back and the reason returned as a warning.
    /// </summary>
    public static AssemblyResult Ensure(Document doc, ScheduleItem item, ScheduleSettings s)
    {
        if (!s.AssemblyViews) return new AssemblyResult(0, null);
        using var group = new TransactionGroup(doc, $"Assembly {item.Code}");
        group.Start();
        try
        {
            var result = Make(doc, item, s);
            group.Assimilate();
            return result;
        }
        catch (Exception e)
        {
            group.RollBack();
            var reason = string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message;
            return new AssemblyResult(0, $"No section and 3D views: {reason}");
        }
    }

    private static AssemblyResult Make(Document doc, ScheduleItem item, ScheduleSettings s)
    {
        var samples = Samples(doc, item);
        var (sample, assembly) = Existing(doc, samples);
        var created = assembly is null;
        var assembled = 0;
        var formerKey = assembly is null ? null : AssemblyIdentity.GroupKey(assembly);
        // A new assembly can join a type that is already there; only a type born now is ours to name.
        var types = Types(doc).Select(t => t.Id).ToHashSet();

        if (assembly is null)
        {
            (sample, var parts) = Free(doc, samples);
            assembly = Create(doc, item, s, sample, parts);
            assembled = parts.Count;
            Unshared(assembly);
        }
        else
        {
            var instance = assembly;
            var missing = Parts(sample!).Where(p => p.AssemblyInstanceId == ElementId.InvalidElementId)
                .Select(p => p.Id)
                .Where(id => AssemblyInstance.AreElementsValidForAssembly(doc, new List<ElementId> { id }, instance.Id))
                .ToList();
            var type = instance.GetTypeId();
            Transactions.Run(doc, "Update assembly", () =>
            {
                if (missing.Count > 0) instance.AddMemberIds(missing);
                AssemblyIdentity.Write(instance, item.GroupKey, AssemblyIdentity.Assembly);
                return true;
            });
            assembled = missing.Count;
            if (instance.GetTypeId() != type) Unshared(instance);
        }

        var siblings = Siblings(assembly);
        var usersType = siblings.Any(a => !Ours(a));
        if (created && siblings.Count == 0 && !types.Contains(assembly.GetTypeId())) Rename(assembly, item);

        // One set of views per assembly type: those of an identical assembly of ours serve this one too.
        var owners = siblings.Where(Ours).Append(assembly).Select(a => a.Id).ToHashSet();
        var views = OwnViews(doc).Where(v => owners.Contains(v.AssociatedAssemblyInstanceId)).ToList();
        var absent = new[] { AssemblyIdentity.Section, AssemblyIdentity.Iso }
            .Where(role => views.All(v => AssemblyIdentity.Role(v) != role)).ToList();
        var warnings = new List<string>();
        if (formerKey is not null && formerKey != item.GroupKey)
        {
            // A name shared with an assembly of another item, or with the user's, is left alone.
            if (!usersType && siblings.All(a => AssemblyIdentity.GroupKey(a) == item.GroupKey))
                Retitle(assembly, views, item, siblings);
            warnings.Add($"The section and 3D views, also on a sheet, now show {item.Code}.");
        }
        if (absent.Count > 0)
        {
            if (usersType || !assembly.AllowsAssemblyViewCreation())
                throw new Refused($"Revit allows no new views for the assembly '{assembly.AssemblyTypeName}', which shares "
                                  + "its type with another assembly.");
            var instance = assembly;
            views.AddRange(Transactions.Run(doc, "Create assembly views",
                () => absent.Select(role => NewView(instance, item, role)).ToList()));
        }

        var members = assembly;
        Transactions.Run(doc, "Fit assembly views", () =>
        {
            doc.Regenerate();
            foreach (var view in views)
            {
                view.Scale = s.Scale;
                AssemblyIdentity.Write(view, item.GroupKey, AssemblyIdentity.Role(view)!);
                // A shared view shows the members of the assembly that owns it.
                Fit(view, (AssemblyInstance)doc.GetElement(view.AssociatedAssemblyInstanceId));
            }
            return true;
        });

        if (!created && Turned(members, sample!, s))
            warnings.Add("The section and 3D views keep their earlier orientation; remove the DID assemblies and run again "
                         + "to turn them.");
        if (views.FirstOrDefault(v => AssemblyIdentity.Role(v) == AssemblyIdentity.Section) is { } section
            && Misses(section, (AssemblyInstance)doc.GetElement(section.AssociatedAssemblyInstanceId)))
            warnings.Add("The element has moved off the section's cut; remove the DID assemblies and run again to renew "
                         + "the views.");

        if (LegendIdentity.Find(doc, item.GroupKey) is { } legend)
        {
            if (absent.Count > 0 && AssemblyIdentity.Role(legend) == AssemblyIdentity.Legend)
                warnings.Add("The section and 3D views are new; if they were on a sheet of your own, place them there again.");
            Transactions.Run(doc, "Mark legend views", () =>
            {
                AssemblyIdentity.Write(legend, item.GroupKey, AssemblyIdentity.Legend);
                return true;
            });
        }
        return new AssemblyResult(assembled, warnings.Count == 0 ? null : string.Join(" ", warnings));
    }

    /// <summary>The section and then the 3D view the add-in made for the item; changes nothing.</summary>
    internal static List<View> ViewsOf(Document doc, ScheduleItem item)
    {
        var (_, assembly) = Existing(doc, Samples(doc, item));
        if (assembly is null) return [];
        var owners = Siblings(assembly).Where(Ours).Append(assembly).Select(a => a.Id).ToHashSet();
        return OwnViews(doc).Where(v => owners.Contains(v.AssociatedAssemblyInstanceId))
            .OrderByDescending(v => AssemblyIdentity.Role(v) == AssemblyIdentity.Section).ToList();
    }

    private static List<Element> Samples(Document doc, ScheduleItem item) =>
        new[] { item.SampleElementId }.Concat(item.ElementIds).Distinct()
            .Select(id => doc.GetElement(new ElementId(id))).Where(e => e is not null).ToList();

    internal static List<AssemblyInstance> All(Document doc) => new FilteredElementCollector(doc)
        .OfClass(typeof(AssemblyInstance)).Cast<AssemblyInstance>().OrderBy(a => a.Id.Value).ToList();

    private static IEnumerable<AssemblyType> Types(Document doc) =>
        new FilteredElementCollector(doc).OfClass(typeof(AssemblyType)).Cast<AssemblyType>();

    internal static bool Ours(AssemblyInstance assembly) => AssemblyIdentity.Role(assembly) == AssemblyIdentity.Assembly;

    private static List<View> Views(Document doc) => new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
        .Where(v => !v.IsTemplate).ToList();

    /// <summary>The section and 3D views the add-in made.</summary>
    internal static List<View> OwnViews(Document doc) => Views(doc)
        .Where(v => v.IsAssemblyView && AssemblyIdentity.Role(v) is AssemblyIdentity.Section or AssemblyIdentity.Iso)
        .OrderBy(v => v.Id.Value).ToList();

    private static List<AssemblyInstance> Siblings(AssemblyInstance assembly) => All(assembly.Document)
        .Where(a => a.Id != assembly.Id && a.GetTypeId() == assembly.GetTypeId()).ToList();

    /// <summary>Refuses when Revit merged the assembly into the type of one the add-in did not make.</summary>
    private static void Unshared(AssemblyInstance assembly)
    {
        if (Siblings(assembly).Any(a => !Ours(a)))
            throw new Refused($"the element is identical to the assembly '{assembly.AssemblyTypeName}', which the "
                              + "schedule did not make.");
    }

    /// <summary>What of the element goes into an assembly. A curtain wall cannot be a member, its parts can.</summary>
    private static List<Element> Parts(Element sample)
    {
        if (sample is not Wall wall) return [sample];
        if (wall.CurtainGrid is not { } grid) return [];
        return grid.GetPanelIds().Concat(grid.GetMullionIds()).Select(wall.Document.GetElement)
            // Never a wall, also not one used as a panel; panels without geometry are refused by Revit.
            .Where(e => e is not Wall && CurtainCollector.Solids(e.get_Geometry(new Options())).Any())
            .ToList();
    }

    /// <summary>The first sample that already is in an assembly of ours, preferring one with views.</summary>
    private static (Element? Sample, AssemblyInstance? Assembly) Existing(Document doc, List<Element> samples)
    {
        var viewed = OwnViews(doc).Select(v => v.AssociatedAssemblyInstanceId).ToHashSet();
        var found = samples
            .SelectMany(sample => Parts(sample).Select(p => p.AssemblyInstanceId).Distinct()
                .Select(id => (Sample: sample, Assembly: doc.GetElement(id) as AssemblyInstance)))
            .Where(f => f.Assembly is not null && Ours(f.Assembly))
            .OrderByDescending(f => viewed.Contains(f.Assembly!.Id))
            .FirstOrDefault();
        return (found.Sample, found.Assembly);
    }

    private static (Element Sample, List<ElementId> Parts) Free(Document doc, List<Element> samples)
    {
        foreach (var sample in samples)
        {
            var parts = Parts(sample);
            // One part in the user's assembly would leave a hole, so the next sample is tried.
            if (parts.Any(p => p.AssemblyInstanceId != ElementId.InvalidElementId)) continue;
            var valid = parts.Select(p => p.Id)
                .Where(id => AssemblyInstance.AreElementsValidForAssembly(doc, new List<ElementId> { id },
                    ElementId.InvalidElementId))
                .ToList();
            if (valid.Count > 0) return (sample, valid);
        }
        throw new Refused("no element of this type can be put into an assembly (each is already in one, or Revit does "
                          + "not allow it).");
    }

    private static AssemblyInstance Create(Document doc, ScheduleItem item, ScheduleSettings s, Element sample,
        List<ElementId> parts)
    {
        var categories = sample is Wall
            ? new[] { new ElementId(BuiltInCategory.OST_CurtainWallPanels), new ElementId(BuiltInCategory.OST_CurtainWallMullions) }
            : new[] { sample.Category.Id };
        var category = categories.Concat(parts.Select(id => doc.GetElement(id).Category.Id))
            .First(c => AssemblyInstance.IsValidNamingCategory(doc, c, parts));
        return Transactions.Run(doc, "Create assembly", () =>
        {
            var assembly = AssemblyInstance.Create(doc, parts, category);
            doc.Regenerate();
            // Before the views exist: they do not turn afterwards.
            var front = Front(sample, s);
            var transform = Transform.Identity;
            transform.Origin = assembly.GetTransform().Origin;
            transform.BasisY = -front;
            transform.BasisZ = XYZ.BasisZ;
            transform.BasisX = transform.BasisY.CrossProduct(transform.BasisZ);
            assembly.SetTransform(transform);
            AssemblyIdentity.Write(assembly, item.GroupKey, AssemblyIdentity.Assembly);
            return assembly;
        });
    }

    /// <summary>The horizontal direction from the element to who looks at it.</summary>
    private static XYZ Front(Element sample, ScheduleSettings s)
    {
        XYZ exterior;
        if (sample is Wall { Location: LocationCurve { Curve: var curve } } wall)
        {
            // Wall.Orientation is wrong on curtain walls.
            var tangent = curve.ComputeDerivatives(0.5, true).BasisX;
            exterior = XYZ.BasisZ.CrossProduct(tangent) * (wall.Flipped ? -1 : 1);
        }
        else
        {
            var instance = (FamilyInstance)sample;
            exterior = instance.Host is Wall host ? host.Orientation : instance.FacingOrientation;
        }
        var flat = new XYZ(exterior.X, exterior.Y, 0).Normalize();
        return s.Interior ? -flat : flat;
    }

    private static bool Turned(AssemblyInstance assembly, Element sample, ScheduleSettings s) =>
        assembly.GetTransform().BasisY.DotProduct(-Front(sample, s)) < 0.99;

    private static void Rename(AssemblyInstance assembly, ScheduleItem item)
    {
        var doc = assembly.Document;
        var taken = Types(doc).Where(t => t.Id != assembly.GetTypeId()).Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = Unused(BaseName(item), taken);
        Transactions.Run(doc, "Name assembly", () =>
        {
            assembly.AssemblyTypeName = name;
            AssemblyIdentity.WriteName(assembly, name);
            return true;
        });
    }

    /// <summary>Gives the type and views the new item's name, where they still carry the one the add-in gave.</summary>
    private static void Retitle(AssemblyInstance assembly, List<View> views, ScheduleItem item,
        List<AssemblyInstance> siblings)
    {
        var doc = assembly.Document;
        if (siblings.Append(assembly).Any(a => AssemblyIdentity.GivenName(a) == assembly.AssemblyTypeName)
            && assembly.AssemblyTypeName != BaseName(item))
            Rename(assembly, item);

        Transactions.Run(doc, "Rename assembly views", () =>
        {
            foreach (var view in views.Where(v => AssemblyIdentity.GivenName(v) == v.Name))
            {
                var taken = Views(doc).Where(v => v.Id != view.Id).Select(v => v.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                view.Name = Unused(ViewName(item, AssemblyIdentity.Role(view)!), taken);
                AssemblyIdentity.WriteName(view, view.Name);
            }
            return true;
        });
    }

    private static string ViewName(ScheduleItem item, string role) =>
        $"{BaseName(item)} {(role == AssemblyIdentity.Section ? "Section" : "3D")}";

    internal static string BaseName(ScheduleItem item) =>
        "DID-" + string.Concat(item.Code.Select(c => "\\:{}[]|;<>?`~".Contains(c) || char.IsControl(c) ? '-' : c));

    internal static string Unused(string name, ICollection<string> taken)
    {
        var result = name;
        for (var i = 2; taken.Contains(result); i++) result = $"{name} ({i})";
        return result;
    }

    private static View NewView(AssemblyInstance assembly, ScheduleItem item, string role)
    {
        var doc = assembly.Document;
        var taken = Views(doc).Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        View view = role == AssemblyIdentity.Section
            ? AssemblyViewUtils.CreateDetailSection(doc, assembly.Id, AssemblyDetailViewOrientation.DetailSectionB)
            : AssemblyViewUtils.Create3DOrthographic(doc, assembly.Id);
        view.Name = Unused(ViewName(item, role), taken);
        AssemblyIdentity.WriteName(view, view.Name);
        view.DetailLevel = ViewDetailLevel.Fine;
        // The markers of other assembly views would show up in this one.
        foreach (var id in Markers.Select(c => new ElementId(c)).Where(view.CanCategoryBeHidden))
            view.SetCategoryHidden(id, true);
        view.CropBoxActive = true;
        view.CropBoxVisible = false;
        AssemblyIdentity.Write(view, item.GroupKey, role);
        return view;
    }

    private static List<XYZ> Corners(AssemblyInstance assembly) => assembly.GetMemberIds()
        .Select(id => assembly.Document.GetElement(id).get_BoundingBox(null))
        .Where(b => b is not null)
        .SelectMany(b => new[] { b.Min.X, b.Max.X }.SelectMany(x => new[] { b.Min.Y, b.Max.Y }
            .SelectMany(y => new[] { b.Min.Z, b.Max.Z }.Select(z => new XYZ(x, y, z)))))
        .ToList();

    /// <summary>Revit's own crop does not follow the members.</summary>
    private static void Fit(View view, AssemblyInstance assembly)
    {
        var box = view.CropBox;
        var points = Corners(assembly).Select(box.Transform.Inverse.OfPoint).ToList();
        if (points.Count == 0) return;
        var margin = UnitUtils.ConvertToInternalUnits(CropMarginMm, UnitTypeId.Millimeters);
        box.Min = new XYZ(points.Min(p => p.X) - margin, points.Min(p => p.Y) - margin, box.Min.Z);
        box.Max = new XYZ(points.Max(p => p.X) + margin, points.Max(p => p.Y) + margin, box.Max.Z);
        view.CropBox = box;
    }

    /// <summary>Whether the section plane no longer passes through the members.</summary>
    private static bool Misses(View section, AssemblyInstance assembly)
    {
        var depths = Corners(assembly).Select(p => (p - section.Origin).DotProduct(section.ViewDirection)).ToList();
        return depths.Count > 0 && (depths.Min() > 0 || depths.Max() < 0);
    }
}
