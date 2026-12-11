using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Dateianhänge (eingebettete Dateien): Liste im Tab „Anhänge“ (nur sichtbar, wenn es welche gibt), öffnen, speichern,
/// anhängen und entfernen. Anhängen und Entfernen sind normale Bearbeitungsschritte mit Rückgängig.
/// </summary>
public sealed partial class MainViewModel
{
    public const int AttachmentsTab = 4;

    /// <summary>Endungen, die nie direkt geöffnet werden (Programme, Skripte, Verknüpfungen …).</summary>
    private static readonly HashSet<string> RiskyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".hta", ".msi", ".msp", ".mst", ".msc", ".cpl", ".dll", ".jar", ".lnk", ".url", ".reg", ".inf", ".scf", ".gadget", ".application",
        ".appref-ms", ".appx", ".msix", ".msixbundle", ".appinstaller", ".iso", ".img", ".vhd", ".vhdx", ".chm", ".ins", ".isp", ".job",
        ".library-ms", ".search-ms", ".settingcontent-ms", ".py", ".pyw", ".sh", ".command", ".app", ".pkg", ".dmg", ".deb", ".rpm",
        ".run", ".bin", ".desktop", ".appimage", ".docm", ".xlsm", ".pptm", ".dotm", ".xltm", ".xlam", ".ppam", ".svg", ".xht", ".xhtml",
        ".html", ".htm", ".mht", ".mhtml", ".website", ".diagcab", ".msh", ".msh1", ".msh2", ".mshxml", ".ws", ".sct", ".shb", ".xll",
    };

    /// <summary>Öffnet eine Datei mit dem zugehörigen Programm (für Tests austauschbar).</summary>
    public static Action<string> OpenFileExternally { get; set; } = path =>
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    };

    public ObservableCollection<AttachmentItem> Attachments { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeAttachment))]
    [NotifyCanExecuteChangedFor(nameof(OpenAttachmentCommand), nameof(SaveAttachmentCommand), nameof(RemoveAttachmentCommand))]
    private AttachmentItem? _selectedAttachment;

    [ObservableProperty] private bool _hasAttachments;

    /// <summary>Anhänge ändern – nicht bei verschlüsselten PDFs (wie Lesezeichen).</summary>
    public bool CanEditAttachments => CanEditBookmarks;
    public bool CanChangeAttachment => CanEditAttachments && SelectedAttachment is not null;

    private int _attachmentGeneration;

    private async Task LoadAttachmentsAsync()
    {
        int gen = ++_attachmentGeneration;
        IReadOnlyList<PdfAttachment> list;
        try { list = await Session.GetAttachmentsAsync(); }
        catch (Exception e) when (e is PdfException or ObjectDisposedException) { list = []; }
        if (gen != _attachmentGeneration) return;
        var selected = SelectedAttachment?.Name;
        Attachments.Clear();
        foreach (var a in list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)) Attachments.Add(new AttachmentItem(a));
        SelectedAttachment = Attachments.FirstOrDefault(a => a.Name == selected);
        HasAttachments = Attachments.Count > 0;
        if (!HasAttachments && SidebarTab == AttachmentsTab) SidebarTab = 0;
    }

    private void ClearAttachments()
    {
        _attachmentGeneration++;
        Attachments.Clear();
        SelectedAttachment = null;
        HasAttachments = false;
        if (SidebarTab == AttachmentsTab) SidebarTab = 0;
    }

    [RelayCommand]
    private async Task AddAttachment()
    {
        if (!HasDocument || Dialogs is null) return;
        if (!CanEditAttachments)
        {
            if (IsEncrypted) await Dialogs.ShowErrorAsync(Strings.Attach_Title, Strings.Attach_Encrypted);
            return;
        }
        var files = await Dialogs.PickAnyFilesAsync(Strings.Attach_PickTitle);
        if (files.Count > 0) await AttachFilesAsync(files);
    }

    /// <summary>Dateien anhängen – je Datei ein Rückgängig-Schritt (öffentlich für Tests).</summary>
    public async Task<int> AttachFilesAsync(IReadOnlyList<string> files)
    {
        if (!HasDocument || Dialogs is null || !CanEditAttachments) return 0;
        string? last = null;
        int count = 0;
        foreach (var file in files)
        {
            byte[] data;
            try
            {
                if (new FileInfo(file).Length > 1L << 30) throw new IOException(string.Format(Strings.Attach_ReadFailed, Path.GetFileName(file), "> 1 GB"));
                data = await File.ReadAllBytesAsync(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Dialogs.ShowErrorAsync(Strings.Attach_Title, string.Format(Strings.Attach_ReadFailed, Path.GetFileName(file), e.Message));
                continue;
            }
            if (!HasDocument) return count;
            var cmd = new AddAttachmentCommand(Path.GetFileName(file), data);
            await Session.Execute(cmd);
            last = cmd.Name;
            count++;
        }
        await LoadAttachmentsAsync();
        if (count == 0) return 0;
        SelectedAttachment = Attachments.FirstOrDefault(a => a.Name == last);
        IsSidebarOpen = true;
        SidebarTab = AttachmentsTab;
        StatusText = count == 1 ? string.Format(Strings.Attach_Added, last) : string.Format(Strings.Attach_AddedMany, count);
        return count;
    }

    private bool HasSelectedAttachment(AttachmentItem? item) => (item ?? SelectedAttachment) is not null;
    private bool CanRemoveAttachment(AttachmentItem? item) => CanEditAttachments && HasSelectedAttachment(item);

    /// <summary>Anhang in einen eigenen Temp-Ordner schreiben und mit dem zugehörigen Programm öffnen.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedAttachment))]
    private async Task OpenAttachment(AttachmentItem? item)
    {
        if ((item ?? SelectedAttachment) is not { } a || Dialogs is null) return;
        var fileName = a.Attachment.FileName;
        if (RiskyExtensions.Contains(Path.GetExtension(fileName)) || Path.GetExtension(fileName).Length == 0)
        {
            await Dialogs.ShowErrorAsync(Strings.Attach_Title, string.Format(Strings.Attach_Blocked, a.Name));
            return;
        }
        if (await ReadAttachmentAsync(a) is not { } data) return;
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "VelluraPDF", "Anhaenge", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, fileName);
            await File.WriteAllBytesAsync(path, data);
            File.SetAttributes(path, FileAttributes.ReadOnly); // Änderungen landen nicht im PDF – lieber gleich schreibgeschützt
            OpenFileExternally(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowErrorAsync(Strings.Attach_Title, string.Format(Strings.Attach_ReadFailed, a.Name, e.Message));
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedAttachment))]
    private async Task SaveAttachment(AttachmentItem? item)
    {
        if ((item ?? SelectedAttachment) is not { } a || Dialogs is null) return;
        var path = await Dialogs.PickSaveAnyFileAsync(a.Attachment.FileName, Strings.Attach_SaveTitle);
        if (path is null || await ReadAttachmentAsync(a) is not { } data) return;
        try
        {
            var temp = path + ".vellura-tmp";
            await File.WriteAllBytesAsync(temp, data);
            File.Move(temp, path, overwrite: true);
            StatusText = string.Format(Strings.Attach_Saved, Path.GetFileName(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowErrorAsync(Strings.Attach_Title, string.Format(Strings.Attach_ReadFailed, a.Name, e.Message));
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveAttachment))]
    private async Task RemoveAttachment(AttachmentItem? item)
    {
        if ((item ?? SelectedAttachment) is not { } a || !CanEditAttachments) return;
        await Session.Execute(new RemoveAttachmentCommand(a.Name));
        await LoadAttachmentsAsync();
        StatusText = string.Format(Strings.Attach_Removed, a.Name);
    }

    private async Task<byte[]?> ReadAttachmentAsync(AttachmentItem a)
    {
        try { return await Session.GetAttachmentDataAsync(a.Name); }
        catch (PdfException e)
        {
            if (Dialogs is not null) await Dialogs.ShowErrorAsync(Strings.Attach_Title, e.Message);
            return null;
        }
    }
}
