using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace CoboltStreamWinUI;

public sealed partial class MainWindow : Window
{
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
    }
}
