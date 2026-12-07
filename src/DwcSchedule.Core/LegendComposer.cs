using System.Globalization;

namespace DwcSchedule.Core;

/// <summary>
/// Lays out one legend around its elevation: from the top the title tag, the elevation, the width dimension,
/// the floor plan and the tables. The floor is at y = 0 and the opening is centred on x = 0.
/// </summary>
public static class LegendComposer
{
    // Paper millimetres, multiplied by the view scale.
    internal const double BodyText = 2.0;
    private const double TitleText = 3.5;
    internal const double CharWidthRatio = 0.6;
    internal const double LineHeightRatio = 1.6;
    private const double MinTableWidth = 70;
    private const double NameColumnRatio = 0.4;
    internal const double DimensionGap = 8;
    private const double FramePadding = 5;
    private const double FloorOverhang = 10;
    private const double BlockGap = 6;
    private const double CellPadding = 1;
    private const double TagPadding = 2;

    private const int CircleSegments = 24;
    private const double SillToleranceMm = 0.5;

    private static readonly double[] PanelColumns = [0.10, 0.18, 0.37, 0.23, 0.12];
    private static readonly double[] MullionColumns = [0.88, 0.12];

    /// <summary>The move that puts the opening anchor of a legend component on x = 0 at sill height.</summary>
    public static (double Dx, double Dy) ElevationOffset(ScheduleItem item, Pt openingAnchor) =>
        (-openingAnchor.X, item.SillMm - openingAnchor.Y);

    /// <param name="content">The visible elevation, already in place.</param>
    /// <param name="plan">The floor plan, already in place below the width dimension.</param>
    /// <param name="extra">Primitives drawn by the caller, such as a curtain wall elevation.</param>
    /// <param name="measured">The drawn shape, when it is to be dimensioned instead of the item's width and height.</param>
    public static Drawing Compose(ScheduleItem item, ScheduleSettings s, Box content, Box? plan,
        IReadOnlyList<Primitive> extra, Box? measured = null)
    {
        double scale = s.Scale;
        var primitives = new List<Primitive>(extra)
        {
            new LinePrim(new Pt(content.MinX - FloorOverhang * scale, 0),
                new Pt(content.MaxX + FloorOverhang * scale, 0), LineKind.Floor)
        };
        if (s.Dimensions)
            primitives.AddRange(Dimensions(item, content, extra, scale, measured));

        var drawn = primitives.Select(p => Extent(p, scale)).Append(content);
        if (plan is not null)
            drawn = drawn.Append(plan);
        var body = Union(drawn);

        var tag = Tag(item, s, body.MaxY + BlockGap * scale);
        var tables = Tables(item, s, content, body.MinY - BlockGap * scale);
        primitives.AddRange(tag);
        primitives.AddRange(tables);

        var bounds = Union(tag.Concat(tables).Select(p => Extent(p, scale)).Append(body));
        if (s.Frame)
        {
            var pad = FramePadding * scale;
            bounds = new Box(bounds.MinX - pad, bounds.MinY - pad, bounds.MaxX + pad, bounds.MaxY + pad);
            primitives.AddRange(Rectangle(bounds, LineKind.Frame));
        }
        return new Drawing(primitives, bounds);
    }

    /// <summary>Overall width, height and sill, placed outside any dimensions the caller already drew.</summary>
    private static IEnumerable<Primitive> Dimensions(ScheduleItem item, Box content,
        IReadOnlyList<Primitive> extra, double scale, Box? measured)
    {
        // A curtain wall elevation always starts on the floor.
        var sill = item.Category == ScheduleCategory.CurtainWall ? 0 : item.SillMm;
        var half = item.WidthMm / 2;
        var (x0, x1) = measured is null ? (-half, half) : (measured.MinX, measured.MaxX);
        var head = measured?.MaxY ?? sill + item.HeightMm;
        var gap = DimensionGap * scale;
        var chains = extra.OfType<DimPrim>().ToList();

        var below = chains.Where(d => d.Axis == DimAxis.Horizontal).Select(d => d.A.Y + d.OffsetMm)
            .Append(content.MinY).Append(0).Min() - gap;
        var verticals = chains.Where(d => d.Axis == DimAxis.Vertical).Select(d => d.A.X + d.OffsetMm).ToList();
        var right = verticals.Append(content.MaxX).Max() + gap;
        var left = verticals.Append(content.MinX).Min() - gap;

        yield return new DimPrim(new Pt(x0, sill), new Pt(x1, sill), below - sill, DimAxis.Horizontal);
        yield return new DimPrim(new Pt(x1, sill), new Pt(x1, head), right - x1, DimAxis.Vertical);
        if (Math.Abs(sill) > SillToleranceMm)
            yield return new DimPrim(new Pt(x0, 0), new Pt(x0, sill), left - x0, DimAxis.Vertical);
    }

