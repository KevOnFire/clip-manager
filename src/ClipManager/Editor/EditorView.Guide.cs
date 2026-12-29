using System.Windows;
using ClipManager.Core.Guide;

namespace ClipManager.Editor;

/// <summary>Stand der Bearbeitung, an dem die Tour merkt, ob man die Aufgabe gemacht hat.</summary>
public sealed record TourState(TimeSpan In, TimeSpan Out, int Removed, string Tracks, bool Modes);

// Was Tour und Anleitung vom Editor brauchen
public partial class EditorView
{
    private void Help_Click(object sender, RoutedEventArgs e) => MainWindow.ShowGuideFrom(this);

    /// <summary>Null, solange der Clip noch lädt.</summary>
    public TourState? TourState => _timeline is not { } t || (t.Tracks.Count == 0 && _info?.AudioTracks.Count > 0) ? null
        : new(t.In, t.Out, t.Segments.Count(s => s.Removed), string.Join(' ', t.Tracks.Select(x => $"{x.Enabled}{x.Volume:0.##}")), _showObjects || TimelineView.ShowZoom);

    /// <summary>Spuren ausklappen und zeigen, sonst fehlt der Tour, worauf sie zeigt.</summary>
    public void PrepareSpot(TourSpot spot)
    {
        if (_tracksCollapsed)
        {
            SetTracksCollapsed(false, animate: false);
        }

        if (spot is TourSpot.Track or TourSpot.Ends or TourSpot.Cut)
        {
            SetShowZoom(false);
            SetShowObjects(false, persist: false);
        }

        if (spot != TourSpot.Cut)
        {
            TimelineView.CutMode = false;
        }
    }

    public bool ScissorsInHand => TimelineView.CutMode;

    /// <summary>Alles, was zu einer Stelle gehört. Beim Filmstreifen nur der Streifen, nicht die Spuren darunter.</summary>
    public IReadOnlyList<(FrameworkElement Element, Rect? Part)> SpotsOf(TourSpot spot) => spot switch
    {
        TourSpot.Ends => [Strip()],
        TourSpot.Cut => [Strip(), (CutButton, null)],
        TourSpot.Track => [(TrackHeaders, null)],
        TourSpot.Modes => [(ObjectsModeSwitch, null)],
        TourSpot.Snapshot => [(StillButton, null), (GifButton, null)],
        TourSpot.Export => [(ExportButton, null)],
        _ => [],
    };

    private (FrameworkElement, Rect?) Strip() => (TimelineView, new Rect(0, 0, TimelineView.ActualWidth, TimelineControl.LanesTop - 4));
}
