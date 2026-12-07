using System.Globalization;

namespace DwcSchedule.Core;

/// <summary>The fields a legend can show: built-in keys plus shared parameters as <c>param:{name}</c>.</summary>
public static class FieldCatalog
{
    private const string ParamPrefix = "param:";
    private const string Empty = "-";

    private static readonly (string Key, string Label)[] BuiltIn =
    [
        ("Location", "Location"),
        ("Width", "Width"),
        ("Height", "Height"),
        ("Dimensions", "Dimensions"),
        ("SillHeight", "Sill Height"),
        ("Model", "Model"),
        ("Manufacturer", "Manufacturer"),
        ("FireRating", "Fire Rating"),
        ("Description", "Description"),
        ("Cost", "Cost"),
        ("TypeComments", "Type Comments"),
        ("TypeMark", "Type Mark"),
        ("Family", "Family"),
        ("Type", "Type"),
        ("FamilyType", "Family + Type"),
        ("Count", "Count"),
        ("PanelCount", "Panel Count"),
        ("PanelTypes", "Panel Types"),
        ("MullionTypes", "Mullion Types")
    ];

    private static readonly string[] CurtainOnly = ["PanelCount", "PanelTypes", "MullionTypes"];

    public static IReadOnlyList<string> Keys(ScheduleCategory category, IEnumerable<ScheduleItem> items)
    {
        var builtIn = BuiltIn.Select(f => f.Key)
            .Where(k => category == ScheduleCategory.CurtainWall || !CurtainOnly.Contains(k));
        var shared = items.SelectMany(i => i.Fields.Keys)
            .Where(k => k.StartsWith(ParamPrefix, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ThenBy(k => k, StringComparer.Ordinal);
        return builtIn.Concat(shared).ToList();
    }

    /// <summary>The text shown for a field; "-" when the item has no value for it.</summary>
    public static string Value(ScheduleItem item, string key)
    {
        var curtain = item.Category == ScheduleCategory.CurtainWall ? item.Layout : null;
        var value = key switch
        {
            "Location" => string.Join(", ", item.Rooms),
            "Width" => Millimetres(item.WidthMm),
            "Height" => Millimetres(item.HeightMm),
            "Dimensions" => $"{Millimetres(item.WidthMm)} x {Millimetres(item.HeightMm)}",
            "SillHeight" => Millimetres(item.SillMm) + (item.SillVaries ? " (varies)" : ""),
            "TypeMark" => item.Code,
            "Family" => item.FamilyName,
            "Type" => item.TypeName,
            "FamilyType" => Join(": ", [item.FamilyName, item.TypeName]),
            "Count" => item.Count.ToString(CultureInfo.InvariantCulture),
            "PanelCount" => curtain?.Panels.Count.ToString(CultureInfo.InvariantCulture),
            "PanelTypes" => TypeNames(curtain?.Panels),
            "MullionTypes" => TypeNames(curtain?.Mullions),
            _ => item.Fields.GetValueOrDefault(key)
        };
        return string.IsNullOrWhiteSpace(value) ? Empty : value;
    }

    public static string DefaultLabel(string key)
    {
        if (key.StartsWith(ParamPrefix, StringComparison.Ordinal))
            return key[ParamPrefix.Length..];
        return BuiltIn.FirstOrDefault(f => f.Key == key).Label ?? key;
    }

    private static string Millimetres(double value) =>
        ((long)Math.Round(value, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);

    private static string Join(string separator, IEnumerable<string> parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static string? TypeNames(IReadOnlyList<CwRect>? rects) =>
        rects is null ? null : Join(", ", rects.Select(r => r.TypeName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
}
