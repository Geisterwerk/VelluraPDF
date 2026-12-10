using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.App.ViewModels;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Dialog „Dokumenteigenschaften“: Beschreibung (Titel, Autor, Betreff, Stichwörter – änderbar), Herkunft
/// (Ersteller, PDF-Erzeuger, Daten) und Angaben zur Datei. „Metadaten entfernen …“ beendet den Dialog mit dieser Wahl;
/// die Rückfrage stellt das ViewModel.
/// </summary>
public sealed class PropertiesDialog
{
    private readonly DocumentInfo _info;
    private readonly bool _canEdit;
    private readonly TextBox _title, _author, _subject, _keywords;
    private PropertiesChoice? _result;

    public Window Window { get; }

    public PropertiesDialog(DocumentInfo info, DocumentFacts facts, bool canEdit)
    {
        _info = info;
        _canEdit = canEdit;
        Window = DialogService.CreateDialogWindow(Strings.Props_Title, 560);

        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Spacing = 8 };
        body.Children.Add(new TextBlock { Text = Strings.Props_Title, FontSize = 17, FontWeight = FontWeight.SemiBold });
        body.Children.Add(new TextBlock
        {
            Text = facts.FileName, FontSize = 12.5, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis,
        });

        // ---------------------------------------------------------------- Beschreibung
        body.Children.Add(Section(Strings.Props_SectionDescription));
        var grid = Grid();
        _title = AddEdit(grid, "TitleBox", Strings.Props_DocTitle, info.Title);
        _author = AddEdit(grid, "AuthorBox", Strings.Props_Author, info.Author);
        _subject = AddEdit(grid, "SubjectBox", Strings.Props_Subject, info.Subject);
        _keywords = AddEdit(grid, "KeywordsBox", Strings.Props_Keywords, info.Keywords);
        body.Children.Add(grid);
        if (!canEdit)
            body.Children.Add(Subtle(facts.Encrypted ? Strings.Props_ReadOnlyEncrypted : Strings.Props_ReadOnly));

        // ---------------------------------------------------------------- Herkunft
        body.Children.Add(Section(Strings.Props_SectionOrigin));
        grid = Grid();
        AddValue(grid, "CreatorText", Strings.Props_Creator, Or(info.Creator));
        AddValue(grid, "ProducerText", Strings.Props_Producer, Or(info.Producer));
        AddValue(grid, "CreatedText", Strings.Props_Created, MainViewModel.FormatDate(info.Created));
        AddValue(grid, "ModifiedText", Strings.Props_Modified, MainViewModel.FormatDate(info.Modified));
        body.Children.Add(grid);

        // ---------------------------------------------------------------- Datei
        body.Children.Add(Section(Strings.Props_SectionFile));
        grid = Grid();
        if (facts.Folder is { } folder) AddValue(grid, "FolderText", Strings.Props_Folder, folder);
        if (facts.FileSize is { } size) AddValue(grid, "SizeText", Strings.Props_FileSize, size);
        AddValue(grid, "PagesText", Strings.Props_Pages, facts.PageCount.ToString(System.Globalization.CultureInfo.CurrentUICulture));
        AddValue(grid, "PageSizeText", Strings.Props_PageSize, facts.PageSize);
        AddValue(grid, "VersionText", Strings.Props_PdfVersion, facts.PdfVersion);
        AddValue(grid, "SecurityText", Strings.Props_Security, facts.Encrypted ? Strings.Props_Encrypted : Strings.Props_NotEncrypted);
        body.Children.Add(grid);

        // ---------------------------------------------------------------- Knöpfe
        var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        if (canEdit)
        {
            var remove = DialogButton("RemoveMetadataButton", Strings.Props_RemoveEllipsis);
            ToolTip.SetTip(remove, Strings.Props_RemoveTip);
            remove.Click += (_, _) => Close(new PropertiesChoice(null, RemoveAll: true));
            DockPanel.SetDock(remove, Dock.Left);
            buttons.Children.Add(remove);
        }
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        DockPanel.SetDock(right, Dock.Right);
        if (canEdit)
        {
            var apply = DialogButton("ApplyButton", Strings.Common_Apply);
            apply.Classes.Add("accent");
            apply.IsDefault = true;
            apply.Click += (_, _) => Close(new PropertiesChoice(Edited()));
            var cancel = DialogButton("CancelButton", Strings.Common_Cancel);
            cancel.IsCancel = true;
            cancel.Click += (_, _) => Close(null);
            right.Children.Add(apply);
            right.Children.Add(cancel);
        }
        else
        {
            var close = DialogButton("CloseButton", Strings.Common_Close);
            close.Classes.Add("accent");
            close.IsDefault = close.IsCancel = true;
            close.Click += (_, _) => Close(null);
            right.Children.Add(close);
        }
        buttons.Children.Add(right);
        body.Children.Add(buttons);

        Window.Content = body;
        Window.KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(null); };
        Window.Opened += (_, _) => { if (canEdit) _title.Focus(); };
    }

    public async Task<PropertiesChoice?> ShowAsync(Window owner)
    {
        await Window.ShowDialog(owner);
        return _result;
    }

    /// <summary>Für Tests: was „Übernehmen“ liefern würde.</summary>
    public DocumentInfo Edited() => _info with
    {
        Title = _title.Text?.Trim() ?? "",
        Author = _author.Text?.Trim() ?? "",
        Subject = _subject.Text?.Trim() ?? "",
        Keywords = _keywords.Text?.Trim() ?? "",
    };

    private void Close(PropertiesChoice? result)
    {
        _result = result;
        Window.Close();
    }

    private static string Or(string s) => s.Length > 0 ? s : "–";

    private static Grid Grid() => new() { ColumnDefinitions = new ColumnDefinitions("150,*"), RowSpacing = 6 };

    private static void AddRow(Grid grid, string label, Control value)
    {
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        int row = grid.RowDefinitions.Count - 1;
        var l = new TextBlock { Text = label, FontSize = 13.5, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Controls.Grid.SetRow(l, row);
        Avalonia.Controls.Grid.SetRow(value, row);
        Avalonia.Controls.Grid.SetColumn(value, 1);
        grid.Children.Add(l);
        grid.Children.Add(value);
    }

    private TextBox AddEdit(Grid grid, string name, string label, string text)
    {
        var box = new TextBox { Name = name, Text = text, FontSize = 13.5, IsReadOnly = !_canEdit, MaxLength = 2000 };
        AddRow(grid, label, box);
        return box;
    }

    private static void AddValue(Grid grid, string name, string label, string text) =>
        AddRow(grid, label, new SelectableTextBlock
        {
            Name = name, Text = text, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        });

    private static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 2) };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("AccentBrush"));
        return t;
    }

    private static TextBlock Subtle(string text) =>
        new() { Text = text, FontSize = 12.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };

    private static Button DialogButton(string name, string text) => new()
    {
        Name = name, Content = text, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
        HorizontalContentAlignment = HorizontalAlignment.Center,
    };
}
