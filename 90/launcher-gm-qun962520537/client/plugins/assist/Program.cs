using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Ink90.Assist;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        // The launcher consumes only numeric milestones and the final result.
        // No ticket, address, file name or exception message goes to diagnostics.
        try { return Run(); }
        catch (Exception e) { return e.HResult < 0 ? e.HResult : 6; }
    }

    private static int Run()
    {
        ReportStarted(16);
        LoginContext context;
        try
        {
            if (!Console.IsInputRedirected) return 2;
            context = Task.Run(ReadSession).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        catch (TimeoutException) { return 5; }
        catch (Exception e) when (e is IOException or JsonException or FormatException
                                  or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            return 2;
        }
        ReportStarted(17);
        using Process? game = FindGame(context.GamePid, out var findResult);
        if (game == null) return findResult;
        ReportStarted(18);
        Mutex single;
        bool first;
        try { single = new Mutex(true, @"Local\Ink90.Assist." + game.Id, out first); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { return 7; }
        using (single) {
            if (!first) { ReportStarted(2); return 0; }
            ReportStarted(19);
            ApplicationConfiguration.Initialize();
            ReportStarted(20);
            using var api = new AssistApi(context);
            ReportStarted(21);
            using var session = new AssistWindow(api, game, ReportStarted);
            ReportStarted(22);
            Application.Run(session);
            return session.ExitCode;
        }
    }

    private static void ReportStarted(byte result)
    {
        if (Environment.GetEnvironmentVariable("MO90_ASSIST_READY_PIPE") != "1" || !Console.IsOutputRedirected) return;
        try {
            using var pipe = Console.OpenStandardOutput();
            pipe.WriteByte(result);
            pipe.Flush();
        }
        catch (IOException) { } // The launcher may already have closed.
    }

    private static LoginContext ReadSession()
    {
        using var pipe = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true), true);
        var line = new StringBuilder();
        while (line.Length <= 8192)
        {
            int ch = pipe.Read();
            if (ch < 0 || ch == '\n') return LoginContext.Parse(line.ToString().TrimEnd('\r'));
            line.Append((char)ch);
        }
        throw new InvalidDataException();
    }

    private static Process? FindGame(int? pid, out int result)
    {
        result = 3;
        if (!pid.HasValue) return null;
        Process? candidate = null;
        try {
            candidate = Process.GetProcessById(pid.Value);
            if (!candidate.HasExited && candidate.ProcessName.Equals("DNF", StringComparison.OrdinalIgnoreCase)) return candidate;
        }
        catch (ArgumentException) { }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { result = 4; }
        candidate?.Dispose();
        return null;
    }
}
