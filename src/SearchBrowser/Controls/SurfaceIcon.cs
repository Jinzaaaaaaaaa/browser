using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SearchBrowser.Controls;

public enum SurfaceIconKind { Document, Image, Video, Archive, Package, Close, More, Open, Folder, Pause, Play, Retry, Download, Check, Warning, Grip, Up, Down, Globe, Bookmark, Shield, Split, Reader, Extensions, Spaces, Lock }

/// <summary>Small monochrome paths shared by the desktop surfaces; never renders file contents.</summary>
public sealed class SurfaceIcon : Control
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(SurfaceIconKind), typeof(SurfaceIcon), new FrameworkPropertyMetadata(SurfaceIconKind.Document, FrameworkPropertyMetadataOptions.AffectsRender));
    public SurfaceIconKind Kind { get => (SurfaceIconKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    private static readonly IReadOnlyDictionary<SurfaceIconKind, Geometry> Paths = new Dictionary<SurfaceIconKind, string>
    {
        [SurfaceIconKind.Document] = "M5,2 L13,2 19,8 19,22 5,22 Z M13,2 L13,8 19,8 M8,12 L16,12 M8,16 L16,16",
        [SurfaceIconKind.Image] = "M3,3 L21,3 21,21 3,21 Z M3,17 L9,10 15,17 18,13 21,17 M16,7 L17,7",
        [SurfaceIconKind.Video] = "M3,4 L21,4 21,20 3,20 Z M10,8 L16,12 10,16 Z",
        [SurfaceIconKind.Archive] = "M3,5 L21,5 21,10 3,10 Z M5,10 L5,21 19,21 19,10 M10,14 L14,14",
        [SurfaceIconKind.Package] = "M3,6 L12,2 21,6 21,18 12,22 3,18 Z M3,6 L12,10 21,6 M12,10 L12,22 M8,4 L17,8",
        [SurfaceIconKind.Close] = "M6,6 L18,18 M18,6 L6,18",
        [SurfaceIconKind.More] = "M4,12 L5,12 M11.5,12 L12.5,12 M19,12 L20,12",
        [SurfaceIconKind.Open] = "M14,3 L21,3 21,10 M21,3 L11,13 M10,5 L4,5 4,21 19,21 19,14",
        [SurfaceIconKind.Folder] = "M3,8 L3,4 10,4 12,7 21,7 21,10 M2,10 L22,10 18,21 5,21 Z",
        [SurfaceIconKind.Pause] = "M8,4 L8,20 M16,4 L16,20",
        [SurfaceIconKind.Play] = "M7,3 L21,12 7,21 Z",
        [SurfaceIconKind.Retry] = "M20,10 A8,8 0 1 0 19,17 M20,3 L20,10 13,10",
        [SurfaceIconKind.Download] = "M12,2 L12,16 M6,10 L12,16 18,10 M3,18 L3,22 21,22 21,18",
        [SurfaceIconKind.Check] = "M4,12 L9,18 21,5",
        [SurfaceIconKind.Warning] = "M12,2 L23,21 1,21 Z M12,8 L12,14 M12,17 L12,18",
        [SurfaceIconKind.Grip] = "M8,5 L8,6 M16,5 L16,6 M8,11 L8,12 M16,11 L16,12 M8,17 L8,18 M16,17 L16,18",
        [SurfaceIconKind.Up] = "M5,15 L12,8 19,15",
        [SurfaceIconKind.Down] = "M5,9 L12,16 19,9",
        [SurfaceIconKind.Globe] = "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M2,12 L22,12 M12,2 C5,7 5,17 12,22 C19,17 19,7 12,2",
        [SurfaceIconKind.Bookmark] = "M5,2 L19,2 19,22 12,17 5,22 Z",
        [SurfaceIconKind.Shield] = "M12,2 L21,6 20,15 Q18,20 12,23 Q6,20 4,15 L3,6 Z M8,12 L11,15 17,8",
        [SurfaceIconKind.Split] = "M2,4 L22,4 22,20 2,20 Z M12,4 L12,20",
        [SurfaceIconKind.Reader] = "M3,4 Q7,2 12,5 Q17,2 21,4 L21,21 Q17,19 12,22 Q7,19 3,21 Z M12,5 L12,22",
        [SurfaceIconKind.Extensions] = "M3,3 L9,3 Q7,-1 12,0 Q17,-1 15,3 L21,3 21,9 Q17,7 17,12 Q17,17 21,15 L21,21 15,21 Q17,17 12,17 Q7,17 9,21 L3,21 Z",
        [SurfaceIconKind.Spaces] = "M2,3 L16,3 16,17 2,17 Z M7,21 L21,21 21,7",
        [SurfaceIconKind.Lock] = "M5,10 L19,10 19,22 5,22 Z M8,10 L8,6 A4,4 0 0 1 16,6 L16,10"
    }.ToDictionary(pair => pair.Key, pair => { var geometry = Geometry.Parse(pair.Value); geometry.Freeze(); return geometry; });

    public SurfaceIcon() { Width = 18; Height = 18; Focusable = false; SetResourceReference(ForegroundProperty, "TextSecondaryBrush"); }
    public static SurfaceIconKind ForFile(string filename) => Path.GetExtension(filename).ToLowerInvariant() switch
    {
        ".svg" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" => SurfaceIconKind.Image,
        ".mp4" or ".mkv" or ".webm" or ".mov" => SurfaceIconKind.Video,
        ".zip" or ".tar" or ".xz" or ".gz" or ".7z" => SurfaceIconKind.Archive,
        ".exe" or ".msi" => SurfaceIconKind.Package,
        _ => SurfaceIconKind.Document
    };
    public static SurfaceIconKind ForCommand(string id) => id switch { "bookmark" => SurfaceIconKind.Bookmark, "shield" => SurfaceIconKind.Shield, "split" => SurfaceIconKind.Split, "reader" => SurfaceIconKind.Reader, "extensions" => SurfaceIconKind.Extensions, "downloads" => SurfaceIconKind.Download, "spaces" => SurfaceIconKind.Spaces, _ => SurfaceIconKind.Document };
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.PushTransform(new ScaleTransform(ActualWidth / 24, ActualHeight / 24));
        drawingContext.DrawGeometry(null, new Pen(SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Foreground, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, Paths[Kind]);
        drawingContext.Pop();
    }
}
