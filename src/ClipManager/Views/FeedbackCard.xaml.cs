using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core;
using ClipManager.Core.Feedback;
using Microsoft.Data.Sqlite;

namespace ClipManager.Views;

/// <summary>Einstellungen → Feedback: Wunsch, Fehler oder Lob schreiben und direkt abschicken (<see cref="FeedbackSender"/>).</summary>
public partial class FeedbackCard : UserControl
{
    private static readonly Lazy<HttpClient> Http = new(FeedbackSender.CreateClient);

    private readonly string _pcInfo = PcInfo.Text;
    private readonly ObservableCollection<AttachedImage> _images = [];
    private bool _busy;
    private int _loadingImages;

    public FeedbackCard()
    {
        InitializeComponent();
        MessageInput.MaxLength = FeedbackSender.MaxTextLength;
        NameInput.MaxLength = FeedbackSender.MaxNameLength;
        InfoRow.Hint = _pcInfo;
        ImageList.ItemsSource = _images;
        _images.CollectionChanged += (_, _) => ShowImages();
        WishTile.IsChecked = true;
        ShowState();
    }

    private static bool IsReady => FeedbackSender.Endpoint.Length > 0;

    private FeedbackKind Kind =>
        BugTile.IsChecked == true ? FeedbackKind.Bug : PraiseTile.IsChecked == true ? FeedbackKind.Praise : FeedbackKind.Wish;

