using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipManager.Core.Library;
using ClipManager.Core.Media;

namespace ClipManager.Views;

/// <summary>Daten für eine Kachel in der Bibliothek.</summary>
public sealed class ClipTileViewModel : INotifyPropertyChanged
{
    private bool _isFavorite;
    private bool _isEdited;
    private ImageSource? _thumbnail;
    private MediaInfo? _info;

    public ClipTileViewModel(ClipFile clip, bool isFavorite, bool isEdited = false, string? displayName = null)
    {
        Clip = clip;
        _isFavorite = isFavorite;
        _isEdited = isEdited;
        _displayName = displayName;
    }

    private string? _displayName;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ClipFile Clip { get; }

    /// <summary>Angezeigter Name: eigener Name im Programm, sonst der Dateiname.</summary>
    public string Name => string.IsNullOrWhiteSpace(_displayName) ? Clip.Name : _displayName;

    /// <summary>Eigener Name im Programm (null = Dateiname).</summary>
    public string? DisplayName
    {
        get => _displayName;
        set
        {
            _displayName = value;
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(ToolTipText));
        }
    }

    public string ToolTipText => string.IsNullOrWhiteSpace(_displayName) ? Clip.Name : $"{_displayName}\n{Tr("Datei", "File")}: {Path.GetFileName(Clip.Path)}";

    public string DateText => Clip.RecordedLocal.ToString(Tr("dd.MM.yyyy · HH:mm", "dd MMM yyyy · HH:mm"), Translation.Culture);

    public string Details
    {
        get
        {
            var size = Clip.SizeBytes >= 1024L * 1024 * 1024
                ? (Clip.SizeBytes / (1024d * 1024 * 1024)).ToString("0.0", Translation.Culture) + " GB"
                : (Clip.SizeBytes / (1024d * 1024)).ToString("0", Translation.Culture) + " MB";
            if (_info is not { Height: > 0 } info)
            {
                return size;
            }

            var tracks = info.AudioTracks.Count == 1 ? Tr("1 Spur", "1 track") : Tr($"{info.AudioTracks.Count} Spuren", $"{info.AudioTracks.Count} tracks");
            return $"{info.Height}p{Math.Round(info.Fps)} · {tracks} · {size}";
        }
    }

    /// <summary>Zweite Zeile auf dem Glasstreifen der Kachel, kurz genug, dass die Größe immer zu sehen ist: Datum · Format · Größe.</summary>
    public string MetaText => ClipLabels.TileLine(
        Clip.RecordedLocal,
        DateTime.Now,
        _info is { } info ? ClipLabels.Format(info.Height, info.Fps) : null,
        Clip.SizeBytes);

    /// <summary>Alles ausführlich beim Drüberfahren über die zweite Zeile.</summary>
    public string MetaToolTip => $"{DateText} · {Details}";

    private bool _isPreviewing;

    /// <summary>Die stumme Hover-Vorschau läuft gerade in dieser Kachel (Fortschrittsbalken + „Vorschau“).</summary>
    public bool IsPreviewing
    {
        get => _isPreviewing;
        set
        {
            if (_isPreviewing != value)
            {
                _isPreviewing = value;
                OnPropertyChanged();
            }
        }
    }

    private double _previewProgress;

    /// <summary>Wie weit die Hover-Vorschau ist (0..1), für den dünnen Balken über dem Glasstreifen.</summary>
    public double PreviewProgress
    {
        get => _previewProgress;
        set
        {
            var v = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            if (Math.Abs(_previewProgress - v) > 0.0001)
            {
                _previewProgress = v;
                OnPropertyChanged();
            }
        }
    }

    public string DurationText => _info is { } i && i.Duration > TimeSpan.Zero ? FormatDuration(i.Duration) : string.Empty;

    public bool HasDuration => DurationText.Length > 0;

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Für diesen Clip sind Schnitte gespeichert (Schere auf der Kachel).</summary>
    public bool IsEdited
    {
        get => _isEdited;
        set
        {
            if (_isEdited != value)
            {
                _isEdited = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _hasLink;

    /// <summary>Der Clip ist als Link online (Link-Symbol neben der Schere).</summary>
    public bool HasLink
    {
        get => _hasLink;
        set
        {
            if (_hasLink != value)
            {
                _hasLink = value;
                OnPropertyChanged();
            }
        }
    }

    private string? _linkText;

    /// <summary>Text neben dem Link-Symbol, solange die Maus darauf ist (null = „Link kopieren“).</summary>
    public string? LinkText
    {
        get => _linkText ?? Tr("Link kopieren", "Copy link");
        set
        {
            _linkText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Clip ist versteckt (nur in der Ansicht "Versteckt" zu sehen). Steuert "Verstecken"/"Wieder anzeigen" im Menü.</summary>
    public bool IsHidden { get; init; }

    public bool IsNotHidden => !IsHidden;

    private bool _isNew;

    /// <summary>Neuer Clip, der noch nicht im Editor geöffnet wurde ("NEU" + kurzes Aufleuchten).</summary>
    public bool IsNew
    {
        get => _isNew;
        set
        {
            if (_isNew != value)
            {
                _isNew = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// Kachel ist neu auf der Seite und soll eingeblendet werden; Wert = Verzögerung in ms (gestaffelt), null = nicht animieren.
    /// Wird nach dem Einblenden gelöscht.
    /// </summary>
    public int? EnterDelayMs { get; set; }

    private bool _isFlashing;

    /// <summary>Clip, aus dem man gerade aus dem Editor zurückkommt: leuchtet kurz auf.</summary>
    public bool IsFlashing
    {
        get => _isFlashing;
        set
        {
            if (_isFlashing != value)
            {
                _isFlashing = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _isJumpDay;

    /// <summary>Clip vom Tag, zu dem über die Suche gesprungen wurde: bleibt dünn umrandet.</summary>
    public bool IsJumpDay
    {
        get => _isJumpDay;
        set
        {
            if (_isJumpDay != value)
            {
                _isJumpDay = value;
                OnPropertyChanged();
            }
        }
    }

    private GameIcon? _gameIcon;

    /// <summary>Icon des Spiels links neben Name und Infos (null = kein Spiel erkannt oder Icons aus).</summary>
    public GameIcon? GameIcon
    {
        get => _gameIcon;
        set
        {
            if (!ReferenceEquals(_gameIcon, value))
            {
                _gameIcon = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasGameIcon));
            }
        }
    }

    public bool HasGameIcon => _gameIcon != null;

    private bool _isSelected;
    private bool _selectionMode;

    /// <summary>In der Mehrfachauswahl markiert.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowSelectCircle));
            }
        }
    }

    /// <summary>Auswahl-Modus ist an: leerer Kreis auf nicht markierten Kacheln.</summary>
    public bool SelectionMode
    {
        get => _selectionMode;
        set
        {
            if (_selectionMode != value)
            {
                _selectionMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowSelectCircle));
            }
        }
    }

    public bool ShowSelectCircle => _selectionMode && !_isSelected;

    /// <summary>Was nach dem Schneiden übrig bleibt (leer = ungeschnitten). Hover-Vorschau läuft nur darin.</summary>
    public IReadOnlyList<ClipManager.Core.Editing.TimeRange> KeptRanges { get; set; } = Array.Empty<ClipManager.Core.Editing.TimeRange>();

    /// <summary>Stelle, von der das angezeigte Vorschaubild stammt (null = Standardstelle).</summary>
    public TimeSpan? ThumbnailAt { get; set; }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            _thumbnail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasThumbnail));
        }
    }

    public bool HasThumbnail => _thumbnail != null;

    public MediaInfo? Info
    {
        get => _info;
        set
        {
            _info = value;
            OnPropertyChanged(nameof(DurationText));
            OnPropertyChanged(nameof(HasDuration));
            OnPropertyChanged(nameof(Details));
            OnPropertyChanged(nameof(MetaText));
            OnPropertyChanged(nameof(MetaToolTip));
        }
    }

    public static string FormatDuration(TimeSpan d) =>
        d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss", Translation.Culture) : d.ToString(@"mm\:ss", Translation.Culture);

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