    /// <summary>The title slots, centred, with their outline; the whole block starts at <paramref name="bottom"/>.</summary>
    private static List<Primitive> Tag(ScheduleItem item, ScheduleSettings s, double bottom)
    {
        var result = new List<Primitive>();
        var slots = s.Title.Where(t => !string.IsNullOrWhiteSpace(t.Key)).ToList();
        if (s.TagStyle == TagStyle.None || slots.Count == 0)
            return result;

        double scale = s.Scale;
        var texts = slots.Select((slot, i) =>
        {
            var size = i == 0 ? TextSize.Title : TextSize.Body;
            var text = Wrap(slot.Prefix + FieldCatalog.Value(item, slot.Key),
                MaxChars(MinTableWidth * scale, size, scale));
            return (Text: text, Size: size, Extent: Extent(new TextPrim(new Pt(0, 0), text, size, true), scale));
        }).ToList();

        var pad = TagPadding * scale;
        var halfWidth = texts.Max(t => t.Extent.MaxX) + pad;
        var halfHeight = texts.Sum(t => -t.Extent.MinY) / 2 + pad;
        var radius = Math.Sqrt(halfWidth * halfWidth + halfHeight * halfHeight);
        var centre = bottom + (s.TagStyle == TagStyle.Circle ? radius : halfHeight);

        var y = centre + halfHeight - pad;
        foreach (var t in texts)
        {
            result.Add(new TextPrim(new Pt(0, y), t.Text, t.Size, true));
            y += t.Extent.MinY;
        }

        switch (s.TagStyle)
        {
            case TagStyle.Square:
                result.AddRange(Rectangle(new Box(-halfWidth, bottom, halfWidth, centre + halfHeight), LineKind.Table));
                break;
            case TagStyle.Circle:
                Pt OnCircle(int i)
                {
                    var angle = 2 * Math.PI * (i % CircleSegments) / CircleSegments;
                    return new Pt(radius * Math.Cos(angle), centre + radius * Math.Sin(angle));
                }
                result.AddRange(Enumerable.Range(0, CircleSegments)
                    .Select(i => new LinePrim(OnCircle(i), OnCircle(i + 1), LineKind.Table)));
                break;
            case TagStyle.Line:
                result.Add(new LinePrim(new Pt(-halfWidth, bottom), new Pt(halfWidth, bottom), LineKind.Table));
                break;
        }
        return result;
    }

    /// <summary>The field table and, for a curtain wall, the panel and mullion tables below it.</summary>
    private static List<Primitive> Tables(ScheduleItem item, ScheduleSettings s, Box content, double top)
    {
        double scale = s.Scale;
        var width = Math.Max(MinTableWidth * scale, content.MaxX - content.MinX);
        var result = new List<Primitive>();

        void Add(double[] columns, IReadOnlyList<string[]> rows)
        {
            if (rows.Count == 0)
                return;
            result.AddRange(Table(columns, rows, width, top, scale, out var bottom));
            top = bottom - BlockGap * scale;
        }

        Add([NameColumnRatio, 1 - NameColumnRatio], s.TableFields
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => new[] { Label(s, key), FieldCatalog.Value(item, key) })
            .ToList());

        if (item.Category != ScheduleCategory.CurtainWall || item.Layout is not { } layout)
            return result;

        var panels = PanelNumbering.Number(layout).GroupBy(n => n.Label).Select(g =>
        {
            var r = g.First().Rect;
            return new[]
            {
                g.Key, KindName(r.Kind), r.TypeName,
                $"{Whole(r.U1 - r.U0)} x {Whole(r.V1 - r.V0)}", Whole(g.Count())
            };
        }).ToList();
        if (panels.Count > 0)
            Add(PanelColumns, panels.Prepend(["No", "Kind", "Type", "Size", "Count"]).ToList());

        var mullions = layout.Mullions.GroupBy(m => m.TypeName, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new[] { g.Key, Whole(g.Count()) })
            .ToList();
        if (mullions.Count > 0)
            Add(MullionColumns, mullions.Prepend(["Mullion", "Count"]).ToList());

