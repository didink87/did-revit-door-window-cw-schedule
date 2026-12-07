using Autodesk.Revit.DB;
using DwcSchedule.Core;

namespace DwcSchedule.Revit.Build;

/// <summary>Draws a <see cref="Drawing"/> in a legend view. The view must already have its final scale.</summary>
public static class LegendRenderer
{
    private const string Thin = "DID-SCH Thin";
    private const string Medium = "DID-SCH Medium";
    private const string DimensionTypeName = "DID Schedule";
    private const double BodyTextMm = 2.0;
    private const double TitleTextMm = 3.5;
    private const double MinLengthMm = 1;
    // The invisible line a dimension refers to, in model mm: barely longer than Revit's shortest curve, because
    // image export shows invisible lines.
    private const double WitnessMm = 2;
    // Revit's glyphs are wider than the 0.6 x size LegendComposer lays out with, and sit lower than the top it
    // gives (seen in exported images): narrow them and raise them by this share of the text size.
    private const double WidthFactor = 0.8;
    private const double RiseRatio = 0.3;

    public static IReadOnlyList<ElementId> Render(View view, Drawing drawing)
    {
        var doc = view.Document;
        return Transactions.Run(doc, "Draw legend", () =>
        {
            var thin = LineStyle(doc, Thin, 1);
            var medium = LineStyle(doc, Medium, 4);
            var invisible = InvisibleLines(doc);
            var body = TextType(doc, "DID-SCH 2.0", BodyTextMm);
            var title = TextType(doc, "DID-SCH 3.5", TitleTextMm);
            var dimensions = OwnDimensionType(doc);
            var ids = new List<ElementId>();

            DetailCurve Draw(Pt a, Pt b, GraphicsStyle style)
            {
                var curve = doc.Create.NewDetailCurve(view, Line.CreateBound(At(a), At(b)));
                curve.LineStyle = style;
                ids.Add(curve.Id);
                return curve;
            }

            foreach (var primitive in drawing.Primitives)
            {
                switch (primitive)
                {
                    case LinePrim line when Distance(line.A, line.B) >= MinLengthMm:
                        Draw(line.A, line.B, line.Kind is LineKind.Floor or LineKind.Outline ? medium : thin);
                        break;
                    case TextPrim text when !string.IsNullOrWhiteSpace(text.Text):
                        var size = text.Size == TextSize.Title ? TitleTextMm : BodyTextMm;
                        var top = text.TopLeft with { Y = text.TopLeft.Y + RiseRatio * size * view.Scale };
                        var options = new TextNoteOptions
                        {
                            TypeId = text.Size == TextSize.Title ? title : body,
                            HorizontalAlignment = text.Centered ? HorizontalTextAlignment.Center : HorizontalTextAlignment.Left,
                            VerticalAlignment = VerticalTextAlignment.Top
                        };
                        ids.Add(TextNote.Create(doc, view.Id, At(top), text.Text.Replace('\n', '\r'), options).Id);
                        break;
                    case DimPrim dim:
                        Dimension(dim);
                        break;
                }
            }
            return ids;

            void Dimension(DimPrim dim)
            {
                var horizontal = dim.Axis == DimAxis.Horizontal;
                if (Math.Abs(horizontal ? dim.B.X - dim.A.X : dim.B.Y - dim.A.Y) < MinLengthMm) return;
                var witness = Math.CopySign(WitnessMm, dim.OffsetMm);
                var references = new ReferenceArray();
                foreach (var end in new[] { dim.A, dim.B })
                {
                    var tip = horizontal ? end with { Y = end.Y + witness } : end with { X = end.X + witness };
                    references.Append(Draw(end, tip, invisible).GeometryCurve.Reference);
                }
                var from = horizontal ? new Pt(dim.A.X, dim.A.Y + dim.OffsetMm) : new Pt(dim.A.X + dim.OffsetMm, dim.A.Y);
                var to = horizontal ? new Pt(dim.B.X, from.Y) : new Pt(from.X, dim.B.Y);
                ids.Add(doc.Create.NewDimension(view, Line.CreateBound(At(from), At(to)), references, dimensions).Id);
            }
        });
    }

    private static XYZ At(Pt p) => new(Feet(p.X), Feet(p.Y), 0);

    private static double Feet(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);

    private static double Distance(Pt a, Pt b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static GraphicsStyle LineStyle(Document doc, string name, int weight)
    {
        var lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        Category style;
        if (lines.SubCategories.Contains(name))
            style = lines.SubCategories.get_Item(name);
        else
        {
            // The map read above does not see a subcategory added afterwards: keep the returned one.
            style = doc.Settings.Categories.NewSubcategory(lines, name);
            style.SetLineWeight(weight, GraphicsStyleType.Projection);
        }
        return style.GetGraphicsStyle(GraphicsStyleType.Projection);
    }

    /// <summary>Not among the styles a legend offers, but assignable.</summary>
    private static GraphicsStyle InvisibleLines(Document doc) =>
        new FilteredElementCollector(doc).OfClass(typeof(GraphicsStyle)).Cast<GraphicsStyle>()
            .First(s => s.GraphicsStyleType == GraphicsStyleType.Projection
                        && s.GraphicsStyleCategory?.Id.Value == (long)BuiltInCategory.OST_InvisibleLines);

    /// <summary>A copy of the project's linear dimension type with body-sized text and thin lines.</summary>
    private static DimensionType OwnDimensionType(Document doc)
    {
        var types = new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>()
            .Where(t => t.StyleType == DimensionStyleType.Linear).ToList();
        if (types.FirstOrDefault(t => t.Name == DimensionTypeName) is { } existing) return existing;

        var source = doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.LinearDimensionType)) as DimensionType
                     ?? types.First(t => !string.IsNullOrEmpty(t.Name));
        var type = (DimensionType)source.Duplicate(DimensionTypeName);
        type.get_Parameter(BuiltInParameter.TEXT_SIZE).Set(Feet(BodyTextMm));
        type.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE)?.Set(WidthFactor);
        type.get_Parameter(BuiltInParameter.LINE_PEN)?.Set(1);
        type.get_Parameter(BuiltInParameter.TICK_MARK_PEN)?.Set(1);
        return type;
    }

    private static ElementId TextType(Document doc, string name, double sizeMm)
    {
        var types = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().ToList();
        if (types.FirstOrDefault(t => t.Name == name) is { } existing) return existing.Id;

        var source = (TextNoteType)(doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType)) ?? types.First());
        var type = (TextNoteType)source.Duplicate(name);
        type.get_Parameter(BuiltInParameter.TEXT_SIZE).Set(Feet(sizeMm));
        type.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE).Set(WidthFactor);
        // Transparent, so a label does not hide the lines behind it.
        type.get_Parameter(BuiltInParameter.TEXT_BACKGROUND)?.Set(1);
        type.get_Parameter(BuiltInParameter.TEXT_BOX_VISIBILITY)?.Set(0);
        return type.Id;
    }
}
