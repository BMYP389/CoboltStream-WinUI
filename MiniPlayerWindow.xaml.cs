using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace CoboltStreamWinUI;

// Small always-on-top window with the cover, title and transport buttons.
public sealed partial class MiniPlayerWindow : Window
{
    public MiniPlayerWindow()
    {
        InitializeComponent();
        Title = "Cobolt Stream Mini";
        AppWindow.SetIcon("Assets/AppIcon.ico");
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        const int width = 400;
        const int height = 128;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        int x = area.WorkArea.X + Math.Max(16, area.WorkArea.Width - width - 16);
        int y = area.WorkArea.Y + Math.Max(16, area.WorkArea.Height - height - 16);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));

        Closed += (_, _) =>
        {
            if (App.MiniWindow == this) App.MiniWindow = null;
        };
        Refresh();
    }

    public void Refresh()
    {
        var page = App.Player;
        if (page == null) return;
        MiniTitle.Text = page.MiniTitle;
        MiniArtist.Text = page.MiniArtist;
        MiniPlayPauseIcon.Glyph = page.MiniIsPlaying ? "\uE769" : "\uE768";
        var cover = page.MiniCoverBrush();
        if (cover != null) MiniCover.Background = cover;
    }

    private void MiniPreviousButton_Click(object sender, RoutedEventArgs e)
    {
        App.Player?.ExternalPrevious();
        Refresh();
    }

    private void MiniPlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        App.Player?.ExternalTogglePlayPause();
        Refresh();
    }

    private void MiniNextButton_Click(object sender, RoutedEventArgs e)
    {
        App.Player?.ExternalNext();
        Refresh();
    }

    private void MiniCloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
