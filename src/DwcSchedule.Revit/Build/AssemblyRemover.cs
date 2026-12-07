using Autodesk.Revit.DB;

namespace DwcSchedule.Revit.Build;

/// <summary>Takes away what <see cref="AssemblyViews"/> made. The members stay in the model.</summary>
public static class AssemblyRemover
{
    /// <summary>How many assemblies, views and sheets <see cref="Remove"/> would try to take away.</summary>
    public static (int Assemblies, int Views, int Sheets) Count(Document doc) =>
        (AssemblyViews.All(doc).Count(AssemblyViews.Ours), AssemblyViews.OwnViews(doc).Count, SheetIdentity.All(doc).Count);

    /// <param name="kept">Receives one message per view, assembly or sheet of ours that was left in place.</param>
    public static (int Assemblies, int Views, int Sheets) Remove(Document doc, ICollection<string>? kept = null)
    {
        using var group = new TransactionGroup(doc, "Remove DID assemblies");
        group.Start();

        // Before anything goes: an assembly with something of the user's on it keeps its views too.
        var blocked = Blocked(doc, kept);

        var views = 0;
        // Views first: Revit raises an error for an assembly that is taken apart while it has views.
        foreach (var view in AssemblyViews.OwnViews(doc).Where(v => !blocked.Contains(v.AssociatedAssemblyInstanceId)))
        {
            var name = view.Name;
            try
            {
                var lost = Transactions.Run(doc, "Remove assembly view", () =>
                {
                    var taken = Taken(view);
                    if (taken.Count == 0) SafeDelete.Run(doc, [view.Id]);
                    return taken;
                });
                if (lost.Count == 0) views++;
                else kept?.Add($"View '{name}' was kept: removing it would also delete {string.Join(", ", lost)}.");
            }
            // Revit does not delete the view that is open on screen.
            catch (Exception e)
            {
                kept?.Add($"View '{name}' was kept: {e.Message}");
            }
        }

        var removed = 0;
        foreach (var assembly in AssemblyViews.All(doc).Where(a => AssemblyViews.Ours(a) && !blocked.Contains(a.Id)).ToList())
        {
            var name = assembly.AssemblyTypeName;
            // Disassembling would delete a view, schedule or sheet the user made for this assembly.
            if (new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .Any(v => v.AssociatedAssemblyInstanceId == assembly.Id))
            {
                kept?.Add($"Assembly '{name}' was kept: it still has views or sheets, which would be deleted with it.");
                continue;
            }
            try
            {
                // Never Delete: that would delete the members too.
                Transactions.Run(doc, "Disassemble", () => assembly.Disassemble().Count);
                removed++;
            }
            catch (Exception e)
            {
                kept?.Add($"Assembly '{name}' was kept: {e.Message}");
            }
        }

        // Last: a sheet that still shows a view that was kept stays too.
        var sheets = 0;
        foreach (var sheet in SheetIdentity.All(doc))
        {
            var number = sheet.SheetNumber;
            try
            {
                var lost = Transactions.Run(doc, "Remove sheet", () =>
                {
                    var users = UsersOn(sheet);
                    if (users.Count == 0) SafeDelete.Run(doc, [sheet.Id]);
                    return users;
                });
                if (lost.Count == 0) sheets++;
                else kept?.Add($"Sheet '{number}' was kept: it has {string.Join(", ", lost)}.");
            }
            catch (Exception e)
            {
                kept?.Add($"Sheet '{number}' was kept: {e.Message}");
            }
        }

        if (views + removed + sheets > 0) group.Assimilate();
        else group.RollBack();
        return (removed, views, sheets);
    }

    /// <summary>The revision schedule of a title block, which Revit puts on the sheet by itself.</summary>
    private static bool TitleBlockRevisions(Element element) => element
        is ViewSchedule { IsTitleblockRevisionSchedule: true } or ScheduleSheetInstance { IsTitleblockRevisionSchedule: true };

    /// <summary>
    /// What keeps a sheet: revisions, a view of ours that was left in place, and whatever would be deleted with the
    /// sheet that the add-in did not put there (found by deleting it and rolling that back).
    /// </summary>
    private static List<string> UsersOn(ViewSheet sheet)
    {
        var doc = sheet.Document;
        var found = new List<string>();
        if (sheet.GetAllRevisionIds().Count > 0) found.Add("revisions");
        var ours = AssemblyViews.OwnViews(doc).Select(v => v.Id).ToHashSet();
        found.AddRange(SheetBuilder.Viewports(sheet).Where(p => ours.Contains(p.ViewId))
            .Select(p => $"the kept view '{doc.GetElement(p.ViewId).Name}'"));

        var placed = SheetIdentity.Placed(sheet).ToHashSet();
        var others = new FilteredElementCollector(doc).WherePasses(new ElementOwnerViewFilter(sheet.Id))
            .Where(e => !placed.Contains(e.UniqueId) && Users(e) && !TitleBlockRevisions(e))
            .Select(e => (e.Id, Text: $"{e.Category.Name} (id {e.Id.Value})")).ToList();
        using var trial = new SubTransaction(doc);
        trial.Start();
        var deleted = SafeDelete.Run(doc, [sheet.Id]).ToHashSet();
        found.AddRange(others.Where(o => deleted.Contains(o.Id) || doc.GetElement(o.Id) is null).Select(o => o.Text));
        trial.RollBack();
        return found;
    }

