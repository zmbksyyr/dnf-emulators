using System.Buffers.Binary;
using System.IO;
using System.Windows.Media.Imaging;

partial class Glass
{
    // The manager needs only this read-only cache, not a client or a running editor.
    // Load the compact search table once. Decode only the requested thumbnails.
    sealed class IconStore : IDisposable
    {
        readonly byte[] table;
        readonly FileStream file;
        readonly long dataEnd;
        readonly Dictionary<long,BitmapSource> recent = new();
        internal static readonly Lazy<IconStore> Instance = new(() =>
        {
            try { return new IconStore(System.IO.Path.Combine(AppContext.BaseDirectory,"item-icons.bin")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            { return null; }
        });

        IconStore(string path)
        {
            file = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete);
            try
            {
                using var reader = new BinaryReader(file, System.Text.Encoding.UTF8, true);
                int magic = reader.ReadInt32(), count = reader.ReadInt32();
                dataEnd = reader.ReadInt64();
                if (magic != IconFile.Magic || count is <=0 or >2000000 ||
                    dataEnd < IconFile.Header || dataEnd != file.Length - (long)count * IconFile.Entry)
                    throw new IOException("无效的物品图标索引");
                file.Position = dataEnd;
                table = new byte[count * IconFile.Entry];
                file.ReadExactly(table);
            }
            catch { file.Dispose(); throw; }
        }

        public void Dispose() => file.Dispose();

        internal BitmapSource Get(long key)
        {
            int low = 0, high = table.Length / IconFile.Entry - 1;
            while (low <= high)
            {
                int i = (low+high)/2;
                var row = table.AsSpan(i*IconFile.Entry, IconFile.Entry);
                long k = BinaryPrimitives.ReadInt64LittleEndian(row);
                if (key > k) { low = i + 1; continue; }
                if (key < k) { high = i - 1; continue; }
                long offset = BinaryPrimitives.ReadInt64LittleEndian(row[8..]);
                int size = BinaryPrimitives.ReadInt32LittleEndian(row[16..]);
                if (size is <24 or >IconFile.MaxBytes || offset < IconFile.Header || offset > dataEnd-size)
                    return null;
                lock (recent)
                {
                    if (recent.TryGetValue(offset,out var cached)) return cached;
                    try
                    {
                        file.Position = offset;
                        var buffer = new byte[size];
                        file.ReadExactly(buffer);
                        if (!buffer.AsSpan(1,3).SequenceEqual("PNG"u8) ||
                            BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(16)) is 0 or >1024 ||
                            BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(20)) is 0 or >1024) return null;
                        using var data = new MemoryStream(buffer, false);
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = data;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        if (recent.Count >= 512) recent.Clear();
                        return recent[offset] = bitmap;
                    }
                    catch (Exception e) when (e is IOException or NotSupportedException or FormatException
                        or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                    { return null; }
                }
            }
            return null;
        }
    }
}
