namespace DwcSchedule.Core;

public record Pt(double X, double Y);

public record Box(double MinX, double MinY, double MaxX, double MaxY);

public enum LineKind { Floor, Outline, Mullion, Swing, Table, Frame, PlanPanel }

public enum TextSize { Body, Title }

public enum DimAxis { Horizontal, Vertical }

/// <summary>Something to draw in a legend view. All coordinates are model millimetres.</summary>
public abstract record Primitive;

public record LinePrim(Pt A, Pt B, LineKind Kind) : Primitive;

/// <summary>
/// <paramref name="TopLeft"/> is the top-left corner of the text; when <paramref name="Centered"/> it is
/// the top centre. Lines are separated by "\n".
/// </summary>
public record TextPrim(Pt TopLeft, string Text, TextSize Size, bool Centered) : Primitive;

/// <summary>
/// A dimension from A to B. <paramref name="OffsetMm"/> is signed and measured from A to the dimension line:
/// along Y for a horizontal dimension, along X for a vertical one.
/// </summary>
public record DimPrim(Pt A, Pt B, double OffsetMm, DimAxis Axis) : Primitive;

public record Drawing(IReadOnlyList<Primitive> Primitives, Box Bounds);
