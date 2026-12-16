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

        // Start at a comfortable music-app size, centered on the screen.
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        const int width = 1400;
        const int height = 900;
        int x = area.WorkArea.X + Math.Max(0, (area.WorkArea.Width - width) / 2);
        int y = area.WorkArea.Y + Math.Max(0, (area.WorkArea.Height - height) / 2);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));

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
