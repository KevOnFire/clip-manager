using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipManager.Core;
using ClipManager.Core.Library;

namespace ClipManager.Views;

/// <summary>Icon eines Spiels für die Anzeige. Alle Kacheln eines Spiels teilen sich eins; das Bild kommt evtl. später dazu.</summary>
public sealed class GameIcon : INotifyPropertyChanged
{
    private ImageSource? _image;
    private bool _isSearching;

    internal GameIcon(string key, string name)
    {
        Key = key;
        Name = name;
        Letter = char.ToUpperInvariant(name.FirstOrDefault(char.IsLetterOrDigit, '?')).ToString();

        // Feste Farbe je Spiel (string.GetHashCode wäre bei jedem Start anders).
        var hue = key.Aggregate(0, (h, ch) => ((h * 31) + ch) % 360);
        var brush = new SolidColorBrush(FromHue(hue));
        brush.Freeze();
        LetterBackground = brush;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get; }

    public string Name { get; }

    public string Letter { get; }

    public Brush LetterBackground { get; }

    public ImageSource? Image
    {
        get => _image;
        internal set
        {
            _image = value;
            Changed(nameof(Image));
            Changed(nameof(LetterVisibility));
        }
    }

    /// <summary>Wird noch gesucht: so lange ein leeres Feld statt des Buchstabens, damit nichts umspringt.</summary>
    internal bool IsSearching
    {
        get => _isSearching;
        set
        {
            _isSearching = value;
            Changed(nameof(LetterVisibility));
        }
    }

    public Visibility LetterVisibility => _image == null && !_isSearching ? Visibility.Visible : Visibility.Collapsed;

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Gedeckte Farbe (Sättigung 45 %, Helligkeit 38 %), auf der weiße Schrift gut lesbar ist.</summary>
    private static Color FromHue(int hue)
    {
        byte Channel(int n)
        {
            var k = (n + (hue / 30.0)) % 12;
            return (byte)Math.Round(255 * (0.38 - (0.171 * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1)))));
        }

        return Color.FromRgb(Channel(0), Channel(8), Channel(4));
    }
}

/// <summary>
/// Sucht und merkt die Spiel-Icons: Steam auf dem PC → installierte Programme (<see cref="ShellIcons"/>) → Steam-Suche
/// im Netz (<see cref="SteamIcons"/>), sonst Anfangsbuchstabe. Eins nach dem anderen im Hintergrund.
/// Nur aus dem Fenster-Thread benutzen.
/// </summary>
internal static class GameIcons
{
    private const int MaxSize = 128;

