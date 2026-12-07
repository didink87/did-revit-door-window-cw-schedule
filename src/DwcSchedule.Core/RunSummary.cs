using System.Text;

namespace DwcSchedule.Core;

/// <summary>The texts that tell the user what a run did and what it left out.</summary>
public static class RunSummary
{
    public static string Reason(SkipReason reason) => reason switch
    {
        SkipReason.ZeroSize => "zero width or height",
        SkipReason.CurtainPanelHosted => "part of a curtain wall",
        SkipReason.CurvedCurtainWall => "curved curtain wall",
        SkipReason.NoGeometry => "no geometry to draw",
        SkipReason.Demolished => "demolished",
        SkipReason.SecondaryOption => "in a secondary design option",
        SkipReason.ReadError => "could not be read",
        _ => reason.ToString()
    };

    public static string Line(SkippedElement e) => $"{e.ElementId}  {e.Label} - {Reason(e.Reason)}";

    /// <param name="assembled">Model elements the run put into assemblies.</param>
    /// <param name="assemblyViews">Whether section and 3D views were asked for.</param>
    public static string Text(int created, int updated, int kept, bool cancelled,
        IReadOnlyList<(string Code, string Error)> failed, IReadOnlyList<(string Code, string Message)> warnings,
        IReadOnlyList<SkippedElement> skipped, int assembled = 0, bool assemblyViews = false, int sheets = 0)
    {
        var text = new StringBuilder();
        text.AppendLine(cancelled
            ? "Cancelled. No changes were made to the project."
            : $"Created: {created}    Updated: {updated}    Kept: {kept}    Failed: {failed.Count}");
        if (!cancelled && assembled > 0)
            text.AppendLine(assembled == 1 ? "1 element put into an assembly." : $"{assembled} elements put into assemblies.");
        if (!cancelled && sheets > 0)
            text.AppendLine(sheets == 1 ? "1 sheet created." : $"{sheets} sheets created.");
        if (!cancelled && assemblyViews && kept > 0)
            text.AppendLine("Kept legends get no new or refreshed section or 3D view; run again and choose Update.");
        Section("Failed", failed.Select(f => $"{f.Code}: {f.Error}").ToList());
        Section("Warnings", warnings.Select(w => $"{w.Code}: {w.Message}").ToList());
        Section("Skipped elements", skipped.Select(Line).ToList());
        return text.ToString().TrimEnd();

        void Section(string title, List<string> lines)
        {
            if (lines.Count == 0) return;
            text.AppendLine().AppendLine($"{title} ({lines.Count})");
            foreach (var line in lines) text.AppendLine(line);
        }
    }

    /// <summary>What is asked before the assemblies and their views are removed.</summary>
    public static string RemoveConfirm(int assemblies, int views, int sheets) =>
        $"Assemblies: {assemblies}    Views: {views}    Sheets: {sheets}\n\n"
        + "The section and 3D views the schedule made are deleted, so their viewports disappear from the sheets. "
        + "Its assemblies are disassembled; the elements stay in the model and the legends stay. "
        + "Its sheets are deleted, except those with something of yours on them.";

    /// <param name="kept">One message, with the reason, per view, assembly or sheet left in place.</param>
    public static string RemoveResult(int assemblies, int views, int sheets, IReadOnlyList<string> kept)
    {
        var text = new StringBuilder(
            $"Assemblies removed: {assemblies}    Views removed: {views}    Sheets removed: {sheets}");
        if (kept.Count > 0)
        {
            text.AppendLine().AppendLine().Append($"Kept ({kept.Count})");
            foreach (var line in kept) text.AppendLine().Append(line);
        }
        return text.ToString();
    }
}