        return result;
    }

    /// <summary>A ruled table centred on x = 0; cell text wraps and the row grows to hold it.</summary>
    private static List<Primitive> Table(double[] columns, IReadOnlyList<string[]> rows, double width,
        double top, double scale, out double bottom)
    {
        var result = new List<Primitive>();
        var edges = new double[columns.Length + 1];
        edges[0] = -width / 2;
        for (var c = 0; c < columns.Length; c++)
            edges[c + 1] = edges[c] + columns[c] * width;

        var lineHeight = BodyText * LineHeightRatio * scale;
        var textInset = (lineHeight - BodyText * scale) / 2;

        void Rule(double x0, double y0, double x1, double y1) =>
            result.Add(new LinePrim(new Pt(x0, y0), new Pt(x1, y1), LineKind.Table));

        var y = top;
        Rule(edges[0], y, edges[^1], y);
        foreach (var row in rows)
        {
            var lines = 1;
            for (var c = 0; c < columns.Length; c++)
            {
                var cell = Wrap(row[c], MaxChars(edges[c + 1] - edges[c], TextSize.Body, scale));
                if (cell.Length == 0)
                    cell = "-";
                lines = Math.Max(lines, cell.Split('\n').Length);
                result.Add(new TextPrim(new Pt(edges[c] + CellPadding * scale, y - textInset), cell, TextSize.Body, false));
            }
            y -= lines * lineHeight;
            Rule(edges[0], y, edges[^1], y);
        }
        foreach (var x in edges)
            Rule(x, top, x, y);

        bottom = y;
        return result;
    }

    private static string Label(ScheduleSettings s, string key) =>
        s.Labels.TryGetValue(key, out var label) && !string.IsNullOrWhiteSpace(label)
            ? label
            : FieldCatalog.DefaultLabel(key);

    private static string KindName(CwKind kind) => kind switch
    {
        CwKind.EmptyPanel => "Empty",
        CwKind.WallPanel => "Wall",
        _ => kind.ToString()
    };

    private static string Whole(double value) =>
        ((long)Math.Round(value, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);

    private static double Height(TextSize size) => size == TextSize.Title ? TitleText : BodyText;

    private static int MaxChars(double width, TextSize size, double scale) =>
        Math.Max(1, (int)((width - 2 * CellPadding * scale) / (Height(size) * CharWidthRatio * scale) + 1e-9));

    /// <summary>Breaks at spaces where possible; a word longer than a line is cut.</summary>
    private static string Wrap(string text, int maxChars)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var rest = paragraph.Trim();
            while (rest.Length > maxChars)
            {
                var space = rest.LastIndexOf(' ', maxChars);
                var cut = space > 0 ? space : maxChars;
                lines.Add(rest[..cut].TrimEnd());
                rest = rest[cut..].TrimStart();
            }
            if (rest.Length > 0)
                lines.Add(rest);
        }
        return string.Join('\n', lines);
    }

    private static IEnumerable<Primitive> Rectangle(Box b, LineKind kind)
    {
        Pt a = new(b.MinX, b.MinY), c = new(b.MaxX, b.MaxY), right = new(b.MaxX, b.MinY), left = new(b.MinX, b.MaxY);
        return [new LinePrim(a, right, kind), new LinePrim(right, c, kind), new LinePrim(c, left, kind), new LinePrim(left, a, kind)];
    }

    /// <summary>The area a primitive covers; text sizes are estimates.</summary>
    private static Box Extent(Primitive primitive, double scale)
    {
        switch (primitive)
        {
            case LinePrim l:
                return Around(l.A, l.B);
            case TextPrim t:
                var lines = t.Text.Split('\n');
                var width = lines.Max(line => line.Length) * Height(t.Size) * CharWidthRatio * scale;
                var x = t.Centered ? t.TopLeft.X - width / 2 : t.TopLeft.X;
                return new Box(x, t.TopLeft.Y - lines.Length * Height(t.Size) * LineHeightRatio * scale,
                    x + width, t.TopLeft.Y);
            case DimPrim { Axis: DimAxis.Horizontal } d:
                var lineY = d.A.Y + d.OffsetMm;
                return Union([Around(d.A, d.B), Around(new Pt(d.A.X, lineY), new Pt(d.B.X, lineY))]);
            case DimPrim d:
                var lineX = d.A.X + d.OffsetMm;
                // A vertical dimension writes its value to the left of the line.
                var textX = lineX - BodyText * LineHeightRatio * scale;
                return Union([Around(d.A, d.B), Around(new Pt(textX, d.A.Y), new Pt(lineX, d.B.Y))]);
            default:
                throw new ArgumentOutOfRangeException(nameof(primitive));
        }
    }

    private static Box Around(Pt a, Pt b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    private static Box Union(IEnumerable<Box> boxes) => boxes.Aggregate((a, b) =>
        new Box(Math.Min(a.MinX, b.MinX), Math.Min(a.MinY, b.MinY), Math.Max(a.MaxX, b.MaxX), Math.Max(a.MaxY, b.MaxY)));
}
