using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace DwcSchedule.Core;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }
}

/// <summary>One line of the type table.</summary>
public sealed class ScheduleRow(ScheduleItem item, bool isChecked, Action<ScheduleRow> changed) : Observable
{
    private bool _isChecked = isChecked;

    public ScheduleItem Item { get; } = item;
    public string Code => Item.Code;
    public string FamilyType => FieldCatalog.Value(Item, "FamilyType");
    public string Size => FieldCatalog.Value(Item, "Dimensions");
    public int Count => Item.Count;
    public string Marks => string.Join(", ", Item.Marks);

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            Raise();
            changed(this);
        }
    }
}

public sealed record FieldRow(string Key, string Label);

public sealed class TitleSlotRow : Observable
{
    private string _key = "";
    private string _prefix = "";

    public string Key
    {
        get => _key;
        // A combo box hands over null while its list is being replaced.
        set { if (value is not null) Set(ref _key, value); }
    }

    public string Prefix
    {
        get => _prefix;
        set => Set(ref _prefix, value ?? "");
    }

    /// <summary>Makes a combo box read the key again after its list was replaced.</summary>
    public void Refresh() => Raise(nameof(Key));
}

/// <summary>The state of the schedule dialog. Nothing here touches the model.</summary>
public sealed class ScheduleViewModel : Observable
{
    private static readonly int[] StandardScales = [10, 20, 25, 50, 100];

    private readonly IReadOnlyList<OpeningInstance> _instances;
    private List<ScheduleRow> _rows = [];
    // What the user unticked, by element: it survives regrouping, which merges and splits rows.
    private readonly HashSet<long> _unchecked = [];
    private IReadOnlyList<string> _known = [];
    // Every saved key, also the ones this project or category does not have: they are hidden, not lost.
    private List<string> _fields = [];
    private Dictionary<string, string> _labels = new();
    private string _search = "";
    private MarkSource _markSource;
    private TagStyle _tagStyle;
    private int _scale;
    private bool _floorPlan, _dimensions, _frame, _interior, _assemblyViews;

    public ScheduleViewModel(ScheduleCategory category, IReadOnlyList<OpeningInstance> instances,
        IReadOnlyList<SkippedElement> skipped, ScheduleSettings settings)
    {
        Category = category;
        _instances = instances;
        Skipped = skipped.Select(RunSummary.Line).ToList();
        _markSource = settings.MarkSource;
        Regroup();
        Apply(settings);
    }

    public ScheduleCategory Category { get; }
    public IReadOnlyList<string> Skipped { get; }
    public IReadOnlyList<string> Warnings { get; private set; } = [];

    /// <summary>The rows that match <see cref="Search"/>.</summary>
    public IReadOnlyList<ScheduleRow> Items => _rows.Where(Matches).ToList();

    public IReadOnlyList<ScheduleItem> CheckedItems => _rows.Where(r => r.IsChecked).Select(r => r.Item).ToList();
    public bool CanRun => _rows.Any(r => r.IsChecked);

    public string Search
    {
        get => _search;
        set
        {
            Set(ref _search, value ?? "");
            Raise(nameof(Items));
        }
    }

    public MarkSource MarkSource
    {
        get => _markSource;
        set
        {
            if (_markSource == value) return;
            _markSource = value;
            Regroup();
            Raise();
        }
    }

    public IReadOnlyList<FieldRow> AvailableFields => _known.Where(k => !_fields.Contains(k)).Select(Row).ToList();
    public IReadOnlyList<FieldRow> SelectedFields => _fields.Where(_known.Contains).Select(Row).ToList();

    public IReadOnlyList<TitleSlotRow> Title { get; } = [new(), new(), new()];

    /// <summary>The choices of a title slot: nothing, every field, and any saved key that is not one of them.</summary>
    public IReadOnlyList<FieldRow> TitleFields { get; private set; } = [];

    public IReadOnlyList<int> Scales => StandardScales.Append(Scale).Distinct().Order().ToList();

    public TagStyle TagStyle { get => _tagStyle; set => Set(ref _tagStyle, value); }
    public bool FloorPlan { get => _floorPlan; set => Set(ref _floorPlan, value); }
    public bool Dimensions { get => _dimensions; set => Set(ref _dimensions, value); }
    public bool Frame { get => _frame; set => Set(ref _frame, value); }
    public bool Interior { get => _interior; set => Set(ref _interior, value); }
    public bool AssemblyViews { get => _assemblyViews; set => Set(ref _assemblyViews, value); }

    public int Scale
    {
        get => _scale;
        set { if (value > 0) Set(ref _scale, value); }
    }

    public void CheckAll(bool isChecked)
    {
        foreach (var row in Items) row.IsChecked = isChecked;
    }

    public void Add(string key)
    {
        if (!_known.Contains(key) || _fields.Contains(key)) return;
        _fields.Add(key);
        RaiseFields();
    }

    public void Remove(string key)
    {
        if (_fields.Remove(key)) RaiseFields();
    }

