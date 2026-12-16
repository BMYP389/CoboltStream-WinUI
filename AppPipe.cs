using System.IO.Pipes;

namespace CoboltStreamWinUI;

// Small command channel so jump list items and a second launch can talk to the running app.
internal static class AppPipe
{
    private const string PipeName = "CoboltStreamWinUI.Cmd";

    // Reads "--jump playpause", "--jump next", "--jump prev" or "--jump playlist <id>".
    public static string? ParseCommand(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (!string.Equals(args[i], "--jump", StringComparison.OrdinalIgnoreCase)) continue;
            string cmd = args[i + 1].ToLowerInvariant();
            if (cmd is "playpause" or "next" or "prev") return cmd;
            if (cmd == "playlist" && i + 2 < args.Length && args[i + 2].Length > 0)
                return "playlist:" + args[i + 2];
        }
        return null;
    }

    public static void StartServer(Action<string> onCommand)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server);
                    string? line = reader.ReadLine();
                    if (!string.IsNullOrWhiteSpace(line)) onCommand(line.Trim());
                }
                catch
                {
                    Thread.Sleep(200);
                }
            }
        })
        {
            IsBackground = true,
            Name = "CoboltStream Command Pipe",
        };
        thread.Start();
    }

    public static bool Send(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(1500);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(command);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
