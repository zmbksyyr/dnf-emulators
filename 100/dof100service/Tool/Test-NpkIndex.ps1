[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../Console/src/Shared/Launcher/NpkIndexCache.cs')).Path
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$name = 'S9A1-NpkIndex-' + [Guid]::NewGuid().ToString('N')
$work = Join-Path $temp $name
$project = Join-Path $work 'TestNpkIndex.csproj'
$utf8 = [Text.UTF8Encoding]::new($false)

[void][IO.Directory]::CreateDirectory($work)
try {
    $xml = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$([Security.SecurityElement]::Escape($source))" Link="NpkIndexCache.cs" />
  </ItemGroup>
</Project>
"@
    [IO.File]::WriteAllText($project, $xml, $utf8)
    $program = @'
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

string client = Path.Combine(AppContext.BaseDirectory, "synthetic client");
string packs = Directory.CreateDirectory(Path.Combine(client, "ImagePacks2")).FullName;
string first = Path.Combine(packs, "sprite.NPK");
string second = Path.Combine(packs, "sprite_extra.npk");
string index = Path.Combine(packs, "NpkIndex.etc");
string sounds = Path.Combine(client, "SoundPacks");
string sound = Path.Combine(sounds, "sounds_ui.npk");
string soundIndex = Path.Combine(sounds, "NpkIndex.etc");
Action<string> log = Console.WriteLine;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static void WritePack(string file, string resource)
{
    byte[] header = new byte[20 + 264];
    "NeoplePack_Bill\0"u8.CopyTo(header);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 1);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), header.Length + 32);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), 4);
    Span<byte> name = header.AsSpan(28, 256);
    Encoding.ASCII.GetBytes(resource, name);
    var mask = Encoding.ASCII.GetBytes("puchikon@neople dungeon and fighter " + string.Concat(Enumerable.Repeat("DNF", 80)));
    for (int i = 0; i < name.Length; i++) name[i] ^= mask[i];
    using var stream = File.Create(file);
    stream.Write(header);
    stream.Write(SHA256.HashData(header.AsSpan(0, header.Length / 17 * 17)));
    stream.Write("demo"u8);
}

byte[] Prepare(string step)
{
    Check(NpkIndexCache.Prepare(client, log), step + " failed");
    return File.ReadAllBytes(index);
}

// 独立按 37.9.13 的读取顺序验证。
static void CheckContents(byte[] bytes, string folder, params (string File, string Resource)[] expected)
{
    Check(bytes.Length > 8 && BinaryPrimitives.ReadInt32LittleEndian(bytes) > 0 &&
          BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)) == bytes.Length - 8,
          folder + " invalid index header");
    byte[] packed = bytes[8..];
    for (int i = 0; i < packed.Length; i++)
        packed[i] = unchecked((byte)(((packed[i] ^ 0xaa) - 7 * i) ^ 0xaa));
    using var zlib = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);
    using var raw = new MemoryStream();
    zlib.CopyTo(raw);
    Check(raw.Length == BinaryPrimitives.ReadInt32LittleEndian(bytes), "raw length mismatch");
    raw.Position = 0;
    using var reader = new BinaryReader(raw, Encoding.ASCII);
    string ReadName() => Encoding.ASCII.GetString(reader.ReadBytes(reader.ReadInt32()));
    foreach (var item in expected)
    {
        Check(reader.ReadInt32() == 1 && ReadName() == folder + "/" + item.File, folder + " invalid pack name or order");
        Check(ReadName() == item.Resource, folder + " invalid resource name");
        Check(reader.ReadUInt32() == 316 && reader.ReadUInt32() == 4, folder + " invalid offset or size");
    }
    Check(raw.Position == raw.Length, "unexpected trailing data");
}

WritePack(first, "sprite/ui/a.img");
byte[] original = Prepare("image-only client");
CheckContents(original, "ImagePacks2", ("sprite.NPK", "sprite/ui/a.img"));
Directory.CreateDirectory(sounds);
WritePack(sound, "sounds/ui/a.ogg");
Check(Prepare("add SoundPacks").SequenceEqual(original), "adding SoundPacks changed the image index");
byte[] originalSound = File.ReadAllBytes(soundIndex);
CheckContents(originalSound, "SoundPacks", ("sounds_ui.npk", "sounds/ui/a.ogg"));
// A cache hit must work even when the index cannot be replaced.
using (File.OpenRead(index))
using (File.OpenRead(soundIndex))
    Check(Prepare("hit").SequenceEqual(original), "hit changed the index");

// Updating one folder must not attempt to replace the other folder's index.
WritePack(second, "sprite/ui/b.img");
byte[] added;
using (File.OpenRead(soundIndex))
    added = Prepare("add");
