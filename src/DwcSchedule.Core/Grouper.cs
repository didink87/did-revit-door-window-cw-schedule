using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DwcSchedule.Core;

/// <summary>Groups opening instances into schedule items and assigns a unique code to each.</summary>
public static class Grouper
{
    private const double OpeningStepMm = 1;
    private const double CurtainStepMm = 5;
    private const string Varies = "Varies";
    private const string Empty = "-";

    private sealed record Candidate(string Key, long Width, long Height, string Mark, List<OpeningInstance> Members)
    {
        public OpeningInstance Sample => Members[0];
        public IEnumerable<long> Ids => Members.Select(m => m.ElementId);
    }

    public static GroupResult Group(IEnumerable<OpeningInstance> instances, MarkSource source)
    {
        // Members are ordered by ElementId so the sample element does not depend on input order.
        var candidates = instances
            .OrderBy(i => i.ElementId)
            .GroupBy(i => Key(i, source))
            .Select(g => ToCandidate(g.Key, g.ToList(), source))
            .OrderBy(c => c.Sample.Category)
            .ThenBy(c => c.Sample.FamilyName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Sample.TypeName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Width)
            .ThenBy(c => c.Height)
            .ThenBy(c => c.Sample.TypeUid, StringComparer.Ordinal)
            .ThenBy(c => c.Key, StringComparer.Ordinal)
            .ToList();

        var warnings = new List<GroupWarning>();
        if (source == MarkSource.Mark)
        {
            var blank = candidates.SelectMany(c => c.Members)
                .Where(m => Clean(m.Mark).Length == 0)
                .Select(m => m.ElementId)
                .Order()
                .ToList();
            if (blank.Count > 0)
                warnings.Add(new GroupWarning(GroupWarningKind.BlankMark, "", blank));
        }

        var codes = new Dictionary<string, string>();
        foreach (var category in candidates.GroupBy(c => c.Sample.Category))
            AssignCodes(category.Key, category.ToList(), codes, warnings);

        return new GroupResult(candidates.Select(c => ToItem(c, codes[c.Key])).ToList(), warnings);
    }

    private static void AssignCodes(ScheduleCategory category, List<Candidate> candidates,
        Dictionary<string, string> codes, List<GroupWarning> warnings)
    {
        var marked = candidates.Where(c => c.Mark.Length > 0)
            .GroupBy(c => c.Mark, StringComparer.Ordinal)
            .ToList();
        var taken = marked.Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var mark in marked)
        {
            var shared = mark.ToList();
            if (shared.Count == 1)
            {
                codes[shared[0].Key] = mark.Key;
                continue;
            }

            var index = 0;
            foreach (var candidate in shared)
            {
                string code;
                do code = $"{mark.Key}-{Letters(index++)}";
                while (!taken.Add(code));
                codes[candidate.Key] = code;
            }
            warnings.Add(new GroupWarning(GroupWarningKind.MarkConflict, mark.Key,
                shared.SelectMany(c => c.Ids).Order().ToList()));
        }

        var number = 0;
        foreach (var candidate in candidates.Where(c => c.Mark.Length == 0))
        {
            string code;
            do code = string.Create(CultureInfo.InvariantCulture, $"{CodePrefix(category)}-{++number:00}");
            while (!taken.Add(code));
            codes[candidate.Key] = code;
        }
    }

    internal static string CodePrefix(ScheduleCategory category) => category switch
    {
        ScheduleCategory.Door => "D",
        ScheduleCategory.Window => "W",
        ScheduleCategory.CurtainWall => "CW",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null)
    };

    /// <summary>0 -> A, 25 -> Z, 26 -> AA.</summary>
    private static string Letters(int index) =>
        (index < 26 ? "" : Letters(index / 26 - 1)) + (char)('A' + index % 26);

    private static string Clean(string value) => value.Trim();

    private static long Round(double value, double step) =>
        (long)Math.Round(value / step, MidpointRounding.AwayFromZero) * (long)step;

    private static double SizeStep(ScheduleCategory category) =>
        category == ScheduleCategory.CurtainWall ? CurtainStepMm : OpeningStepMm;

    private static string Key(OpeningInstance i, MarkSource source)
    {
        var step = SizeStep(i.Category);
        var key = string.Create(CultureInfo.InvariantCulture,
            $"{i.Category}|{i.TypeUid}|{Round(i.WidthMm, step)}x{Round(i.HeightMm, step)}");
        if (i.Category == ScheduleCategory.CurtainWall)
            key += "|" + Signature(i.Layout);
        if (source == MarkSource.Mark && Clean(i.Mark).Length > 0)
            key += "|M:" + Clean(i.Mark);
        return key;
    }

    private static string Signature(CurtainLayout? layout)
    {
        var rects = layout is null ? [] : layout.Panels.Concat(layout.Mullions);
        var lines = rects
            .Select(r => string.Create(CultureInfo.InvariantCulture,
                $"{Round(r.U0, CurtainStepMm)},{Round(r.V0, CurtainStepMm)},{Round(r.U1, CurtainStepMm)},{Round(r.V1, CurtainStepMm)},{r.Kind},{r.TypeName}{Points(r)}"))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (layout?.Arc is { } arc)
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"R{Round(arc.RadiusMm, CurtainStepMm)},{arc.Concave}"));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    /// <summary>Outline vertices, sorted so the start point and winding do not matter.</summary>
    private static string Points(CwRect r) => r.Outline is null
        ? ""
        : "|" + string.Join(';', r.Outline
            .Select(p => string.Create(CultureInfo.InvariantCulture,
                $"{Round(p.U, CurtainStepMm)},{Round(p.V, CurtainStepMm)}"))
            .Order(StringComparer.Ordinal));

    private static Candidate ToCandidate(string key, List<OpeningInstance> members, MarkSource source)
    {
        var sample = members[0];
        var step = SizeStep(sample.Category);
        // In Mark source every member of a group has the same instance mark, or all are blank.
        var mark = source == MarkSource.Mark && Clean(sample.Mark).Length > 0
            ? Clean(sample.Mark)
            : Clean(sample.TypeMark);
        return new Candidate(key, Round(sample.WidthMm, step), Round(sample.HeightMm, step), mark, members);
    }

    private static ScheduleItem ToItem(Candidate c, string code)
    {
        var sills = c.Members
            .GroupBy(m => Round(m.SillMm, OpeningStepMm))
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key)
            .ToList();
        return new ScheduleItem(
            c.Key,
            c.Sample.Category,
            c.Sample.TypeUid,
            code,
            c.Sample.FamilyName,
            c.Sample.TypeName,
            c.Width,
            c.Height,
            sills[0].Key,
            sills.Count > 1,
            c.Members.Count,
            Distinct(c.Members.SelectMany(m => m.Rooms)),
            MergeFields(c.Members),
            c.Sample.Layout,
            c.Sample.ElementId,
            c.Ids.ToList(),
            Distinct(c.Members.Select(m => Clean(m.Mark))));
    }

    private static List<string> Distinct(IEnumerable<string> values) =>
        values.Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static Dictionary<string, string> MergeFields(List<OpeningInstance> members) =>
        members.SelectMany(m => m.Fields.Keys)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(key => key, key =>
            {
                var values = members
                    .Select(m => m.Fields.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : "")
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (values.Count > 1) return Varies;
                return values[0].Length == 0 ? Empty : values[0];
            }, StringComparer.Ordinal);
}