    private static readonly GameIconStore Store = new(GameIconStore.DefaultFolder);

    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, GameIcon> Icons = new(StringComparer.Ordinal);
    private static readonly Queue<GameIcon> Waiting = new();
    private static readonly HashSet<string> Unfinished = new(StringComparer.Ordinal);
    private static readonly Lazy<(string? Folder, IReadOnlyDictionary<string, string> Apps)> Steam = new(FindSteam);
    private static bool _running;
    private static DateTime _offlineUntil;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Clippy");
        return client;
    }

    /// <summary>Icon des Spiels; fehlt das Bild noch, wird es gesucht und erscheint dann von selbst. null = Icons sind aus.</summary>
    public static GameIcon? Get(string game)
    {
        var key = ClipGames.Key(game);
        if (!App.Settings.GameIcons || key.Length == 0)
        {
            return null;
        }

        if (!Icons.TryGetValue(key, out var icon))
        {
            Icons[key] = icon = new GameIcon(key, game);
            Load(icon);
        }
        else if (Unfinished.Contains(key) && DateTime.UtcNow > _offlineUntil)
        {
            // Beim letzten Mal war Steam nicht zu erreichen.
            Search(icon);
        }

        return icon;
    }

    /// <summary>Gemerkte Bilddatei des Spiels, null = noch keine. Sucht nicht.</summary>
    public static string? FileOf(string game) => Store.Find(ClipGames.Key(game));

    /// <summary>Icon, das nur für einzelne Clips gewählt wurde (Schlüssel aus <see cref="SaveForClip"/>). null = Icons sind aus.</summary>
    public static GameIcon? GetForClip(string key, string? game)
    {
        if (!App.Settings.GameIcons)
        {
            return null;
        }

        if (!Icons.TryGetValue(key, out var icon))
        {
            Icons[key] = icon = new GameIcon(key, game ?? Tr("Eigenes Icon", "Custom icon"));
            try
            {
                if (Store.Find(key) is { } file)
                {
                    icon.Image = Decode(File.ReadAllBytes(file));
                }
            }
            catch (Exception ex)
            {
                Log.Error($"Eigenes Icon {key} ist nicht lesbar", ex);
            }
        }

        return icon;
    }

    /// <summary>Selbst gewählte Datei (Bild oder Programm) als kleines PNG.</summary>
    public static byte[] ReadChosen(string file)
    {
        var image = string.Equals(Path.GetExtension(file), ".exe", StringComparison.OrdinalIgnoreCase)
            ? ShellIcons.FromFile(file) ?? throw new InvalidDataException(Tr("Kein Icon in der Datei", "No icon in the file"))
            : Decode(File.ReadAllBytes(file));
        var scale = Math.Min(1.0, (double)MaxSize / Math.Min(image.PixelWidth, image.PixelHeight));
        return Png(scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image);
    }

    /// <summary>Bild ab jetzt immer für dieses Spiel nehmen.</summary>
    public static void SetCustom(string game, byte[] png)
    {
        Store.SaveCustom(ClipGames.Key(game), png);
        if (Get(game) is { } icon)
        {
            icon.Image = Decode(png);
        }
    }

    /// <summary>Bild nur für einzelne Clips ablegen, liefert den Schlüssel für die Datenbank.</summary>
    public static string SaveForClip(byte[] png) => Store.SaveForClip(png);

    /// <summary>Für dieses Spiel nur den Anfangsbuchstaben zeigen und nicht mehr suchen.</summary>
    public static void SetLetterOnly(string game)
    {
        Store.SetLetterOnly(ClipGames.Key(game));
        if (Get(game) is { } icon)
        {
            icon.Image = null;
        }
    }

    /// <summary>Gefundenes und eigenes Bild vergessen und nochmal suchen.</summary>
    public static void SearchAgain(string game)
    {
        if (Get(game) is not { } icon)
        {
            return;
        }

        try
        {
            Store.Forget(icon.Key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Spiel-Icon konnte nicht gelöscht werden", ex);
            return;
        }

        _offlineUntil = default;
        icon.Image = null;
        Search(icon);
    }

    private static void Load(GameIcon icon)
    {
        try
        {
            if (Store.Find(icon.Key) is { } file)
            {
                icon.Image = Decode(File.ReadAllBytes(file));
                return;
            }

            if (Store.IsLetterOnly(icon.Key) || Store.IsMissing(icon.Key, DateTime.UtcNow))
            {
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Spiel-Icon {icon.Key} ist nicht lesbar, wird neu gesucht", ex);
        }

        Search(icon);
    }

    private static void Search(GameIcon icon)
    {
        Unfinished.Remove(icon.Key);
        if (icon.IsSearching)
        {
            return;
        }

        icon.IsSearching = true;
        Waiting.Enqueue(icon);
        if (!_running)
        {
            _running = true;
            _ = RunAsync();
        }
    }

    private static async Task RunAsync()
    {
        while (Waiting.TryDequeue(out var icon))
        {
            try
            {
                await FindAsync(icon);
            }
            catch (Exception ex)
            {
                // Ein einzelnes Icon darf die anderen nicht aufhalten.
                Log.Error($"Spiel-Icon für {icon.Name} konnte nicht gesucht werden", ex);
                Unfinished.Add(icon.Key);
                _offlineUntil = DateTime.UtcNow.AddMinutes(10);
            }

            icon.IsSearching = false;
        }

        _running = false;
    }

    private static async Task FindAsync(GameIcon icon)
    {
        var bytes = await Task.Run(() => OnThisPc(icon.Name));
        if (bytes == null)
        {
            // Ausgeschaltet, während noch gesucht wurde: nichts mehr ins Netz schicken.
            if (!App.Settings.GameIcons || DateTime.UtcNow < _offlineUntil)
            {
                Unfinished.Add(icon.Key);
                return;
            }

            bytes = await SteamIcons.SearchAsync(Http, icon.Name);
            await Task.Delay(250);
        }

        // Inzwischen selbst ein Bild (oder den Buchstaben) gewählt? Dann bleibt das.
        if (icon.Image != null || Store.IsLetterOnly(icon.Key))
        {
            return;
        }

        if (bytes == null)
        {
            Store.MarkMissing(icon.Key);
            return;
        }

        var image = Decode(bytes);
        Store.SaveFound(icon.Key, bytes);
        icon.Image = image;
    }

    private static byte[]? OnThisPc(string game)
    {
        try
        {
            var (folder, apps) = Steam.Value;
            foreach (var name in SteamIcons.NamesOf(game))
            {
                if (folder != null && apps.TryGetValue(ClipGames.Key(name), out var id) && SteamIcons.FromCache(folder, id) is { } icon)
                {
                    return icon;
                }
            }

            return ShellIcons.Find(game) is { } image ? Png(image) : null;
        }
        catch (Exception ex)
        {
            Log.Error($"Spiel-Icon für {game} auf dem PC suchen", ex);
            return null;
        }
    }

    private static (string?, IReadOnlyDictionary<string, string>) FindSteam()
    {
        using var steam = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return steam?.GetValue("SteamPath") is string path && Directory.Exists(path)
            ? (path, SteamIcons.InstalledApps(path))
            : (null, new Dictionary<string, string>());
    }

    private static BitmapSource Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        // .ico enthält mehrere Größen: die größte nehmen.
        var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
        frame.Freeze();
        return frame;
    }

    private static byte[] Png(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        // Ohne Metadaten des Bildes (Kamera, Ort …), fürs Icon braucht sie niemand.
        encoder.Frames.Add(BitmapFrame.Create(image, null, null, null));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
