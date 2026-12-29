using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ClipManager.Editor;

/// <summary>
/// Bereich ausschneiden (Kev, 29.12.2026, wie das Snipping Tool): Der Kamera-Knopf öffnet ein Menü mit „Ganzes Bild“ und
/// „Bereich ausschneiden“. Beim Bereich hält das Video an und wird dunkel, man zieht ein Rechteck, und beim Loslassen ist
/// der Ausschnitt kopiert und gespeichert. Das Bild selbst holt <see cref="TakeStillAsync"/>.
/// </summary>
public partial class EditorView
{
    private bool _areaMode;

    /// <summary>Hier wurde angefangen zu ziehen (Punkt auf <see cref="VideoFrame"/>).</summary>
    private Point? _areaStart;

    private Point _areaEnd;

    private void Still_Click(object sender, RoutedEventArgs e)
    {
        EndArea();
        if (_timeline == null)
        {
            return;
        }

        var menu = BuildMenu(
            StillButton,
            (Tr("Ganzes Bild", "Whole image"), SymbolRegular.Camera24, () => _ = TakeStillAsync(save: false)),
            (Tr("Bereich ausschneiden", "Select an area"), SymbolRegular.Cut24, StartArea));
        DressStillItems(menu, 0, 1);

        // Über dem Knopf, rechts bündig, damit es auch am Fensterrand ganz zu sehen ist.
        menu.Placement = PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = (popup, target, _) => new[]
        {
            new CustomPopupPlacement(new Point(target.Width - popup.Width, -popup.Height - 4), PopupPrimaryAxis.Horizontal),
        };
        menu.IsOpen = true;
    }

    /// <summary>Tasten und Snipping-Symbol an die beiden Einträge (Knopf-Menü und Rechtsklick ins Video).</summary>
    private void DressStillItems(ContextMenu menu, int whole, int area)
    {
        ((MenuItem)menu.Items[whole]!).InputGestureText = Tr("Strg+C", "Ctrl+C");
        var item = (MenuItem)menu.Items[area]!;
        item.InputGestureText = Tr("Strg+Umschalt+C", "Ctrl+Shift+C");
        item.IsEnabled = CanPickArea;
        var width = ((FrameworkElement)item.Icon).Width;
        item.Icon = new ContentControl { Style = (Style)FindResource("SnipBadge"), Width = width };
    }

    /// <summary>Nicht, solange die KI verfolgt (das Video springt dabei) oder noch ein Bild geholt wird.</summary>
    private bool CanPickArea => _timeline != null && !_closed && !_stillBusy && _zoomTrackCts == null && FrameW > 0 && FrameH > 0;

    private void StartArea()
    {
        if (_areaMode || !CanPickArea)
        {
            return;
        }

        SetPlaying(false);
        _autoStartPending = false;
        StopZoomEditing();
        EndPenMode();
        CloseTools();
        SelectOverlay(null);
        TimelineView.CutMode = false;
        HideStillCard();
        _areaMode = true;
        _areaStart = null;
        AreaCanvas.Visibility = Visibility.Visible;
        UpdateGifVisibility(); // die GIF-Karte ragt ins Video
        DrawArea();
    }

    private void EndArea()
    {
        if (!_areaMode)
        {
            return;
        }

        _areaMode = false;
        _areaStart = null;
        AreaCanvas.ReleaseMouseCapture();
        AreaCanvas.Visibility = Visibility.Collapsed;
        UpdateGifVisibility();
    }

    /// <summary>Der gezogene Bereich in Pixeln des Originals, null = noch keiner.</summary>
    private PixelRect? PickedArea()
    {
        var (width, height) = StillSize();
        return _areaStart is { } start
            ? StillArea.FromDrag(start.X, start.Y, _areaEnd.X, _areaEnd.Y, FrameW, FrameH, width, height)
            : null;
    }

    private void DrawArea()
    {
        var all = new RectangleGeometry(new Rect(0, 0, AreaCanvas.ActualWidth, AreaCanvas.ActualHeight));
        var area = PickedArea();
        AreaBox.Visibility = AreaSize.Visibility = area != null ? Visibility.Visible : Visibility.Collapsed;
        AreaHint.Visibility = _areaStart == null ? Visibility.Visible : Visibility.Collapsed;
        if (area is not { } pixels || _areaStart is not { } start)
        {
            AreaDim.Data = all;
            return;
        }

        var frame = new Rect(0, 0, FrameW, FrameH);
        var box = Rect.Intersect(new Rect(start, _areaEnd), frame);
        box.Offset(VideoFrame.TranslatePoint(new Point(), AreaCanvas) - new Point());
        AreaDim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(box));
        Canvas.SetLeft(AreaBox, box.X - 2);
        Canvas.SetTop(AreaBox, box.Y - 2);
        AreaBox.Width = box.Width + 4;
        AreaBox.Height = box.Height + 4;

        AreaSizeText.Text = $"{pixels.Width} × {pixels.Height}";
        AreaSize.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var label = AreaSize.DesiredSize;
        Canvas.SetLeft(AreaSize, Math.Max(0, Math.Min(box.X, AreaCanvas.ActualWidth - label.Width)));
        // Über dem Rahmen, ganz oben im Bild innen
        Canvas.SetTop(AreaSize, box.Y >= label.Height + 6 ? box.Y - label.Height - 6 : box.Y + 6);
    }

    private void Area_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _areaStart = _areaEnd = InFrame(e);
        AreaCanvas.CaptureMouse();
        DrawArea();
    }

    private void Area_MouseMove(object sender, MouseEventArgs e)
    {
        if (_areaStart != null)
        {
            _areaEnd = InFrame(e);
            DrawArea();
        }
    }

    private void Area_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_areaStart == null)
        {
            return;
        }

        _areaEnd = InFrame(e);
        var area = PickedArea();
        if (area == null)
        {
            // Nur geklickt: nochmal probieren lassen
            _areaStart = null;
            AreaCanvas.ReleaseMouseCapture();
            DrawArea();
            return;
        }

        EndArea();
        _ = TakeStillAsync(save: false, area);
    }

    /// <summary>Rechtsklick bricht ab, wie Esc.</summary>
    private void Area_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        EndArea();
    }

    /// <summary>Beim Ziehen kam etwas dazwischen (z.B. Alt+Tab): von vorne anfangen lassen.</summary>
    private void Area_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_areaMode && _areaStart != null)
        {
            _areaStart = null;
            DrawArea();
        }
    }

    private void Area_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_areaMode)
        {
            DrawArea();
        }
    }

    private Point InFrame(MouseEventArgs e)
    {
        var p = e.GetPosition(VideoFrame);
        return new Point(Math.Clamp(p.X, 0, FrameW), Math.Clamp(p.Y, 0, FrameH));
    }
}
