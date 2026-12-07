namespace DwcSchedule.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "DwcScheduleTests-" + Guid.NewGuid().ToString("N"));

    private string File_(string? content = null)
    {
        var path = Path.Combine(_folder, "settings.json");
        if (content is null) return path;
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    [Fact]
    public void Default_values()
    {
        var s = ScheduleSettings.Default;

        Assert.Equal(
            [new TitleSlot("TypeMark", ""), new TitleSlot("FamilyType", ""), new TitleSlot("Count", "Count: ")],
            s.Title);
        Assert.Equal(["Width", "Height", "Location", "Count"], s.TableFields);
        Assert.Empty(s.Labels);
        Assert.Equal(TagStyle.Square, s.TagStyle);
        Assert.Equal(50, s.Scale);
        Assert.False(s.FloorPlan);
        Assert.True(s.Dimensions);
        Assert.True(s.Frame);
        Assert.True(s.Interior);
        Assert.False(s.AssemblyViews);
        Assert.Equal(MarkSource.TypeMark, s.MarkSource);
        Assert.Equal(ScheduleCategory.Door, s.LastCategory);
    }

    [Fact]
    public void Default_is_not_shared_between_callers()
    {
        ScheduleSettings.Default.TableFields.Add("Model");
        ScheduleSettings.Default.Labels["Width"] = "W";

        Assert.DoesNotContain("Model", ScheduleSettings.Default.TableFields);
        Assert.Empty(ScheduleSettings.Default.Labels);
    }

    [Fact]
    public void Roundtrip_settings()
    {
        var saved = new ScheduleSettings
        {
            Title = [new TitleSlot("Family", "F: "), new TitleSlot("param:Unit", ""), new TitleSlot("Count", "n=")],
            TableFields = ["param:Unit", "Model"],
            Labels = new Dictionary<string, string> { ["Model"] = "Tipe" },
            TagStyle = TagStyle.Circle,
            Scale = 25,
            FloorPlan = true,
            Dimensions = false,
            Frame = false,
            Interior = false,
            AssemblyViews = true,
            MarkSource = MarkSource.Mark,
            LastCategory = ScheduleCategory.CurtainWall
        };
        var path = File_();

        SettingsStore.Save(path, saved);
        var (loaded, warning) = SettingsStore.Load(path);

        Assert.Null(warning);
        Assert.Equal(saved.Title, loaded.Title);
        Assert.Equal(saved.TableFields, loaded.TableFields);
        Assert.Equal(saved.Labels, loaded.Labels);
        Assert.Equal(TagStyle.Circle, loaded.TagStyle);
        Assert.Equal(25, loaded.Scale);
        Assert.True(loaded.FloorPlan);
        Assert.False(loaded.Dimensions);
        Assert.False(loaded.Frame);
        Assert.False(loaded.Interior);
        Assert.True(loaded.AssemblyViews);
        Assert.Equal(MarkSource.Mark, loaded.MarkSource);
        Assert.Equal(ScheduleCategory.CurtainWall, loaded.LastCategory);
        Assert.Contains("\"Circle\"", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("{oops")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1,2]")]
    [InlineData("{\"Scale\":\"big\"}")]
    [InlineData("{\"TagStyle\":\"Hexagon\"}")]
    public void Corrupt_file_gives_default_with_warning(string content)
    {
        var (settings, warning) = SettingsStore.Load(File_(content));

        AssertDefault(settings);
        Assert.NotNull(warning);
    }

    [Fact]
    public void Missing_file_gives_default_without_warning()
    {
        var (settings, warning) = SettingsStore.Load(File_());

        AssertDefault(settings);
        Assert.Null(warning);
    }

    [Fact]
    public void Partial_json_keeps_defaults()
    {
        var (settings, warning) = SettingsStore.Load(File_("{\"Scale\":20}"));

        Assert.Null(warning);
        Assert.Equal(20, settings.Scale);
        AssertDefault(settings with { Scale = 50 });
    }

    [Fact]
    public void Invalid_values_fall_back_to_defaults()
    {
        var (settings, warning) = SettingsStore.Load(File_(
            "{\"Title\":null,\"TableFields\":null,\"Labels\":null,\"Scale\":0,\"TagStyle\":99,\"MarkSource\":99,\"LastCategory\":99}"));

        Assert.Null(warning);
        AssertDefault(settings);
    }

    [Fact]
    public void Null_entries_are_cleaned()
    {
        var (settings, _) = SettingsStore.Load(File_(
            "{\"Title\":[null,{\"Key\":\"Count\"}],\"TableFields\":[\"Width\",null],\"Labels\":{\"Width\":null,\"Height\":\"H\"}}"));

        Assert.Equal([new TitleSlot("", ""), new TitleSlot("Count", "")], settings.Title);
        Assert.Equal(["Width"], settings.TableFields);
        Assert.Equal(new Dictionary<string, string> { ["Height"] = "H" }, settings.Labels);
    }

    private static void AssertDefault(ScheduleSettings actual)
    {
        var expected = ScheduleSettings.Default;
        Assert.Equal(expected.Title, actual.Title);
        Assert.Equal(expected.TableFields, actual.TableFields);
        Assert.Equal(expected.Labels, actual.Labels);
        Assert.Equal(
            expected with { Title = actual.Title, TableFields = actual.TableFields, Labels = actual.Labels },
            actual);
    }

    [Fact]
    public void TrySave_writes_the_file()
    {
        Assert.Null(SettingsStore.TrySave(File_(), ScheduleSettings.Default with { Scale = 25 }));

        Assert.Equal(25, SettingsStore.Load(File_()).Settings.Scale);
    }

    [Fact]
    public void TrySave_reports_an_io_error()
    {
        // A file stands where the folder should be.
        var blocker = File_("x");

        var error = SettingsStore.TrySave(Path.Combine(blocker, "settings.json"), ScheduleSettings.Default);

        Assert.Contains("Could not save settings", error);
    }

    [Fact]
    public void TryBackup_keeps_a_copy_of_the_file()
    {
        var path = File_("{ broken");

        Assert.Null(SettingsStore.TryBackup(path));

        Assert.Equal("{ broken", File.ReadAllText(path + ".bak"));
    }

    [Fact]
    public void TryBackup_reports_a_file_it_cannot_copy()
    {
        var path = File_("{ broken");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Contains("Could not back up", SettingsStore.TryBackup(path));
    }
}