Check(File.ReadAllBytes(soundIndex).SequenceEqual(originalSound), "image update changed the sound index");
Check(!added.SequenceEqual(original), "added pack was ignored");
CheckContents(added, "ImagePacks2", ("sprite.NPK", "sprite/ui/a.img"), ("sprite_extra.npk", "sprite/ui/b.img"));
DateTime soundTime = File.GetLastWriteTimeUtc(sound);
WritePack(sound, "sounds/ui/b.ogg");
File.SetLastWriteTimeUtc(sound, soundTime.AddSeconds(10));
using (File.OpenRead(index))
    Check(Prepare("replace sound").SequenceEqual(added), "sound update changed the image index");
CheckContents(File.ReadAllBytes(soundIndex), "SoundPacks", ("sounds_ui.npk", "sounds/ui/b.ogg"));
DateTime oldTime = File.GetLastWriteTimeUtc(second);
WritePack(second, "sprite/ui/c.img");
File.SetLastWriteTimeUtc(second, oldTime.AddSeconds(10));
byte[] replaced = Prepare("replace");
Check(!replaced.SequenceEqual(added), "same-size replacement was ignored");
WritePack(second, "sprite/ui/d.img");
File.SetLastWriteTimeUtc(second, oldTime.AddSeconds(10));
Check(NpkIndexCache.Prepare(client, log, force: true), "explicit rebuild failed");
CheckContents(File.ReadAllBytes(index), "ImagePacks2", ("sprite.NPK", "sprite/ui/a.img"), ("sprite_extra.npk", "sprite/ui/d.img"));
File.Delete(second);
Check(!Prepare("delete").SequenceEqual(replaced), "deleted pack remains indexed");

WritePack(second, "sprite/ui/a.img");
CheckContents(Prepare("duplicate"), "ImagePacks2", ("sprite.NPK", "sprite/ui/a.img"), ("sprite_extra.npk", "sprite/ui/a.img"));
using (var f = File.OpenWrite(second)) { f.Position = 284; f.Write(new byte[32]); }
File.SetLastWriteTimeUtc(second, oldTime.AddSeconds(20));
Check(!NpkIndexCache.Prepare(client, log) && !File.Exists(index), "invalid header digest was accepted");
File.Delete(second);
Prepare("restore");
File.WriteAllBytes(second, new byte[] { 1, 2, 3 });
Check(!NpkIndexCache.Prepare(client, log), "broken pack was accepted");
Check(!File.Exists(index), "stale owned index remained after failure");
File.Delete(second);
Prepare("recover");
string off = Path.Combine(packs, "NpkIndex.s9a1.off");
File.WriteAllText(off, "");
// Even if the first folder is disabled, the other cache must still be updated.
WritePack(sound, "sounds/ui/c.ogg");
File.SetLastWriteTimeUtc(sound, soundTime.AddSeconds(20));
Check(!NpkIndexCache.Prepare(client, log), "reported a disabled image cache as ready");
Check(!File.Exists(index) && !File.Exists(index + ".s9a1"), "disabled image cache still active");
CheckContents(File.ReadAllBytes(soundIndex), "SoundPacks", ("sounds_ui.npk", "sounds/ui/c.ogg"));
File.Delete(off);
string soundOff = Path.Combine(sounds, "NpkIndex.s9a1.off");
File.WriteAllText(soundOff, "");
Check(!NpkIndexCache.Prepare(client, log), "reported a disabled sound cache as ready");
Check(!File.Exists(soundIndex) && !File.Exists(soundIndex + ".s9a1"), "disabled sound cache still active");
CheckContents(File.ReadAllBytes(index), "ImagePacks2", ("sprite.NPK", "sprite/ui/a.img"));
File.Delete(soundOff);
Prepare("enable both");
CheckContents(File.ReadAllBytes(soundIndex), "SoundPacks", ("sounds_ui.npk", "sounds/ui/c.ogg"));
Check(NpkIndexCache.Clear(client, log), "clear failed");
foreach (string path in new[] { index, soundIndex })
    Check(!File.Exists(path) && !File.Exists(path + ".s9a1"), "clear left an owned index or stamp: " + path);
Check(NpkIndexCache.Clear(client, log), "clear should succeed when already absent");

// A valid-looking index without ownership information must also be preserved.
File.WriteAllBytes(index, original);
Check(!NpkIndexCache.Prepare(client, log, force: true), "claimed an external index");
CheckContents(File.ReadAllBytes(soundIndex), "SoundPacks", ("sounds_ui.npk", "sounds/ui/c.ogg"));
Check(!NpkIndexCache.Clear(client, log), "clear did not refuse an external index");
Check(File.ReadAllBytes(index).SequenceEqual(original), "external index changed");
Check(!File.Exists(soundIndex) && !File.Exists(soundIndex + ".s9a1"), "external image index blocked sound cleanup");
Console.WriteLine("PASS ImagePacks2 and SoundPacks index creation, reuse, independent updates, fallback, recovery and ownership");
'@
    [IO.File]::WriteAllText((Join-Path $work 'Program.cs'), $program, $utf8)
    dotnet run --project $project --configuration Release
    if ($LASTEXITCODE -ne 0) { throw "NpkIndex tests failed (exit $LASTEXITCODE)" }
} finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ($resolved -eq [IO.Path]::GetFullPath((Join-Path $temp $name))) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
