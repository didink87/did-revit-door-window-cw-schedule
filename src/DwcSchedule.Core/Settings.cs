using System.Text.Json;
using System.Text.Json.Serialization;

namespace DwcSchedule.Core;

public enum TagStyle { Square, Circle, Line, None }

/// <summary>One slot of the title tag: a field key and the text written before its value.</summary>
public record TitleSlot(string Key, string Prefix);

/// <summary>User choices for a schedule run. Properties missing from a settings file keep their initial value.</summary>
public record ScheduleSettings
{
    public TitleSlot[] Title { get; init; } =
        [new("TypeMark", ""), new("FamilyType", ""), new("Count", "Count: ")];

    public List<string> TableFields { get; init; } = ["Width", "Height", "Location", "Count"];

    /// <summary>Field key to label, for labels that replace the default one.</summary>
    public Dictionary<string, string> Labels { get; init; } = new();

    public TagStyle TagStyle { get; init; } = TagStyle.Square;
    public int Scale { get; init; } = 50;
    public bool FloorPlan { get; init; }
    public bool Dimensions { get; init; } = true;
    public bool Frame { get; init; } = true;
    public bool Interior { get; init; } = true;

    /// <summary>Section and 3D views through Revit assemblies. Off by default: it changes the model.</summary>
    public bool AssemblyViews { get; init; }
    public MarkSource MarkSource { get; init; } = MarkSource.TypeMark;
    public ScheduleCategory LastCategory { get; init; } = ScheduleCategory.Door;

    /// <summary>A new instance on every call, so its collections are never shared.</summary>
    public static ScheduleSettings Default => new();
}

/// <summary>Reads and writes <see cref="ScheduleSettings"/> as JSON.</summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Never throws for a bad file: returns the defaults and a warning instead.</summary>
    public static (ScheduleSettings Settings, string? Warning) Load(string path)
    {
        if (!File.Exists(path))
            return (ScheduleSettings.Default, null);
        try
        {
            var settings = JsonSerializer.Deserialize<ScheduleSettings>(File.ReadAllText(path), Options);
            return settings is null
                ? (ScheduleSettings.Default, Warning(path, "the file holds no settings"))
                : (Repair(settings), null);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return (ScheduleSettings.Default, Warning(path, e.Message));
        }
    }

    public static void Save(string path, ScheduleSettings settings)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (folder is not null)
            Directory.CreateDirectory(folder);
        File.WriteAllText(path, JsonSerializer.Serialize(settings, Options));
    }

    /// <summary>Like <see cref="Save"/>, but returns a message instead of throwing when the file cannot be written.</summary>
    public static string? TrySave(string path, ScheduleSettings settings)
    {
        try
        {
            Save(path, settings);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not save settings to '{path}'. {e.Message}";
        }
    }

    /// <summary>Copies a file that is about to be replaced to "path.bak"; returns a message when that fails.</summary>
    public static string? TryBackup(string path)
    {
        try
        {
            File.Copy(path, path + ".bak", overwrite: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not back up '{path}'. {e.Message}";
        }
    }

    private static string Warning(string path, string reason) =>
        $"Could not read settings from '{path}'; default settings are used. {reason}";

    /// <summary>Replaces values that are valid JSON but unusable, such as null lists or a zero scale.</summary>
    private static ScheduleSettings Repair(ScheduleSettings s)
    {
        var d = ScheduleSettings.Default;
        return s with
        {
            Title = s.Title?.Select(t => new TitleSlot(t?.Key ?? "", t?.Prefix ?? "")).ToArray() ?? d.Title,
            TableFields = s.TableFields?.Where(f => f is not null).ToList() ?? d.TableFields,
            Labels = s.Labels?.Where(l => l.Value is not null).ToDictionary(l => l.Key, l => l.Value) ?? d.Labels,
            TagStyle = Enum.IsDefined(s.TagStyle) ? s.TagStyle : d.TagStyle,
            Scale = s.Scale > 0 ? s.Scale : d.Scale,
            MarkSource = Enum.IsDefined(s.MarkSource) ? s.MarkSource : d.MarkSource,
            LastCategory = Enum.IsDefined(s.LastCategory) ? s.LastCategory : d.LastCategory
        };
    }
}
