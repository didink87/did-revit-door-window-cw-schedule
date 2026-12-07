namespace DwcSchedule.Core;

public enum ScheduleCategory { Door, Window, CurtainWall }

public enum CwKind { Panel, EmptyPanel, Door, Window, WallPanel, Mullion }

/// <param name="Outline">The polygon of a non-rectangular part; null means the rectangle U0..V1, its bounding box.</param>
public record CwRect(double U0, double V0, double U1, double V1, string TypeName, CwKind Kind,
    IReadOnlyList<(double U, double V)>? Outline = null);

/// <summary>The plan shape of a curved wall, whose layout U runs along the arc.</summary>
/// <param name="Concave">False when the wall bulges towards the viewer of the layout (the exterior, unmirrored).</param>
public record CwArc(double RadiusMm, double SweepDegrees, bool Concave = false);

public record CurtainLayout(IReadOnlyList<CwRect> Panels, IReadOnlyList<CwRect> Mullions, CwArc? Arc = null)
{
    /// <summary>Mirrors U across a wall of the given width (exterior view to interior view).</summary>
    public CurtainLayout Mirror(double width)
    {
        CwRect Flip(CwRect r) => r with
        {
            U0 = width - r.U1,
            U1 = width - r.U0,
            Outline = r.Outline?.Select(p => (width - p.U, p.V)).ToList()
        };
        return new CurtainLayout(Panels.Select(Flip).ToList(), Mullions.Select(Flip).ToList(),
            Arc is null ? null : Arc with { Concave = !Arc.Concave });
    }
}

public enum MarkSource { TypeMark, Mark }

public enum GroupWarningKind { BlankMark, MarkConflict }

public record GroupWarning(GroupWarningKind Kind, string Mark, IReadOnlyList<long> ElementIds);

public record GroupResult(IReadOnlyList<ScheduleItem> Items, IReadOnlyList<GroupWarning> Warnings);

public record OpeningInstance(
    long ElementId,
    string TypeUid,
    ScheduleCategory Category,
    string FamilyName,
    string TypeName,
    string TypeMark,
    string Mark,
    double WidthMm,
    double HeightMm,
    double SillMm,
    IReadOnlyList<string> Rooms,
    IReadOnlyDictionary<string, string> Fields,
    CurtainLayout? Layout);

public record ScheduleItem(
    string GroupKey,
    ScheduleCategory Category,
    string TypeUid,
    string Code,
    string FamilyName,
    string TypeName,
    double WidthMm,
    double HeightMm,
    double SillMm,
    bool SillVaries,
    int Count,
    IReadOnlyList<string> Rooms,
    IReadOnlyDictionary<string, string> Fields,
    CurtainLayout? Layout,
    long SampleElementId,
    IReadOnlyList<long> ElementIds,
    IReadOnlyList<string> Marks);

public enum SkipReason { ZeroSize, CurtainPanelHosted, CurvedCurtainWall, NoGeometry, Demolished, SecondaryOption, ReadError }

public record SkippedElement(long ElementId, string Label, SkipReason Reason);

public record CollectResult(IReadOnlyList<OpeningInstance> Instances, IReadOnlyList<SkippedElement> Skipped);
