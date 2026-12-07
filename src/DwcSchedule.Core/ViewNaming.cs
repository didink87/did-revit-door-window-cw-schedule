namespace DwcSchedule.Core;

public static class ViewNaming
{
    private const string Forbidden = "\\:{}[]|;<>?`~";

    /// <summary>Returns a legend view name that is not in <paramref name="taken"/> and adds it there.</summary>
    public static string Name(ScheduleItem item, ISet<string> taken)
    {
        var raw = $"DID-{Grouper.CodePrefix(item.Category)} {item.Code} - {item.FamilyName} - {item.TypeName}";
        var baseName = string.Concat(raw.Where(ch => !Forbidden.Contains(ch)));

        var name = baseName;
        for (var n = 2; !taken.Add(name); n++)
            name = $"{baseName} ({n})";
        return name;
    }
}
