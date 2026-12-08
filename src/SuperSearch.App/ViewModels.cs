using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using SuperSearch.Core.Filtering;
using SuperSearch.Core.Output;
using SuperSearch.Core.Scanning;

namespace SuperSearch.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A folder in the progress tree, refreshed from the engine's <see cref="TreeNode"/> on a timer.</summary>
public sealed class FolderNodeViewModel : Observable
{
    private static readonly Brush Pending = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)));
    private static readonly Brush Scanning = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0x9B, 0x00)));
    private static readonly Brush Complete = Freeze(new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43)));
    private static readonly Brush Excluded = Freeze(new SolidColorBrush(Color.FromRgb(0x8E, 0x6B, 0xD9)));
    private static readonly Brush Unreadable = Freeze(new SolidColorBrush(Color.FromRgb(0xD1, 0x3B, 0x3B)));

    private readonly TreeNode _node;
    private UnitStatus _status = (UnitStatus)(-1);
    private bool _isExpanded;

    public FolderNodeViewModel(TreeNode node)
    {
        _node = node;
        Children = new ObservableCollection<FolderNodeViewModel>(node.Children.Select(c => new FolderNodeViewModel(c)));
        _isExpanded = node.Depth == 0;
        Refresh();
    }

    public string Name => _node.Depth == 0 ? _node.Path : _node.Name;

    public string Path => _node.Path;

    public ObservableCollection<FolderNodeViewModel> Children { get; }

    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }

    public string StatusText => _node.ExcludedReason is { } why ? "excluded: " + why : _status switch
    {
        UnitStatus.Pending => "pending",
        UnitStatus.Scanning => "searching",
        UnitStatus.Complete => "complete",
        UnitStatus.Unreadable => "could not be opened",
        _ => "",
    };

    public Brush StatusBrush => _status switch
    {
        UnitStatus.Scanning => Scanning,
        UnitStatus.Complete => Complete,
        UnitStatus.Excluded => Excluded,
        UnitStatus.Unreadable => Unreadable,
        _ => Pending,
    };

    public void Refresh()
    {
        if (Set(ref _status, _node.Status, nameof(_status)))
        {
            Raise(nameof(StatusText));
            Raise(nameof(StatusBrush));
        }

        foreach (var child in Children)
        {
            child.Refresh();
        }
    }

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }
}

/// <summary>One editable blacklist rule.</summary>
public sealed class BlacklistItemViewModel : Observable
{
    private string _text;
    private bool _enabled;
    private BlacklistRule _rule;

    public BlacklistItemViewModel(string text, bool enabled)
    {
        _text = text;
        _enabled = enabled;
        _rule = BlacklistRule.Parse(text);
    }

    public string Text
    {
        get => _text;
        set
        {
            if (Set(ref _text, value))
            {
                _rule = BlacklistRule.Parse(value);
                Raise(nameof(Kind));
                Raise(nameof(Problem));
                Raise(nameof(Resolved));
            }
        }
    }

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    public BlacklistRule Rule => _rule;

    public string Kind => _rule.Kind switch
    {
        BlacklistRuleKind.Folder => "Folder (and all below)",
        BlacklistRuleKind.Name => "Folder name, anywhere",
        _ => "Pattern",
    };

    public string Resolved => _rule.ResolvedFolder is { } f && !f.Equals(_text, StringComparison.OrdinalIgnoreCase) ? f : "";

    public string Problem => !_rule.IsValid ? _rule.Error! : _rule.CoversWholeDrive ? "Excludes a whole drive or share" : "";

    public BlacklistEntry ToEntry() => new() { Text = _text, Enabled = _enabled };
}
