#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DNF115CN.Game.Protocol;

public sealed record ModRobot(string Key, string Name, byte Job, byte Growth, byte Level, byte Awakening,
    uint Town, uint Area, ushort X, ushort Y);
public sealed record ModReply(bool? Accepted, ModAction[] Commands);
public sealed record ModAction(string Kind, string? Text = null, int Target = 0, int Distance = 60);

// Private stdio channel, no listening port. Only the local single-player composition
// installs this bridge. Packages supply data and Lua, never an executable path.
public sealed class ModBridge : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object gate = new();
    private readonly Process child;
    private bool closed;
    public IReadOnlyList<ModRobot> Robots { get; private set; } = Array.Empty<ModRobot>();
    private sealed record Registration(ModRobot[] Robots, int Rejected);

    private ModBridge(Process process) => child = process;

    public static ModBridge? TryStart()
    {
        string? plan = Environment.GetEnvironmentVariable("DNF115CN_SCRIPT_MODS");
        if (string.IsNullOrWhiteSpace(plan)) return null;
        ModBridge? bridge = null;
        try
        {
            string root = Path.Combine(AppContext.BaseDirectory, "ModRuntime");
            string worker = Path.Combine(root, "worker.py");
            if (!Path.IsPathFullyQualified(plan) || !File.Exists(plan) ||
                !File.Exists(worker) || !File.Exists(Path.Combine(root, "runtime.json")))
                throw new FileNotFoundException();
            var utf8 = new UTF8Encoding(false);
            var psi = new ProcessStartInfo(Path.Combine(root, "python", "python.exe"))
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                StandardInputEncoding = utf8, StandardOutputEncoding = utf8,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "-I", "-S", "-B", "-u", "-X", "utf8", worker, plan }
            };
            psi.Environment.Clear();
            psi.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            bridge = new ModBridge(Process.Start(psi) ?? throw new InvalidOperationException());
            bridge.child.BeginErrorReadLine();
            var registration = bridge.Receive<Registration>(10000);
            if (registration.Robots.Length > 32) throw new InvalidDataException();
            Console.WriteLine($"[MOD] loaded={registration.Robots.Length} skipped={registration.Rejected}");
            if (registration.Robots.Length == 0)
            {
                bridge.Dispose();
                return null;
            }
            bridge.Robots = registration.Robots;
            return bridge;
        }
        catch (Exception ex)
        {
            bridge?.Dispose();
            Console.WriteLine($"[MOD] worker unavailable: {ex.GetType().Name}");
            return null;
        }
    }

    private T Receive<T>(int timeout) where T : class
    {
        using var cancel = new CancellationTokenSource(timeout);
        var line = child.StandardOutput.ReadLineAsync(cancel.Token).AsTask()
            .WaitAsync(cancel.Token).GetAwaiter().GetResult();
        if (line == null || line.Length > 131072) throw new InvalidDataException();
        return JsonSerializer.Deserialize<T>(line, Json) ?? throw new InvalidDataException();
    }

    public ModReply Call(string robotKey, string callback, object context)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            ModReply reply;
            try
            {
                var request = JsonSerializer.Serialize(new { key = robotKey, callback, context }, Json);
                child.StandardInput.WriteLineAsync(request).WaitAsync(TimeSpan.FromMilliseconds(300)).GetAwaiter().GetResult();
                reply = Receive<ModReply>(350);
            }
            catch
            {
                // Never let a late reply from a timed-out worker reach a different actor.
                Dispose();
                throw;
            }
            // A callback failure only quarantines that one actor.
            if (reply.Commands is null || reply.Commands.Length > 72) throw new InvalidDataException();
            return reply;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            try { if (!child.HasExited) child.Kill(); }
            catch (InvalidOperationException) { }
            finally { child.Dispose(); }
        }
    }
}
