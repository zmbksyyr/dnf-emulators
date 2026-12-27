using System.Diagnostics;
using System.Text;
using System.Text.Json;

// Keep one independent, read-only AradForge instance. Never attach to the
// editor's current document, run file edits or substitute a different frame.
sealed class Forge : IDisposable
{
    readonly Process process;
    int serial;
    public Forge(string exe, string pvf)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "mcp", "--pvf", pvf, "--image-packs",
            Path.Combine(Path.GetDirectoryName(pvf)!, "ImagePacks2"), "--enc", "CN", "--quiet" })
            psi.ArgumentList.Add(arg);
        process = Process.Start(psi) ?? throw new IOException("无法启动 AradForge。");
        try
        {
            using var response = Call("initialize", new { protocolVersion="2025-03-26", capabilities=new {},
                clientInfo=new { name="ServerManager", version="1" } });
            if (!response.RootElement.TryGetProperty("result", out _)) throw new IOException("AradForge 初始化失败。");
            process.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        }
        catch { Dispose(); throw; }
    }

    JsonDocument Call(string method, object args)
    {
        var req = new { jsonrpc="2.0", id=++serial, method, @params=args };
        process.StandardInput.WriteLine(JsonSerializer.Serialize(req));
        process.StandardInput.Flush();
        while (true)
        {
            string line = process.StandardOutput.ReadLine() ?? throw new IOException("AradForge 意外退出。");
            var reply = JsonDocument.Parse(line);
            if (reply.RootElement.TryGetProperty("id", out var id) && id.TryGetInt32(out int n) && n == serial)
                return reply;
            reply.Dispose();
        }
    }

    public byte[]? Render(Sprite image)
    {
        using var response = Call("tools/call", new { name="pvf_inspect_media",
            arguments=new { img_path=image.Path, frame_index=image.Frame, strict_frame=true, render_png=true } });
        if (!response.RootElement.TryGetProperty("result",out var result) ||
            result.TryGetProperty("isError", out var error) && error.GetBoolean()) return null;
        foreach (var block in result.GetProperty("content").EnumerateArray())
        {
            if (block.GetProperty("type").GetString() != "image") continue;
            var png = block.GetProperty("data").GetBytesFromBase64();
            if (png.Length is > 24 and <= IconFile.MaxBytes && png.AsSpan(1,3).SequenceEqual("PNG"u8))
                return png;
        }
        return null;
    }

    public void Dispose()
    {
        try { process.StandardInput.Close(); } catch (IOException) { }
        if (!process.WaitForExit(4000)) process.Kill(true);
        process.Dispose();
    }
}