    /// <summary>Moves a shown field up (negative) or down among the shown fields, stopping at the ends.</summary>
    public void Move(string key, int delta)
    {
        var shown = _fields.Where(_known.Contains).ToList();
        var from = shown.IndexOf(key);
        if (from < 0) return;
        var to = Math.Clamp(from + delta, 0, shown.Count - 1);
        if (to == from) return;
        shown.RemoveAt(from);
        shown.Insert(to, key);
        var next = 0;
        _fields = _fields.Select(k => _known.Contains(k) ? shown[next++] : k).ToList();
        RaiseFields();
    }

    /// <summary>Replaces the label of a field; blank or the default text restores the default.</summary>
    public void SetLabel(string key, string label)
    {
        if (string.IsNullOrWhiteSpace(label) || label == FieldCatalog.DefaultLabel(key))
            _labels.Remove(key);
        else
            _labels[key] = label;
        RaiseFields();
    }

    /// <summary>What is saved as the user's choices.</summary>
    public ScheduleSettings ToSettings() => new()
    {
        Title = Title.Select(t => new TitleSlot(t.Key, t.Prefix)).ToArray(),
        TableFields = _fields.ToList(),
        Labels = new Dictionary<string, string>(_labels),
        TagStyle = TagStyle,
        Scale = Scale,
        FloorPlan = FloorPlan,
        Dimensions = Dimensions,
        Frame = Frame,
        Interior = Interior,
        AssemblyViews = AssemblyViews,
        MarkSource = MarkSource,
        LastCategory = Category
    };

    /// <summary>What is drawn: the saved choices without the table fields that are not shown.</summary>
    public ScheduleSettings BuildSettings() => ToSettings() with { TableFields = _fields.Where(_known.Contains).ToList() };

    public void Apply(ScheduleSettings settings)
    {
        _fields = settings.TableFields.Distinct(StringComparer.Ordinal).ToList();
        _labels = new Dictionary<string, string>(settings.Labels);
        for (var i = 0; i < Title.Count; i++)
        {
            var slot = i < settings.Title.Length ? settings.Title[i] : new TitleSlot("", "");
            Title[i].Key = slot.Key;
            Title[i].Prefix = slot.Prefix;
        }
        RefreshTitleFields();
        _tagStyle = settings.TagStyle;
        _scale = settings.Scale;
        _floorPlan = settings.FloorPlan;
        _dimensions = settings.Dimensions;
        _frame = settings.Frame;
        _interior = settings.Interior;
        _assemblyViews = settings.AssemblyViews;
        MarkSource = settings.MarkSource;
        // Everything may have changed.
        Raise("");
    }

    private void Regroup()
    {
        var result = Grouper.Group(_instances, _markSource);
        _rows = result.Items
            .Select(i => new ScheduleRow(i, !i.ElementIds.All(_unchecked.Contains), Toggled))
            .ToList();
        _known = FieldCatalog.Keys(Category, result.Items);
        Warnings = result.Warnings.Select(Describe).ToList();
        RefreshTitleFields();
        Raise(nameof(Items));
        Raise(nameof(CanRun));
        Raise(nameof(Warnings));
        RaiseFields();
    }

    private void Toggled(ScheduleRow row)
    {
        if (row.IsChecked) _unchecked.ExceptWith(row.Item.ElementIds);
        else _unchecked.UnionWith(row.Item.ElementIds);
        Raise(nameof(CanRun));
    }

    private void RefreshTitleFields()
    {
        var unknown = Title.Select(t => t.Key).Where(k => k.Length > 0 && !_known.Contains(k)).Distinct();
        TitleFields = _known.Select(k => new FieldRow(k, FieldCatalog.DefaultLabel(k)))
            .Prepend(new FieldRow("", "(none)"))
            .Concat(unknown.Select(k => new FieldRow(k, $"{FieldCatalog.DefaultLabel(k)} (not available)")))
            .ToList();
        Raise(nameof(TitleFields));
        foreach (var slot in Title) slot.Refresh();
    }

    private static string Describe(GroupWarning w)
    {
        var ids = string.Join(", ", w.ElementIds);
        return w.Kind == GroupWarningKind.BlankMark
            ? $"Blank Mark, grouped by type. Element IDs: {ids}"
            : $"Mark '{w.Mark}' is used on different types or sizes, split with suffixes. Element IDs: {ids}";
    }

    private bool Matches(ScheduleRow row)
    {
        var term = _search.Trim();
        if (term.Length == 0) return true;
        bool Has(string value) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
        return Has(row.Code) || row.Item.Marks.Any(Has)
               || row.Item.ElementIds.Any(id => Has(id.ToString(CultureInfo.InvariantCulture)));
    }

    private FieldRow Row(string key) => new(key,
        _labels.TryGetValue(key, out var label) ? label : FieldCatalog.DefaultLabel(key));

    private void RaiseFields()
    {
        Raise(nameof(AvailableFields));
        Raise(nameof(SelectedFields));
    }
}
