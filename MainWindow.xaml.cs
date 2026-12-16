using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace CoboltStreamWinUI;

public sealed partial class MainWindow : Window
{
    private TrayIcon? _tray;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");

        // Use the saved size and place when they fit a screen; else start at a comfortable size.
        if (!ApplySavedSizeAndPlace())
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            const int width = 1400;
            const int height = 900;
            int x = area.WorkArea.X + Math.Max(0, (area.WorkArea.Width - width) / 2);
            int y = area.WorkArea.Y + Math.Max(0, (area.WorkArea.Height - height) / 2);
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }

        RootFrame.Navigate(typeof(MainPage));

        _tray = new TrayIcon(
            () => ShowFromTray(),
            () => App.Player?.ExternalTogglePlayPause(),
            () => App.Player?.ExternalNext(),
            () => App.Player?.ExternalPrevious(),
            () => App.ExitApplication());

        // Closing the window hides it to the tray so music keeps playing.
        AppWindow.Closing += (_, args) =>
        {
            if (App.Exiting) return;
            args.Cancel = true;
            AppWindow.Hide();
        };
        Closed += (_, _) =>
        {
            _tray?.Dispose();
            _tray = null;
        };
    }

    private bool ApplySavedSizeAndPlace()
    {
        var saved = AppStorage.ReadSession();
        if (saved == null || saved.WindowWidth < 700 || saved.WindowHeight < 500) return false;
        try
        {
            var area = DisplayArea.GetFromPoint(
                new PointInt32(saved.WindowX + saved.WindowWidth / 2, saved.WindowY + saved.WindowHeight / 2),
                DisplayAreaFallback.Nearest);
            int width = Math.Min(saved.WindowWidth, area.WorkArea.Width);
            int height = Math.Min(saved.WindowHeight, area.WorkArea.Height);
            int x = Math.Clamp(saved.WindowX, area.WorkArea.X, area.WorkArea.X + area.WorkArea.Width - width);
            int y = Math.Clamp(saved.WindowY, area.WorkArea.Y, area.WorkArea.Y + area.WorkArea.Height - height);
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void ShowFromTray()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter presenter
            && presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }
        Activate();
    }
}
