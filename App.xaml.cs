using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace CoboltStreamWinUI;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    public const string AppId = "BMYP389.CoboltStreamWinUI";

    private static readonly Queue<string> PendingCommands = new();
    private static Mutex? _instanceMutex;
    private static bool _playerReady;

    public static Window? MainAppWindow { get; private set; }
    public static MainPage? Player { get; set; }
    public static MiniPlayerWindow? MiniWindow { get; set; }
    public static DispatcherQueue? UiQueue { get; private set; }
    public static bool Exiting { get; private set; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SetCurrentProcessExplicitAppUserModelID(string appId);

    /// <summary>
    /// Initializes the singleton application object.  This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        SetCurrentProcessExplicitAppUserModelID(AppId);
        string? command = AppPipe.ParseCommand(Environment.GetCommandLineArgs());

        _instanceMutex = new Mutex(true, "CoboltStreamWinUI.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            AppPipe.Send(command ?? "show");
            Environment.Exit(0);
            return;
        }

        MainAppWindow = new MainWindow();
        UiQueue = MainAppWindow.DispatcherQueue;
        MainAppWindow.Activate();

        if (command != null) PendingCommands.Enqueue(command);
        AppPipe.StartServer(cmd => UiQueue?.TryEnqueue(() => RunOrQueue(cmd)));
    }

    private static void RunOrQueue(string command)
    {
        if (_playerReady && Player != null) Player.HandleExternalCommand(command);
        else PendingCommands.Enqueue(command);
    }

    // Called by the player after the catalog loads, so queued jump list commands can run.
    public static void MarkPlayerReady()
    {
        _playerReady = true;
        while (PendingCommands.Count > 0)
        {
            string command = PendingCommands.Dequeue();
            Player?.HandleExternalCommand(command);
        }
    }

    public static void ShowMainWindow()
    {
        if (MainAppWindow is MainWindow window) window.ShowFromTray();
    }

    public static void ExitApplication()
    {
        Exiting = true;
        if (MiniWindow != null)
        {
            try { MiniWindow.Close(); } catch { }
            MiniWindow = null;
        }
        try { MainAppWindow?.Close(); } catch { }
        try { Current.Exit(); } catch { }
    }
}
