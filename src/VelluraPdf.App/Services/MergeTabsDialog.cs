using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Material.Icons;
using Material.Icons.Avalonia;

namespace VelluraPdf.App.Services;

/// <summary>Offene Tabs zusammenführen: Tabs ankreuzen, Reihenfolge ändern, Ziel wählen (neues Dokument oder anhängen).</summary>
public sealed class MergeTabsDialog
{
    private sealed class Entry(int index, MergeTabEntry tab, CheckBox box)
    {
        public int Index { get; } = index;
        public MergeTabEntry Tab { get; } = tab;
        public CheckBox Box { get; } = box;
    }

    private readonly MergeTabsDialogOptions _options;
    private readonly Window _window;
    private readonly ObservableCollection<Entry> _entries = [];
    private readonly ListBox _list;
    private readonly RadioButton _newDoc, _append;
    private readonly TextBlock _problem;
    private readonly Button _ok, _up, _down;
    private MergeTabsRequest? _result;

    public MergeTabsDialog(MergeTabsDialogOptions options)
    {
        _options = options;
        _window = DialogService.CreateDialogWindow(Strings.MergeTabs_Title, 500);
        var current = options.Tabs.FirstOrDefault(t => t.IsCurrent);

        for (int i = 0; i < options.Tabs.Count; i++)
        {
            var tab = options.Tabs[i];
            var box = new CheckBox
            {
                Name = $"MergeTab{i}", IsChecked = true, FontSize = 13.5,
                Content = new TextBlock
                {
                    Text = string.Format(tab.Pages == 1 ? Strings.MergeTabs_EntryOne : Strings.MergeTabs_EntryMany, tab.Name, tab.Pages),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            box.IsCheckedChanged += (_, _) => Update();
            _entries.Add(new Entry(i, tab, box));
        }
        _list = new ListBox
        {
            Name = "MergeTabsList", ItemsSource = _entries, MaxHeight = 260,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Entry>((e, _) => e?.Box),
        };
        _list.SelectionChanged += (_, _) => Update();
        _up = IconButton("MergeTabsUp", MaterialIconKind.ArrowUp, Strings.MergeTabs_Up);
        _up.Click += (_, _) => MoveSelected(-1);
        _down = IconButton("MergeTabsDown", MaterialIconKind.ArrowDown, Strings.MergeTabs_Down);
        _down.Click += (_, _) => MoveSelected(1);

        _newDoc = new RadioButton { Name = "MergeTabsNew", Content = Strings.MergeTabs_ToNew, GroupName = "mergeTarget", FontSize = 13.5, IsChecked = !options.Append || current is null };
        _append = new RadioButton
        {
            Name = "MergeTabsAppend", GroupName = "mergeTarget", FontSize = 13.5, IsEnabled = current is not null,
            Content = string.Format(Strings.MergeTabs_ToCurrent, current?.Name ?? ""), IsChecked = options.Append && current is not null,
        };
        _newDoc.IsCheckedChanged += (_, _) => Update();
        _append.IsCheckedChanged += (_, _) => Update();

        _problem = new TextBlock { Name = "MergeTabsProblem", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#D13438")) };
        _ok = new Button
        {
            Name = "MergeTabsOkButton", Content = Strings.MergeTabs_Merge, MinWidth = 110, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { if (Build() is { } r) { _result = r; _window.Close(); } };
        var cancel = new Button
        {
            Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancel.Click += (_, _) => _window.Close();

        var listRow = new DockPanel();
        var moveButtons = new StackPanel { Spacing = 4, Margin = new Thickness(8, 0, 0, 0), Children = { _up, _down } };
        DockPanel.SetDock(moveButtons, Dock.Right);
        listRow.Children.Add(moveButtons);
        listRow.Children.Add(_list);

        _window.Content = new StackPanel
        {
            Margin = new Thickness(24, 22, 24, 20), Spacing = 12,
            Children =
            {
                new TextBlock { Text = Strings.MergeTabs_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.MergeTabs_Intro, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap },
                listRow,
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = Strings.MergeTabs_Target, FontSize = 12.5, FontWeight = FontWeight.SemiBold }, _newDoc, _append } },
                _problem,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _ok, cancel } },
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        Update();
    }

    private static Button IconButton(string name, MaterialIconKind kind, string tip) => new()
    {
        Name = name, Classes = { "icon" }, Content = new MaterialIcon { Kind = kind }, [ToolTip.TipProperty] = tip,
    };

    /// <summary>Für Tests: Fenster, aktueller Hinweis, Auswahl und Verschieben.</summary>
    public Window Window => _window;
    public string Problem => _problem.Text ?? "";
    public void Select(int position) => _list.SelectedIndex = position;

    public void MoveSelected(int delta)
    {
        int from = _list.SelectedIndex, to = from + delta;
        if (from < 0 || to < 0 || to >= _entries.Count) return;
        _entries.Move(from, to);
        _list.SelectedIndex = to;
        Update();
    }

    private bool Appending => _append.IsChecked == true;

    private void Update()
    {
        // Beim Anhängen ist der eigene Tab das Ziel und nicht wählbar
        foreach (var e in _entries) e.Box.IsEnabled = !(Appending && e.Tab.IsCurrent);
        _up.IsEnabled = _list.SelectedIndex > 0;
        _down.IsEnabled = _list.SelectedIndex >= 0 && _list.SelectedIndex < _entries.Count - 1;
        _problem.Text = Validate(out _) ?? "";
        _ok.IsEnabled = _problem.Text.Length == 0;
    }

    private string? Validate(out List<int> order)
    {
        order = _entries.Where(e => e.Box.IsChecked == true && !(Appending && e.Tab.IsCurrent)).Select(e => e.Index).ToList();
        if (Appending) return order.Count == 0 ? Strings.MergeTabs_ErrAppend : null;
        return order.Count < 2 ? Strings.MergeTabs_ErrTwo : null;
    }

    /// <summary>Gewählte Tabs in Reihenfolge; null bei Problem (öffentlich für Tests).</summary>
    public MergeTabsRequest? Build()
    {
        var problem = Validate(out var order);
        _problem.Text = problem ?? "";
        return problem is null ? new MergeTabsRequest(order, Appending) : null;
    }

    public async Task<MergeTabsRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }
}