    /// <summary>
    /// Our assemblies that must stay: those that something of the user's hangs on, such as an assembly tag, and the
    /// ones owning the views of their type.
    /// </summary>
    private static HashSet<ElementId> Blocked(Document doc, ICollection<string>? kept)
    {
        var blocked = new HashSet<ElementId>();
        // As values: rolling the trial back invalidates the element objects.
        var ours = AssemblyViews.All(doc).Where(AssemblyViews.Ours)
            .Select(a => (a.Id, Type: a.GetTypeId(), Name: a.AssemblyTypeName)).ToList();
        var viewed = AssemblyViews.OwnViews(doc).Select(v => v.AssociatedAssemblyInstanceId).ToHashSet();
        foreach (var assembly in ours)
        {
            string reason;
            try
            {
                var lost = Hanging((AssemblyInstance)doc.GetElement(assembly.Id));
                if (lost.Count == 0) continue;
                reason = $"disassembling it would also delete {string.Join(", ", lost)}.";
            }
            // What cannot be tried is not taken apart.
            catch (Exception e)
            {
                reason = e.Message;
            }
            kept?.Add($"Assembly '{assembly.Name}' and its views were kept: {reason}");
            blocked.Add(assembly.Id);
            blocked.UnionWith(ours.Where(a => a.Type == assembly.Type && viewed.Contains(a.Id)).Select(a => a.Id));
        }
        return blocked;
    }

    /// <summary>
    /// What is drawn in other views and would disappear with the assembly, found by disassembling and rolling that
    /// back. Revit drops a tag only when the transaction commits, so a sub-transaction would not show it.
    /// The assembly's own views, and what is in them, are judged one by one afterwards.
    /// </summary>
    private static List<string> Hanging(AssemblyInstance assembly)
    {
        var doc = assembly.Document;
        var own = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
            .Where(v => v.AssociatedAssemblyInstanceId == assembly.Id).Select(v => v.Id).ToHashSet();
        var drawn = new FilteredElementCollector(doc).WhereElementIsNotElementType()
            .Where(e => e.OwnerViewId != ElementId.InvalidElementId && !own.Contains(e.OwnerViewId)
                        // A view placed on a sheet goes with the view.
                        && e is not (Viewport or ScheduleSheetInstance) && Users(e))
            .Select(e => (e.Id, Text: $"{e.Category.Name} (id {e.Id.Value})")).ToList();
        using var trial = new TransactionGroup(doc, "Check assembly");
        trial.Start();
        // Views first, as in the real removal: taking apart a viewed assembly is an error to Revit.
        Transactions.Run(doc, "Try disassemble", () =>
        {
            if (own.Count > 0) SafeDelete.Run(doc, own);
            return assembly.Disassemble().Count;
        });
        var gone = drawn.Where(d => doc.GetElement(d.Id) is null).Select(d => d.Text).ToList();
        trial.RollBack();
        return gone;
    }

    /// <summary>Constraints, sun paths and the like are Revit's own bookkeeping, not something the user placed.</summary>
    private static bool Users(Element element) =>
        element.Category is { } category
        && category.BuiltInCategory is not (BuiltInCategory.OST_Constraints or BuiltInCategory.OST_WeakDims)
        && !category.BuiltInCategory.ToString().StartsWith("OST_Sun", StringComparison.Ordinal);

    /// <summary>
    /// What of the user's would go with the view: other views (callouts) and what was drawn in it. Tried in a
    /// sub-transaction; Revit does not list the view's own annotations among the deleted ids, so those are looked up.
    /// </summary>
    private static List<string> Taken(View view)
    {
        var doc = view.Document;
        var drawn = new FilteredElementCollector(doc).WherePasses(new ElementOwnerViewFilter(view.Id)).ToElementIds();
        var gone = new HashSet<ElementId>();
        using (var trial = new SubTransaction(doc))
        {
            trial.Start();
            gone.UnionWith(SafeDelete.Run(doc, [view.Id]));
            gone.UnionWith(drawn.Where(id => doc.GetElement(id) is null));
            trial.RollBack();
        }
        gone.Remove(view.Id);
        return gone.Select(doc.GetElement)
            .Where(e => e is View || (e is not null && e.OwnerViewId == view.Id && Users(e)))
            .Select(e => $"{e!.Category?.Name ?? e.GetType().Name} (id {e.Id.Value})")
            .ToList();
    }
}
