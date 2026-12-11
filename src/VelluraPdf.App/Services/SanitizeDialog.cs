using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>Dialog „Versteckte Daten entfernen“: je Art ein Kontrollkästchen mit dem, was gefunden wurde.</summary>
public sealed class SanitizeDialog
{
    private readonly Window _window;
    private readonly Dictionary<HiddenData, CheckBox> _boxes = [];
    private readonly Button _ok;
    private HiddenData? _result;

    private static readonly (HiddenData Kind, string Name, string Title, string Hint)[] Kinds =
    [
        (HiddenData.Metadata, "SanitizeMetadata", Strings.Sanitize_Metadata, Strings.Sanitize_MetadataHint),
        (HiddenData.Comments, "SanitizeComments", Strings.Sanitize_Comments, Strings.Sanitize_CommentsHint),
        (HiddenData.Attachments, "SanitizeAttachments", Strings.Sanitize_Attachments, Strings.Sanitize_AttachmentsHint),
        (HiddenData.Scripts, "SanitizeScripts", Strings.Sanitize_Scripts, Strings.Sanitize_ScriptsHint),
    ];

    public SanitizeDialog(HiddenDataReport report)
    {
        _window = DialogService.CreateDialogWindow(Strings.Sanitize_Title, 500);
        var list = new StackPanel { Spacing = 10 };
        foreach (var (kind, name, title, hint) in Kinds)
        {
            int count = report.Count(kind);
            var box = new CheckBox
            {
                Name = name, IsChecked = count > 0, IsEnabled = count > 0,
                Content = new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = title + "  ·  " + (count > 0 ? string.Format(Strings.Sanitize_Found, count) : Strings.Sanitize_NotFound),
                            FontSize = 13.5,
                        },
                        new TextBlock { Text = hint, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                    },
                },
            };
            box.IsCheckedChanged += (_, _) => Update();
            _boxes[kind] = box;
            list.Children.Add(box);
        }

        _ok = new Button
        {
            Name = "SanitizeButton", Content = Strings.Sanitize_Button, MinWidth = 110, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { _result = Selection; _window.Close(); };
        var cancel = new Button
        {
            Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancel.Click += (_, _) => _window.Close();

        _window.Content = new StackPanel
        {
            Margin = new Thickness(24, 22, 24, 20), Spacing = 12,
            Children =
            {
                new TextBlock { Text = Strings.Sanitize_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.Sanitize_Intro, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap },
                list,
                new TextBlock { Text = Strings.Sanitize_Always, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), Children = { _ok, cancel } },
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public HiddenData Selection => _boxes.Where(kv => kv.Value.IsChecked == true).Aggregate(HiddenData.None, (a, kv) => a | kv.Key);

    public async Task<HiddenData?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    // Auch wenn nichts gefunden wurde, darf man speichern – dann fallen nur alte Fassungen und verwaiste Objekte weg.
    private void Update() => _ok.IsEnabled = Selection != HiddenData.None || _boxes.Values.All(b => !b.IsEnabled);
}
