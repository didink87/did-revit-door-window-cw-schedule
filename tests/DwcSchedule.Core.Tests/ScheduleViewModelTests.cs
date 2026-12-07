namespace DwcSchedule.Core.Tests;

public sealed class ScheduleViewModelTests
{
    private static OpeningInstance Door(long id, string type = "A", string mark = "", string typeMark = "",
        double width = 900, Dictionary<string, string>? fields = null) =>
        new(id, "uid-" + type, ScheduleCategory.Door, "Fam", type, typeMark, mark, width, 2100, 0,
            [], fields ?? new Dictionary<string, string> { ["param:Unit"] = "x" }, null);

    private static ScheduleViewModel Vm(ScheduleSettings? settings = null, params OpeningInstance[] instances) =>
        new(ScheduleCategory.Door,
            instances.Length > 0 ? instances : [Door(101, "A", "M1", "D1"), Door(202, "B", "M2", "D2")],
            [new SkippedElement(9, "Fam: Bad", SkipReason.ReadError)],
            settings ?? ScheduleSettings.Default);

    private static string[] Keys(IEnumerable<FieldRow> fields) => fields.Select(f => f.Key).ToArray();

    [Fact]
    public void Search_matches_mark_and_element_id()
    {
        var vm = Vm();

        vm.Search = "m2";
        Assert.Equal("D2", Assert.Single(vm.Items).Code);

        vm.Search = "101";
        Assert.Equal("D1", Assert.Single(vm.Items).Code);

        vm.Search = "d2";
        Assert.Equal("D2", Assert.Single(vm.Items).Code);

        vm.Search = "";
        Assert.Equal(2, vm.Items.Count);
    }

    [Fact]
    public void Search_does_not_change_what_is_checked()
    {
        var vm = Vm();
        vm.Search = "m2";

        Assert.Equal(2, vm.CheckedItems.Count);
    }

    [Fact]
    public void Changing_mark_source_regroups()
    {
        var vm = Vm(null, Door(1, mark: "P1"), Door(2, mark: "P2"), Door(3, "B"));
        vm.Items.Single(r => r.Item.TypeName == "B").IsChecked = false;
        Assert.Equal(2, vm.Items.Count);

        vm.MarkSource = MarkSource.Mark;

        Assert.Equal(["P1", "P2", "D-01"], vm.Items.Select(r => r.Code));
        Assert.Equal(["P1", "P2"], vm.CheckedItems.Select(i => i.Code));
        Assert.Contains(vm.Warnings, w => w.Contains("3"));
    }

    [Fact]
    public void Unchecked_elements_stay_unchecked_after_switching_back()
    {
        var vm = Vm(ScheduleSettings.Default with { MarkSource = MarkSource.Mark }, Door(1, mark: "P1"), Door(2, mark: "P2"));
        vm.Items.Single(r => r.Code == "P2").IsChecked = false;

        vm.MarkSource = MarkSource.TypeMark;
        vm.MarkSource = MarkSource.Mark;

        Assert.Equal(["P1"], vm.CheckedItems.Select(i => i.Code));

        // Checking again is remembered too.
        vm.Items.Single(r => r.Code == "P2").IsChecked = true;
        vm.MarkSource = MarkSource.TypeMark;
        vm.MarkSource = MarkSource.Mark;
        Assert.Equal(["P1", "P2"], vm.CheckedItems.Select(i => i.Code));
    }

    [Fact]
    public void Add_moves_field_between_lists()
    {
        var vm = Vm();
        Assert.Contains("Model", Keys(vm.AvailableFields));

        vm.Add("Model");
        vm.Add("Model");

        Assert.Equal(["Width", "Height", "Location", "Count", "Model"], Keys(vm.SelectedFields));
        Assert.DoesNotContain("Model", Keys(vm.AvailableFields));

        vm.Remove("Model");
        Assert.DoesNotContain("Model", Keys(vm.SelectedFields));
        Assert.Contains("Model", Keys(vm.AvailableFields));
    }

    [Fact]
    public void Move_clamps_at_ends()
    {
        var vm = Vm();

        vm.Move("Width", -1);
        vm.Move("Count", 5);
        Assert.Equal(["Width", "Height", "Location", "Count"], Keys(vm.SelectedFields));

        vm.Move("Count", -10);
        Assert.Equal(["Count", "Width", "Height", "Location"], Keys(vm.SelectedFields));

        vm.Move("Count", 1);
        Assert.Equal(["Width", "Count", "Height", "Location"], Keys(vm.SelectedFields));
    }

