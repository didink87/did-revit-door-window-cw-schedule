namespace DwcSchedule.Core;

/// <summary>Panel labels shared by the curtain wall elevation and its component table.</summary>
public static class PanelNumbering
{
    private const double ToleranceMm = 5;

    /// <summary>
    /// Panels from top to bottom, then left to right. Panels with the same kind, type and size share a label.
    /// </summary>
    public static IReadOnlyList<(CwRect Rect, string Label)> Number(CurtainLayout layout)
    {
        var rows = new List<List<CwRect>>();
        foreach (var panel in layout.Panels.OrderByDescending(p => p.V1))
        {
            if (rows.Count == 0 || rows[^1][0].V1 - panel.V1 > ToleranceMm)
                rows.Add([]);
            rows[^1].Add(panel);
        }

        var distinct = new List<CwRect>();
        var result = new List<(CwRect, string)>();
        foreach (var panel in rows.SelectMany(r => r.OrderBy(p => p.U0)))
        {
            var index = distinct.FindIndex(other => Alike(other, panel));
            if (index < 0)
            {
                index = distinct.Count;
                distinct.Add(panel);
            }
            result.Add((panel, $"P{index + 1}"));
        }
        return result;
    }

    private static bool Alike(CwRect a, CwRect b) =>
        a.Kind == b.Kind
        && a.TypeName == b.TypeName
        && Math.Abs((a.U1 - a.U0) - (b.U1 - b.U0)) <= ToleranceMm
        && Math.Abs((a.V1 - a.V0) - (b.V1 - b.V0)) <= ToleranceMm;
}
