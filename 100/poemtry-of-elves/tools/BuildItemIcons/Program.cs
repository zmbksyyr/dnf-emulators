using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
try
{
    var root = new DirectoryInfo(AppContext.BaseDirectory);
    while (root != null && !File.Exists(Path.Combine(root.FullName, "ServerManager", "Desktop", "Glass.csproj")))
        root = root.Parent;
    if (root == null) throw new IOException("找不到服务端根目录。");
    string At(string file) => Path.GetFullPath(file,root.FullName);
    string items = At("GmWeb/bin/Release/net10.0/items.json");
    using var info = JsonDocument.Parse(File.ReadAllBytes(items));
    string pvf = args.Length > 0 ? Path.GetFullPath(args[0]) : info.RootElement.GetProperty("pvfPath").GetString() ?? "";
    if (args.Length == 0 && !File.Exists(pvf)) pvf = At("../DNF_SEASON4_OB_V34.1.6.0/Script.pvf");
    string forge = args.Length > 1 ? Path.GetFullPath(args[1]) : At("../arad-forge-windows-x64/arad-forge.exe");
    string dest = args.Length > 2 ? Path.GetFullPath(args[2]) : At("ServerManager/WindowsApp/item-icons.bin");
    if (!Path.GetFileName(dest).Equals("item-icons.bin",StringComparison.OrdinalIgnoreCase))
        throw new ArgumentException("输出文件名应为 item-icons.bin。");
    if (!File.Exists(forge) || !File.Exists(pvf) || !Directory.Exists(Path.Combine(Path.GetDirectoryName(pvf)!,"ImagePacks2")))
        throw new IOException("请确认 Script.pvf、ImagePacks2 目录和 arad-forge.exe 都在本机。");
    var original = (File.GetLastWriteTimeUtc(pvf), File.GetLastWriteTimeUtc(items));
    var sprites = Catalog.Read(pvf, items);
    if (sprites.Count == 0) throw new InvalidDataException("PVF 内没有匹配图标。");
    string temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
    try
    {
        var index = new List<(long key,long offset,int length)>();
        var hashes = new Dictionary<string,(long offset,int length)>();
        int n = 0, missing = 0;
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new BinaryWriter(file))
        using (var editor = new Forge(forge, pvf))
        {
            file.Position = IconFile.Header;
            foreach (var (sprite,keys) in sprites.OrderBy(k => k.Key.Path,StringComparer.Ordinal).ThenBy(k => k.Key.Frame))
            {
                var png = editor.Render(sprite);
                if (png == null)
                {
                    if (++missing <= 10) Console.WriteLine($"Missing: {sprite.Path} #{sprite.Frame}");
                }
                else
                {
                    string hash = Convert.ToHexString(SHA256.HashData(png));
                    if (!hashes.TryGetValue(hash, out var segment))
                    {
                        hashes[hash] = segment = (file.Position,png.Length);
                        writer.Write(png);
                    }
                    foreach (long k in keys) index.Add((k,segment.offset,segment.length));
                }
                if (++n % 5000 == 0) Console.WriteLine($"已处理 {n:N0} / {sprites.Count:N0} 帧，缺失 {missing:N0}");
            }
            if (index.Count == 0 || index.Count < sprites.Sum(k=>k.Value.Count) * 0.9)
                throw new IOException("图标资源缺失过多，未替换当前缓存。请检查 ImagePacks2。");
            long table = file.Position;
            index.Sort((a,b)=>a.key.CompareTo(b.key));
            foreach (var row in index)
            {
                writer.Write(row.key); writer.Write(row.offset); writer.Write(row.length);
            }
            file.Position = 0;
            writer.Write(IconFile.Magic); writer.Write(index.Count); writer.Write(table);
            writer.Flush(); file.Flush(true);
            Console.WriteLine($"有效条目 {index.Count:N0}，独立图标 {hashes.Count:N0}，未解析帧 {missing:N0}，文件 {file.Length:N0} 字节。");
        }
        if (original != (File.GetLastWriteTimeUtc(pvf), File.GetLastWriteTimeUtc(items)))
            throw new IOException("生成期间物品数据已改变，请重试。");
        File.Move(temp, dest, true);
        Console.WriteLine("完成 " + dest);
    }
    finally { File.Delete(temp); }
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine("生成失败 " + e.GetBaseException().Message);
    return 1;
}
