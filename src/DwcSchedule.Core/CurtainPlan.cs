namespace DwcSchedule.Core;

/// <summary>One panel or mullion cut by the plan: a closed polygon.</summary>
public record CwPlanPart(IReadOnlyList<(double X, double Y)> Outline, CwKind Kind, string? Label);

/// <summary>
/// A horizontal cut through a curtain wall, in mm. The origin is the left end seen from the exterior, X runs
/// along the end-to-end chord and Y is positive towards the interior.
/// </summary>
/// <param name="RadiusMm">Null when the wall is not an arc.</param>
/// <param name="ExteriorUp">Set when the plan is turned, so the exterior faces up on the sheet.</param>
public record CwPlan(IReadOnlyList<CwPlanPart> Parts, double ChordMm, double? RadiusMm, bool ExteriorUp = false);

public static class CurtainPlan
{
    /// <summary>Turns the plan about the middle of its chord, so the interior side faces the reader.</summary>
    public static CwPlan Rotate180(CwPlan plan) => plan with
    {
        ExteriorUp = !plan.ExteriorUp,
        Parts = plan.Parts
            .Select(part => part with { Outline = part.Outline.Select(p => (plan.ChordMm - p.X, -p.Y)).ToList() })
            .ToList()
    };
}
