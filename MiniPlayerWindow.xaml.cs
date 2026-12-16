using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;

namespace CoboltStreamWinUI;

// Small always-on-top window with the cover, title, transport buttons and a seek bar.
public sealed partial class MiniPlayerWindow : Window
{
    private const int DefaultWidth = 400;
    private const int DefaultHeight = 156;
    private bool _seekSuppress;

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

        var (x, y) = GetStartPosition();
        AppWindow.MoveAndResize(new RectInt32(x, y, DefaultWidth, DefaultHeight));
        AppWindow.Changed += (_, args) =>
        {
            if (!args.DidPositionChange) return;
            var pos = AppWindow.Position;
            App.Player?.OnMiniMoved(pos.X, pos.Y);
        };

        Closed += (_, _) =>
        {
            if (App.MiniWindow == this) App.MiniWindow = null;
            App.Player?.OnMiniClosed();
        };
        Refresh();
        RefreshProgress();
    }

    private (int X, int Y) GetStartPosition()
    {
        var page = App.Player;
        int x, y;
        var saved = page?.MiniSavedPosition;
        if (saved != null)
        {
            x = saved.Value.X;
            y = saved.Value.Y;
        }
        else
        {
            var primary = DisplayArea.Primary;
            x = primary.WorkArea.X + Math.Max(16, primary.WorkArea.Width - DefaultWidth - 16);
            y = primary.WorkArea.Y + Math.Max(16, primary.WorkArea.Height - DefaultHeight - 16);
        }

        // Keep the window inside the nearest screen, so a removed monitor cannot hide it.
        var area = DisplayArea.GetFromPoint(
            new PointInt32(x + DefaultWidth / 2, y + DefaultHeight / 2), DisplayAreaFallback.Nearest);
        int maxX = area.WorkArea.X + Math.Max(0, area.WorkArea.Width - DefaultWidth);
        int maxY = area.WorkArea.Y + Math.Max(0, area.WorkArea.Height - DefaultHeight);
        x = Math.Clamp(x, area.WorkArea.X, maxX);
        y = Math.Clamp(y, area.WorkArea.Y, maxY);
        return (x, y);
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

    public void RefreshProgress()
    {
        var page = App.Player;
        if (page == null) return;
        double duration = page.MiniDurationSeconds;
        double position = page.MiniPositionSeconds;
        bool hasTrack = page.MiniHasTrack;
        double max = duration > 0 ? duration : 1;
        _seekSuppress = true;
        try
        {
            MiniSeekSlider.IsEnabled = hasTrack && duration > 0;
            MiniSeekSlider.Maximum = max;
            MiniSeekSlider.Value = Math.Clamp(position, 0, max);
        }
        finally
        {
            _seekSuppress = false;
        }
        MiniTimeText.Text = FormatTime(hasTrack ? (int)position : 0);
        MiniDurationText.Text = FormatTime(hasTrack ? (int)duration : 0);
    }

    private static string FormatTime(int seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)span.TotalMinutes}:{span.Seconds:00}";
    }

    private void MiniSeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_seekSuppress) return;
        App.Player?.ExternalSeekTo(e.NewValue);
        RefreshProgress();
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