    [Fact]
    public void Apply_ignores_unknown_field_keys()
    {
        var vm = Vm();

        vm.Apply(ScheduleSettings.Default with { TableFields = ["Width", "param:Gone", "Height"] });

        Assert.Equal(["Width", "Height"], Keys(vm.SelectedFields));
        Assert.DoesNotContain("param:Gone", Keys(vm.AvailableFields));
        vm.Move("Height", -1);
        Assert.Equal(["Height", "Width"], Keys(vm.SelectedFields));
        Assert.Contains("param:Gone", vm.ToSettings().TableFields);
        Assert.Equal(["Height", "Width"], vm.BuildSettings().TableFields);
    }

    [Fact]
    public void CanRun_false_without_checked_items()
    {
        var vm = Vm();
        Assert.True(vm.CanRun);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        foreach (var row in vm.Items) row.IsChecked = false;

        Assert.False(vm.CanRun);
        Assert.Empty(vm.CheckedItems);
        Assert.Contains(nameof(vm.CanRun), raised);
    }

    [Fact]
    public void CheckAll_only_touches_the_filtered_rows()
    {
        var vm = Vm();
        vm.Search = "m2";

        vm.CheckAll(false);

        Assert.Equal("D1", Assert.Single(vm.CheckedItems).Code);
    }

    [Fact]
    public void Roundtrip_ToSettings_Apply()
    {
        var vm = Vm();
        vm.Add("param:Unit");
        vm.SetLabel("Width", "W");
        vm.Title[0].Prefix = "No. ";
        vm.Title[1].Key = "";
        vm.TagStyle = TagStyle.Circle;
        vm.Scale = 25;
        vm.Interior = false;
        vm.FloorPlan = true;
        vm.Dimensions = false;
        vm.Frame = false;
        vm.MarkSource = MarkSource.Mark;
        var saved = vm.ToSettings();

        var other = Vm();
        other.Apply(saved);
        var again = other.ToSettings();

        Assert.Equal(saved.Title, again.Title);
        Assert.Equal(saved.TableFields, again.TableFields);
        Assert.Equal(saved.Labels, again.Labels);
        Assert.Equal(saved with { Title = [], TableFields = [], Labels = new() },
            again with { Title = [], TableFields = [], Labels = new() },
            new ScalarComparer());
        Assert.Equal("W", other.SelectedFields.Single(f => f.Key == "Width").Label);
        Assert.Equal(MarkSource.Mark, other.MarkSource);
    }

    private sealed class ScalarComparer : IEqualityComparer<ScheduleSettings>
    {
        private static object Scalars(ScheduleSettings s) =>
            (s.TagStyle, s.Scale, s.AssemblyViews, s.FloorPlan, s.Dimensions, s.Frame, s.Interior, s.MarkSource, s.LastCategory);

        public bool Equals(ScheduleSettings? a, ScheduleSettings? b) => Scalars(a!).Equals(Scalars(b!));
        public int GetHashCode(ScheduleSettings s) => Scalars(s).GetHashCode();
    }

