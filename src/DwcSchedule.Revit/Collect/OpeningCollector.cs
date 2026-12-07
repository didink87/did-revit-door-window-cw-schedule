using Autodesk.Revit.DB;
using DwcSchedule.Core;

namespace DwcSchedule.Revit.Collect;

/// <summary>Reads the doors or windows of a model. Never writes to it.</summary>
public static class OpeningCollector
{
    private static readonly (string Key, BuiltInParameter[] Parameters)[] TextFields =
    {
        ("Model", new[] { BuiltInParameter.ALL_MODEL_MODEL }),
        ("Manufacturer", new[] { BuiltInParameter.ALL_MODEL_MANUFACTURER }),
        ("FireRating", new[] { BuiltInParameter.DOOR_FIRE_RATING, BuiltInParameter.FIRE_RATING }),
        ("Description", new[] { BuiltInParameter.ALL_MODEL_DESCRIPTION }),
        ("Cost", new[] { BuiltInParameter.ALL_MODEL_COST }),
        ("TypeComments", new[] { BuiltInParameter.ALL_MODEL_TYPE_COMMENTS })
    };

    public static CollectResult Collect(Document doc, ScheduleCategory category)
    {
        var builtInCategory = category switch
        {
            ScheduleCategory.Door => BuiltInCategory.OST_Doors,
            ScheduleCategory.Window => BuiltInCategory.OST_Windows,
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Only doors and windows.")
        };
        var elements = new FilteredElementCollector(doc).OfCategory(builtInCategory).OfClass(typeof(FamilyInstance))
            .Cast<FamilyInstance>().OrderBy(e => e.Id.Value);
        var lastPhase = doc.Phases.Cast<Phase>().LastOrDefault();

        var instances = new List<OpeningInstance>();
        var skipped = new List<SkippedElement>();
        foreach (var element in elements)
        {
            try
            {
                var symbol = element.Symbol;
                var width = SizeMm(element, BuiltInParameter.FAMILY_WIDTH_PARAM);
                var height = SizeMm(element, BuiltInParameter.FAMILY_HEIGHT_PARAM);
                if (SkipReasonFor(element, width, height) is { } reason)
                {
                    skipped.Add(new SkippedElement(element.Id.Value, $"{symbol.FamilyName}: {symbol.Name}", reason));
                    continue;
                }

                instances.Add(new OpeningInstance(
                    element.Id.Value,
                    symbol.UniqueId,
                    category,
                    symbol.FamilyName,
                    symbol.Name,
                    Text(symbol.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK)),
                    Text(element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)),
                    width,
                    height,
                    Mm(element.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM)?.AsDouble() ?? 0),
                    Rooms(element, lastPhase),
                    Fields(element, symbol),
                    null));
            }
            // One unreadable element must not lose the others.
            catch (Exception e)
            {
                skipped.Add(new SkippedElement(element.Id.Value, $"{element.Name} ({e.Message})", SkipReason.ReadError));
            }
        }
        return new CollectResult(instances, skipped);
    }

    private static SkipReason? SkipReasonFor(FamilyInstance element, double width, double height)
    {
        if (element.DemolishedPhaseId != ElementId.InvalidElementId) return SkipReason.Demolished;
        if (element.DesignOption is { IsPrimary: false }) return SkipReason.SecondaryOption;
        if (element.Host is Wall wall && wall.WallType.Kind == WallKind.Curtain) return SkipReason.CurtainPanelHosted;
        return width <= 0 || height <= 0 ? SkipReason.ZeroSize : null;
    }

    private static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);

    /// <summary>The instance value, else the type value; 0 when neither has one.</summary>
    private static double SizeMm(FamilyInstance element, BuiltInParameter parameter)
    {
        var own = element.get_Parameter(parameter)?.AsDouble() ?? 0;
        return Mm(own > 0 ? own : element.Symbol.get_Parameter(parameter)?.AsDouble() ?? 0);
    }

    internal static string Text(Parameter? parameter) => parameter switch
    {
        null => "",
        { StorageType: StorageType.String } => parameter.AsString() ?? "",
        _ => parameter.AsValueString() ?? ""
    };

    private static List<string> Rooms(FamilyInstance element, Phase? phase)
    {
        if (phase is null) return new List<string>();
        return new[] { element.get_FromRoom(phase)?.Name, element.get_ToRoom(phase)?.Name }
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    internal static Dictionary<string, string> Fields(Element element, ElementType type)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, parameters) in TextFields)
            fields[key] = parameters.Select(p => Text(type.get_Parameter(p))).FirstOrDefault(v => v.Length > 0) ?? "";

        // Instance parameters first: a filled instance value wins over a type parameter of the same name.
        foreach (var parameter in element.Parameters.Cast<Parameter>().Concat(type.Parameters.Cast<Parameter>()))
        {
            if (!parameter.IsShared) continue;
            var key = "param:" + parameter.Definition.Name;
            if (!fields.TryGetValue(key, out var value) || value.Length == 0)
                fields[key] = Text(parameter);
        }
        return fields;
    }
}
