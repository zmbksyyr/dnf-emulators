namespace FreshRoot;

// File + console log. Every received/sent opcode goes through LogOp.
public sealed class FileLog
{
    private readonly string _path;
    private readonly object _gate = new();

    public FileLog(string root)
    {
        var dir = System.IO.Path.Combine(root, "log");
        Directory.CreateDirectory(dir);
        _path = System.IO.Path.Combine(dir, "server.log");
    }

    public string Path => _path;

    public void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        lock (_gate)
        {
            try { File.AppendAllText(_path, line + "\n"); } catch { /* log must never crash the server */ }
        }
        Console.WriteLine(line);
    }

    public void LogOp(string direction, string where, ushort opcode, int bodyLen, string detail = "")
    {
        Write($"op {direction} {where} opcode={opcode} body={bodyLen} {detail}".TrimEnd());
    }
}