    [Fact]
    public void Blank_or_default_label_is_not_saved()
    {
        var vm = Vm();
        vm.SetLabel("Width", "W");
        vm.SetLabel("Width", "  ");
        vm.SetLabel("Height", "Height");

        Assert.Empty(vm.ToSettings().Labels);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Title_always_has_three_slots(int count)
    {
        var slots = Enumerable.Range(0, count).Select(_ => new TitleSlot("Family", "")).ToArray();

        var vm = Vm(ScheduleSettings.Default with { Title = slots });

        Assert.Equal(3, vm.Title.Count);
        Assert.Equal(3, vm.ToSettings().Title.Length);
    }

    [Fact]
    public void Unknown_title_key_and_scale_stay_selectable()
    {
        var vm = Vm(ScheduleSettings.Default with { Title = [new("param:Gone", "")], Scale = 75 });

        Assert.Contains(vm.TitleFields, f => f.Key == "param:Gone");
        Assert.Contains(vm.TitleFields, f => f.Key == "");
        Assert.Equal([10, 20, 25, 50, 75, 100], vm.Scales);
    }

    [Fact]
    public void Settings_remember_the_category()
    {
        var vm = new ScheduleViewModel(ScheduleCategory.CurtainWall, [], [], ScheduleSettings.Default);

        Assert.Equal(ScheduleCategory.CurtainWall, vm.ToSettings().LastCategory);
        Assert.False(vm.CanRun);
    }

    [Fact]
    public void Skipped_elements_are_listed_with_reasons()
    {
        var line = Assert.Single(Vm().Skipped);

        Assert.Contains("9", line);
        Assert.Contains("Fam: Bad", line);
        Assert.Contains("could not be read", line);
    }

    [Fact]
    public void Every_skip_reason_has_its_own_text()
    {
        var texts = Enum.GetValues<SkipReason>().Select(RunSummary.Reason).ToList();

        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    [Fact]
    public void Summary_lists_failures_warnings_and_skipped()
    {
        var text = RunSummary.Text(2, 1, 3, false, [("D1", "boom")], [("D2", "schematic")],
            [new SkippedElement(9, "Fam: Bad", SkipReason.ZeroSize)]);

        Assert.Contains("Created: 2", text);
        Assert.Contains("Updated: 1", text);
        Assert.Contains("Kept: 3", text);
        Assert.Contains("D1: boom", text);
        Assert.Contains("D2: schematic", text);
        Assert.Contains("Fam: Bad", text);
        Assert.Contains("zero width or height", text);
    }

    [Fact]
    public void AssemblyViews_roundtrips()
    {
        var vm = Vm();
        Assert.False(vm.AssemblyViews);

        vm.AssemblyViews = true;

        Assert.True(vm.ToSettings().AssemblyViews);
        Assert.True(vm.BuildSettings().AssemblyViews);
        var other = Vm();
        other.Apply(vm.ToSettings());
        Assert.True(other.AssemblyViews);
    }

    [Theory]
    [InlineData(3, "3 elements put into assemblies.")]
    [InlineData(1, "1 element put into an assembly.")]
    public void Summary_reports_assembled_elements(int count, string line)
    {
        var text = RunSummary.Text(1, 0, 0, false, [], [], [], count);

        Assert.Contains(line, text);
    }

    [Fact]
    public void Summary_without_assembled_elements_says_nothing_about_them()
    {
        Assert.DoesNotContain("assembl", RunSummary.Text(1, 0, 0, false, [], [], []));
        Assert.DoesNotContain("assembl", RunSummary.Text(0, 0, 0, true, [], [], [], 3, true));
    }

    [Fact]
    public void Summary_says_kept_legends_get_no_views()
    {
        const string note = "Kept legends get no new or refreshed section or 3D view; run again and choose Update.";

        Assert.Contains(note, RunSummary.Text(1, 0, 2, false, [], [], [], 1, true));
        Assert.DoesNotContain(note, RunSummary.Text(1, 0, 0, false, [], [], [], 1, true));
        Assert.DoesNotContain(note, RunSummary.Text(1, 0, 2, false, [], [], []));
    }

    [Fact]
    public void Summary_counts_the_sheets()
    {
        Assert.Contains("1 sheet created.", RunSummary.Text(1, 0, 0, false, [], [], [], 1, true, 1));
        Assert.Contains("2 sheets created.", RunSummary.Text(2, 0, 0, false, [], [], [], 2, true, 2));
        Assert.DoesNotContain("sheet", RunSummary.Text(1, 0, 0, false, [], [], [], 1, true));
        Assert.DoesNotContain("sheet", RunSummary.Text(0, 0, 0, true, [], [], [], 1, true, 1));
    }

    [Fact]
    public void Remove_confirmation_says_what_goes_and_what_stays()
    {
        var text = RunSummary.RemoveConfirm(2, 4, 3);

        Assert.Contains("Assemblies: 2    Views: 4    Sheets: 3", text);
        Assert.Contains("disappear from the sheets", text);
        Assert.Contains("elements stay", text);
        Assert.Contains("legends stay", text);
    }

    [Fact]
    public void Remove_result_lists_what_was_kept_and_why()
    {
        var text = RunSummary.RemoveResult(1, 2, 3, ["View 'DID-D1 Section' was kept: it is open."]);

        Assert.Contains("Assemblies removed: 1    Views removed: 2    Sheets removed: 3", text);
        Assert.Contains("Kept (1)", text);
        Assert.Contains("View 'DID-D1 Section' was kept: it is open.", text);
        Assert.DoesNotContain("Kept (", RunSummary.RemoveResult(1, 2, 3, []));
    }

    [Fact]
    public void Summary_of_a_cancelled_run_says_nothing_changed()
    {
        var text = RunSummary.Text(0, 0, 0, true, [], [], []);

        Assert.Contains("Cancelled", text);
        Assert.DoesNotContain("Created", text);
    }
}
