using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>Gespeicherte Unterschrift für das Auswahlmenü (Vorschau als Geometrie).</summary>
public sealed class SignatureChoice(SavedSignature signature)
{
    public SavedSignature Signature { get; } = signature;
    public IBrush Brush { get; } = new SolidColorBrush(Color.Parse(signature.Color));

    public Geometry Preview { get; } = BuildPreview(signature);

    private static Geometry BuildPreview(SavedSignature s)
    {
        var g = new StreamGeometry();
        using var c = g.Open();
        foreach (var stroke in s.Strokes)
        {
            c.BeginFigure(new Point(stroke[0].X, stroke[0].Y), false);
            foreach (var p in stroke.Skip(1)) c.LineTo(new Point(p.X, p.Y));
            c.EndFigure(false);
        }
        return g;
    }
}

/// <summary>
/// Unterschreiben: einmal zeichnen, lokal merken und per Klick als Freihand-Anmerkung einsetzen. Das ist eine
/// sichtbare Unterschrift, keine digitale (zertifikatsbasierte) Signatur.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Standardbreite einer gesetzten Unterschrift in Punkten (≈ 6,3 cm).</summary>
    public const double SignatureWidth = 180, SignatureMaxHeight = 70;

    private SignatureStore? _signatures;

    /// <summary>Gespeicherte Unterschriften; wird von der App gesetzt und von allen Tabs geteilt.</summary>
    public SignatureStore? Signatures
    {
        get => _signatures;
        set { _signatures = value; RefreshSignatureItems(); }
    }

    public ObservableCollection<SignatureChoice> SavedSignatures { get; } = [];
    [ObservableProperty] private bool _hasSavedSignatures;

    /// <summary>Unterschrift, die beim nächsten Klick gesetzt wird (Werkzeug „Unterschrift“).</summary>
    public SavedSignature? PendingSignature { get; private set; }

    private void RefreshSignatureItems()
    {
        SavedSignatures.Clear();
        foreach (var s in _signatures?.Items ?? []) SavedSignatures.Add(new SignatureChoice(s));
        HasSavedSignatures = SavedSignatures.Count > 0;
    }

    private void RefreshSignaturesEverywhere()
    {
        RefreshSignatureItems();
        foreach (var tab in Host?.Items ?? [])
            if (tab != this && tab._signatures == _signatures) tab.RefreshSignatureItems();
    }

    /// <summary>Neue Unterschrift zeichnen, merken und gleich zum Setzen bereitstellen.</summary>
    [RelayCommand]
    private async Task NewSignature()
    {
        if (Dialogs is null || !CanEdit) return;
        if (await Dialogs.DrawSignatureAsync() is not { } signature) return;
        _signatures?.Add(signature);
        RefreshSignaturesEverywhere();
        BeginPlacingSignature(signature);
    }

    [RelayCommand]
    private void UseSignature(SignatureChoice? choice)
    {
        if (choice is not null) BeginPlacingSignature(choice.Signature);
    }

    [RelayCommand]
    private void DeleteSignature(SignatureChoice? choice)
    {
        if (choice is null) return;
        _signatures?.Remove(choice.Signature.Id);
        if (PendingSignature?.Id == choice.Signature.Id) Tool = AnnotationTool.Select;
        RefreshSignaturesEverywhere();
    }

    /// <summary>Alle gespeicherten Unterschriften entfernen (Einstellungen).</summary>
    public void DeleteAllSignatures()
    {
        _signatures?.Clear();
        if (PendingSignature is not null) Tool = AnnotationTool.Select;
        RefreshSignaturesEverywhere();
    }

    private void BeginPlacingSignature(SavedSignature signature)
    {
        if (!HasDocument || !CanEdit) return;
        PendingSignature = signature;
        Tool = AnnotationTool.Signature;
    }

    /// <summary>
    /// Freihand-Anmerkung für die wartende Unterschrift: in den aufgezogenen Rahmen eingepasst oder in Standardgröße
    /// um <paramref name="at"/> zentriert, jeweils innerhalb der Seite. null, wenn keine Unterschrift wartet.
    /// </summary>
    public Annotation? SignatureAnnotation(int page, PdfRect? frame, PdfPoint at)
    {
        if (PendingSignature is not { } sig || page < 0 || page >= Session.Pages.Count) return null;
        var info = Session.Pages[page];
        PdfRect box;
        if (frame is { } f) box = f;
        else
        {
            double w = Math.Min(SignatureWidth, info.Width * 0.6), h = w * sig.Height / sig.Width;
            if (h > SignatureMaxHeight) { w *= SignatureMaxHeight / h; h = SignatureMaxHeight; }
            double x0 = Math.Clamp(at.X - w / 2, 0, Math.Max(0, info.Width - w)), y0 = Math.Clamp(at.Y - h / 2, 0, Math.Max(0, info.Height - h));
            box = new PdfRect(x0, y0, x0 + w, y0 + h);
        }
        var (strokes, bounds) = sig.FitInto(box);
        double line = Math.Clamp(sig.LineWidth * sig.ScaleToFit(box), 0.6, 4);
        return new Annotation(Annotation.NewId(), AnnotationKind.Ink, bounds, PdfColor.FromHex(sig.Color), "Unterschrift", LineWidth: Math.Round(line, 2), Strokes: strokes);
    }

    /// <summary>Wartende Unterschrift setzen; danach zurück zum Auswahl-Werkzeug.</summary>
    public async Task PlaceSignatureAsync(int page, PdfRect? frame, PdfPoint at)
    {
        if (!CanEdit || SignatureAnnotation(page, frame, at) is not { } annotation) return;
        Tool = AnnotationTool.Select;
        await AddAnnotation(page, annotation);
        StatusText = "Unterschrift eingefügt – ziehen verschiebt, Entf löscht";
    }
}
