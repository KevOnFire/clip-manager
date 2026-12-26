using System.Windows;
using System.Windows.Controls;
using ClipManager.Core.Feedback;

namespace ClipManager.Views;

/// <summary>
/// Einstellungen → Feedback: Wunsch, Fehler oder Lob schreiben. Clippy öffnet damit die ausgefüllte Seite auf GitHub,
/// abgeschickt wird dort.
/// </summary>
public partial class FeedbackCard : UserControl
{
    private readonly string _pcInfo = PcInfo.Text;

    public FeedbackCard()
    {
        InitializeComponent();
        MessageInput.MaxLength = FeedbackLink.MaxTextLength;
        InfoText.Text = _pcInfo;
        WishTile.IsChecked = true;
        ShowCount();
    }

    private FeedbackKind Kind =>
        BugTile.IsChecked == true ? FeedbackKind.Bug : PraiseTile.IsChecked == true ? FeedbackKind.Praise : FeedbackKind.Wish;

    private void Kind_Checked(object sender, RoutedEventArgs e) => MessageHint.Text = Kind switch
    {
        FeedbackKind.Bug => "Was hast du gemacht und was ist dann passiert? Zum Beispiel: „Beim Exportieren bleibt der Balken bei 80 % stehen.“",
        FeedbackKind.Praise => "Was gefällt dir an Clippy?",
        _ => "Was soll Clippy können? Zum Beispiel: „Zwei Clips hintereinander zu einem Video zusammenfügen.“",
    };

    private void Message_TextChanged(object sender, TextChangedEventArgs e) => ShowCount();

    private void ShowCount()
    {
        CountText.Text = $"{MessageInput.Text.Length} / {FeedbackLink.MaxTextLength}";
        MessageHint.Visibility = MessageInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SendButton.IsEnabled = !string.IsNullOrWhiteSpace(MessageInput.Text);
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        var page = FeedbackLink.Build(Kind, MessageInput.Text, InfoCheck.IsChecked == true ? _pcInfo : null);
        SendButton.IsEnabled = false;
        try
        {
            if (page.TextToCopy != null && !await ClipboardFiles.SetTextAsync(page.TextToCopy))
            {
                await Dialogs.ErrorAsync("Die Zwischenablage ist gerade belegt. Versuch es bitte gleich noch mal.");
                return;
            }

            if (!ShellFiles.OpenWebPage(page.Url))
            {
                await Dialogs.ErrorAsync($"Der Browser ließ sich nicht öffnen. Dein Text steht noch da.\n\nDu kannst auch selbst auf diese Seite gehen: {FeedbackLink.ListPage}");
                return;
            }
        }
        finally
        {
            ShowCount();
        }

        OpenedText.Text = page.TextToCopy == null
            ? "Die Seite ist im Browser offen und schon ausgefüllt. Klick dort nur noch unten auf „Create“, dann ist dein Feedback da."
            : "Die Seite ist im Browser offen. Dein Text war zu lang zum Ausfüllen, ist aber schon kopiert: Klick dort ins Textfeld, drück Strg+A und Strg+V, dann unten auf „Create“.";
        // Nur versteckt: Die Karte behält so ihre Größe
        FormPanel.Visibility = Visibility.Hidden;
        OpenedPanel.Visibility = Visibility.Visible;
        Motion.FadeIn(OpenedPanel, 14, 280, 0);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ShowForm();

    private void New_Click(object sender, RoutedEventArgs e)
    {
        MessageInput.Clear();
        ShowForm();
    }

    private void ShowForm()
    {
        OpenedPanel.Visibility = Visibility.Collapsed;
        FormPanel.Visibility = Visibility.Visible;
        MessageInput.Focus();
    }

    private void ShowAll_Click(object sender, RoutedEventArgs e) => ShellFiles.OpenWebPage(FeedbackLink.ListPage);
}