    private void Kind_Checked(object sender, RoutedEventArgs e)
    {
        MessageHint.Text = Kind switch
        {
            FeedbackKind.Bug => Tr("Was hast du gemacht und was ist dann passiert? Zum Beispiel: „Beim Exportieren bleibt der Balken bei 80 % stehen.“",
                "What did you do and what happened then? For example: “When exporting, the bar gets stuck at 80%.”"),
            FeedbackKind.Praise => Tr("Was gefällt dir an Clippy?", "What do you like about Clippy?"),
            _ => Tr("Was soll Clippy können? Zum Beispiel: „Zwei Clips hintereinander zu einem Video zusammenfügen.“",
                "What should Clippy be able to do? For example: “Join two clips into one video.”"),
        };
        LogPanel.Visibility = Kind == FeedbackKind.Bug ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Message_TextChanged(object sender, TextChangedEventArgs e) => ShowState();

    private void ShowState()
    {
        CountText.Text = $"{MessageInput.Text.Length} / {FeedbackSender.MaxTextLength}";
        MessageHint.Visibility = MessageInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        FormPanel.IsEnabled = !_busy;
        SendButton.IsEnabled = IsReady && !_busy && _loadingImages == 0 && !string.IsNullOrWhiteSpace(MessageInput.Text);
        SendButton.Content = _busy ? Tr("Wird gesendet …", "Sending …") : Tr("Absenden", "Send");
        SendHint.Text = IsReady ? Tr("Deine Clips bleiben bei dir.", "Your clips stay with you.") : Tr("Das Absenden wird gerade noch eingerichtet.", "Sending is still being set up.");
    }

    private void ShowImages()
    {
        for (var i = 0; i < _images.Count; i++)
        {
            _images[i].SetNumber(i + 1);
        }

        ImageList.Items.Refresh();
        var room = _images.Count < FeedbackSender.MaxImages ? Visibility.Visible : Visibility.Collapsed;
        AddImageButton.Visibility = room;
        ImageHint.Visibility = room;
    }

    private async void AddImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = Tr("Bild anhängen", "Attach image"), Filter = FeedbackImage.DialogFilter, Multiselect = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            await AddFilesAsync(dialog.FileNames);
        }
    }

    private void RemoveImage_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && ((FrameworkElement)sender).Tag is AttachedImage image)
        {
            _images.Remove(image);
        }
    }

    /// <summary>Strg+V mit einem Bild (oder Bilddateien) in der Zwischenablage hängt es an, Text landet normal im Feld.</summary>
    private async void Card_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control || _busy || FormPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        string[]? files = null;
        System.Windows.Media.Imaging.BitmapSource? bitmap = null;
        try
        {
            if (Clipboard.ContainsText())
            {
                return;
            }

            if (Clipboard.ContainsFileDropList())
            {
                files = Clipboard.GetFileDropList().Cast<string>().ToArray();
            }
            else if (Clipboard.ContainsImage())
            {
                bitmap = Clipboard.GetImage();
            }
        }
        catch (ExternalException ex)
        {
            Log.Error("Bild aus der Zwischenablage", ex);
            return;
        }

        if (files != null)
        {
            e.Handled = true;
            await AddFilesAsync(files);
        }
        else if (bitmap != null)
        {
            e.Handled = true;
            Add(FeedbackImage.Encode(bitmap));
        }
    }

    private async Task AddFilesAsync(IReadOnlyCollection<string> files)
    {
        var failed = 0;
        // Solange nicht absenden, sonst ginge die Nachricht ohne das Bild raus
        _loadingImages++;
        ShowState();
        try
        {
            foreach (var file in files.Take(FeedbackSender.MaxImages - _images.Count).ToList())
            {
                if (await Task.Run(() => FeedbackImage.FromFile(file)) is { } jpeg)
                {
                    Add(jpeg);
                }
                else
                {
                    failed++;
                }
            }
        }
        finally
        {
            _loadingImages--;
            ShowState();
        }

        if (failed > 0)
        {
            await Dialogs.ErrorAsync(failed == 1 ? Tr("Diese Datei ist kein Bild, das Clippy lesen kann.",
                "This file isn't an image Clippy can read.") : Tr($"{failed} Dateien sind keine Bilder, die Clippy lesen kann.",
                $"{failed} files aren't images Clippy can read."));
        }
    }

    private void Add(byte[] jpeg)
    {
        if (_images.Count < FeedbackSender.MaxImages && !_busy)
        {
            _images.Add(new AttachedImage(jpeg));
        }
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        var kind = Kind;
        var text = MessageInput.Text;
        var name = NameInput.Text;
        var info = InfoCheck.IsChecked == true ? _pcInfo : null;
        var withLog = kind == FeedbackKind.Bug && LogCheck.IsChecked == true;
        var images = _images.Select(i => i.Jpeg).ToList();

        _busy = true;
        ShowState();
        string? problem = null;
        try
        {
            await Task.Run(() => new FeedbackSender(Http.Value).SendAsync(
                new FeedbackMessage(kind, text, name, info, images, withLog ? ReadLog() : null)));
        }
        catch (FeedbackException ex)
        {
            problem = ex.Message;
        }
        finally
        {
            _busy = false;
            ShowState();
        }

        if (problem != null)
        {
            await Dialogs.ErrorAsync(problem);
            return;
        }

        // Nur versteckt: Die Karte behält so ihre Größe
        FormPanel.Visibility = Visibility.Hidden;
        SentPanel.Visibility = Visibility.Visible;
        Motion.FadeIn(SentPanel, 14, 280, 0);
        MessageInput.Clear();
        _images.Clear();
    }

    /// <summary>Log ohne Pfade und Namen. Lassen sich die Clip-Namen nicht holen, geht es lieber gar nicht mit.</summary>
    private static string? ReadLog()
    {
        try
        {
            var clips = App.Db.GetDurations().Keys.Select(Path.GetFileNameWithoutExtension).Concat(App.Db.GetDisplayNames().Values);
            var home = Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            return FeedbackLog.Read(Log.FilePath, [Environment.UserName, Environment.MachineName, home], clips.OfType<string>());
        }
        catch (SqliteException ex)
        {
            Log.Error("Clip-Namen fürs Feedback", ex);
            return null;
        }
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        SentPanel.Visibility = Visibility.Collapsed;
        FormPanel.Visibility = Visibility.Visible;
        MessageInput.Focus();
    }

    /// <summary>Angehängtes Bild als kleiner Chip.</summary>
    private sealed class AttachedImage(byte[] jpeg)
    {
        public byte[] Jpeg { get; } = jpeg;

        public ImageSource Preview { get; } = FeedbackImage.Thumbnail(jpeg);

        public string Label { get; private set; } = string.Empty;

        public string RemoveLabel => Tr($"{Label} entfernen", $"Remove {Label}");

        public void SetNumber(int number) => Label = Tr($"Bild {number}", $"Image {number}");
    }
}
