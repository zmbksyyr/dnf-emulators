using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalTownResourceTests
{
    // Synthetic texts and NKPI bytes. The grammar comes from fixed fae508c
    // TownCatalog and independently read town38/map resources; these are not captures.
    private const string Town = """
        [area]
        0 `synthetic/outdoor.map`
        [permission]
        [need level]
        1
        [/permission]
        `[normal]`
        [/area]
        [area]
        1 `synthetic/seria_room.map`
        [permission]
        [need level]
        1
        [/permission]
        `[gate]` 450 234
        [/area]
        """;
    private const string Outdoor = """
        [town movable area]
        10 196 90 142 38 2
        622 196 0 0 38 1
        1363 351 88 19 38 3
        [quest condition]
        3155
        [/quest condition]
        [/town movable area]
        [virtual movable area]
        10 196 2670 142
        [/virtual movable area]
        """;
    private const string Room = """
        [import script]
        `Common/Gate_Seria.map`
        [town movable area]
        858 103 30 300 38 0 433 311 0 0 39 0 433 311 0 0 -1 -1
        [/town movable area]
        """;

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Synthetic town resources: known edges native limits and room fallback without inferred collision", Boundaries);
        yield return ("Synthetic town resource parser rejects missing ambiguous conditional and truncated definitions", InvalidDefinitions);
        yield return ("Synthetic town PVF startup bounded reads immutable cache hashes and no missing-resource fallback", ProviderStartup);
    }
    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("Actual readonly town PVF index maps and ordinary room route preparation", ActualResources);
    }
    private static LocalTownPoint Point(ushort area, ushort x, ushort y, byte direction = 5) => new(38, area, x, y, direction);

    private static Task Boundaries()
    {
        var routes = LocalTownRoutes.Parse(Town, Outdoor, Room);
        Check.Equal(2, routes.Prepare()); Check.Equal(0, routes.ResourceProbes.Length);
        Check.True(routes.IsRoom(38, 1)); Check.True(!routes.IsRoom(38, 0) && !routes.IsRoom(39, 1) && !routes.IsRoom(38, 2));
        Check.Equal(Point(1, 450, 234), routes.RoomEntryPoint);
        Check.Equal(Point(1,450,234),routes.RoomEntry(38,1));
        Check.True(routes.RoomEntry(38,0) is null && routes.RoomEntry(39,1) is null);
        Check.Equal(Point(0, 433, 311), routes.RoomExit(38, 1, 1));
        Check.True(routes.RoomExit(38, 0, 1) is null && routes.RoomExit(39, 1, 1) is null && routes.RoomExit(38, 1, 0) is null);
        foreach (ushort area in new ushort[] { 0, 1 })
        {
            Check.True(routes.AllowsPosition(38, area, 1, 0, 0));
            Check.True(routes.AllowsPosition(38, area, 1, 32767, 32767));
            Check.True(!routes.AllowsPosition(38, area, 1, 32768, 0));
            Check.True(!routes.AllowsPosition(38, area, 1, 0, 65535));
            Check.True(!routes.AllowsPosition(38, area, 0, 433, 311));
        }
        // Independently observed body-only C2S36 used room873/253, not the login gate450/234.
        Check.True(routes.AllowsTransition(Point(0, 519, 247), Point(1, 873, 253), 1));
        Check.True(routes.AllowsTransition(Point(1, 873, 253), Point(0, 433, 311), 1));
        Check.True(routes.AllowsTransition(Point(1, 0, 0), Point(0, 32767, 32767, 7), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311), Point(0, 519, 247), 1));
        Check.True(!routes.AllowsTransition(Point(1, 450, 234), Point(2, 433, 311), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311), new(39, 1, 450, 234, 5), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311, 8), Point(1, 450, 234), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311), Point(1, 450, 234, 8), 1));
        Check.True(!routes.AllowsTransition(Point(0, 65535, 311), Point(1, 450, 234), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311), Point(1, 65535, 234), 1));
        var changed = LocalTownRoutes.Parse(Town.Replace("[need level]\n1", "[need level]\n2", StringComparison.Ordinal),
            Outdoor, Room.Replace("433 311", "401 299", StringComparison.Ordinal));
        Check.True(!changed.AllowsPosition(38, 1, 1, 450, 234)); Check.True(changed.AllowsPosition(38, 1, 2, 450, 234));
        Check.Equal(Point(0, 401, 299), changed.RoomExit(38, 1, 2));
        return Task.CompletedTask;
    }

    private static Task InvalidDefinitions()
    {
        foreach (string definition in new[] { "", Town + Town, Town.Replace("[need level]", "[unknown level]", StringComparison.Ordinal),
                     Town.Replace("[need level]\n1", "[need level]\n256", StringComparison.Ordinal),
                     Town.Replace("[permission]", "[permission]\n[need quest]\n42", StringComparison.Ordinal),
                     Town.Replace("[permission]", "[permission]\n  [need quest]\n42", StringComparison.Ordinal),
                     Town.Replace("synthetic/seria_room.map", "../seria_room.map", StringComparison.Ordinal),
                     Town.Replace("`[gate]` 450 234", "`[gate]` 65535 234", StringComparison.Ordinal),
                     Town.Replace("`[gate]` 450 234", "`[normal]`", StringComparison.Ordinal) })
            Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(definition, Outdoor, Room));
        foreach (string outdoor in new[] { "", Outdoor.Replace("38 1", "38 2", StringComparison.Ordinal),
                     Outdoor.Replace("38 1", "38 1\n[quest condition]\n42\n[/quest condition]", StringComparison.Ordinal),
                     Outdoor.Replace("622 196 0 0 38 1", "622 196 0 0 38", StringComparison.Ordinal), Outdoor + Outdoor })
            Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(Town, outdoor, Room));
        foreach (string room in new[] { "", Room.Replace("-1 -1", "", StringComparison.Ordinal),
                     Room.Replace("38 0 433 311 0 0", "38 0 433 311 1 0", StringComparison.Ordinal),
                     Room.Replace("38 0 433 311 0 0", "38 0 65535 311 0 0", StringComparison.Ordinal),
                     Room.Replace("39 0 433 311 0 0", "38 0 401 299 0 0", StringComparison.Ordinal),
                     Room.Replace("-1 -1", "1 2 -1 -1", StringComparison.Ordinal), Room + Room })
            Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(Town, Outdoor, room));
        Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(new string('x', 1024 * 1024 + 1), Outdoor, Room));
        Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(Town, new string('x', 1024 * 1024 + 1), Room));
        Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(Town, Outdoor, new string('x', 1024 * 1024 + 1)));
        return Task.CompletedTask;
    }

    private static Task ProviderStartup()
    {
        string directory = Path.Combine(Program.Work, "synthetic town resources with spaces"); Directory.CreateDirectory(directory);
        var rows = new Dictionary<string, string>
        {
            ["list/town.lst"] = "38 `Town/synthetic.twn`", ["Town/synthetic.twn"] = Town,
            ["map/synthetic/outdoor.map"] = Outdoor, ["map/synthetic/seria_room.map"] = Room
        };
        string file = Path.Combine(directory, "town.pvf"); byte[] bytes = Archive(rows); File.WriteAllBytes(file, bytes);
        using (var provider = new PvfResourceProvider(file))
        {
            var routes = new LocalTownRoutes(provider); Check.Equal(2, routes.Prepare()); Check.Equal(2, routes.Prepare());
            var probes = routes.ResourceProbes; Check.Equal(4, probes.Length);
            foreach (var probe in probes)
            {
                Check.Equal(4, probe.FileCount); Check.Equal("client100_nkpi", probe.Format);
                byte[] expected = Encoding.UTF8.GetBytes(rows[probe.Path]); Check.Equal(expected.Length, probe.Bytes);
                Check.Equal(Convert.ToHexString(SHA256.HashData(expected)), probe.Sha256);
                Check.Bytes(expected, provider.Read(probe.Path, expected.Length));
            }
            provider.Dispose(); Check.True(routes.AllowsTransition(Point(0, 519, 247), Point(1, 873, 253), 1));
            Check.Equal(probes, routes.ResourceProbes); // One immutable startup snapshot, no per-command PVF reads.
        }
        Check.Bytes(bytes, File.ReadAllBytes(file)); using (var handle = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Check.Equal((long)bytes.Length, handle.Length);
        rows.Remove("map/synthetic/seria_room.map"); string missing = Path.Combine(directory, "missing map.pvf"); File.WriteAllBytes(missing, Archive(rows));
        using (var provider = new PvfResourceProvider(missing)) Check.Throws<FileNotFoundException>(() => new LocalTownRoutes(provider).Prepare());
        using (var provider = new PvfResourceProvider(Path.Combine(directory, "absent.pvf"))) Check.Throws<FileNotFoundException>(() => new LocalTownRoutes(provider).Prepare());
        using (var provider = new PvfResourceProvider(file))
        {
            provider.Probe("list/town.lst"); File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddSeconds(5));
            Check.Throws<IOException>(() => new LocalTownRoutes(provider).Prepare());
        }
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        using var effective = EffectiveConfiguration.Load(Program.Root);
        using var provider = new PvfResourceProvider(effective.PvfPath, effective.ClientProfilePath);
        var routes = new LocalTownRoutes(provider); Check.Equal(3, routes.Prepare());
        Check.Equal(new LocalTownPoint(38, 1, 450, 234, 5), routes.RoomEntryPoint);
        Check.Equal(new LocalTownPoint(38,1,450,234,5),routes.RoomEntry(38,1));
        Check.Equal(new LocalTownPoint(38, 0, 433, 311, 5), routes.RoomExit(38, 1, 1));
        Check.True(routes.AllowsTransition(Point(0, 519, 247), Point(1, 873, 253), 1));
        Check.Equal(5, routes.ResourceProbes.Length);
        Check.True(routes.AllowsTransition(Point(0, 104, 227), Point(2, 1085, 249), 1));
        Check.True(routes.AllowsTransition(Point(2, 1085, 249), Point(0, 104, 227), 1));
        Check.Equal((int?)2, routes.DungeonGate(38, 2));
        foreach (var probe in routes.ResourceProbes)
            Check.Equal(probe.Sha256, Convert.ToHexString(SHA256.HashData(provider.Read(probe.Path, 1024 * 1024))));
        File.WriteAllText(Path.Combine(Program.Work, "actual-town-resource.json"), JsonSerializer.Serialize(new
        {
            Mode = "ActualReadonlyTownResources", Build = Program.Build, routes.ResourceProbes, routes.RoomEntryPoint,
            Fallback = routes.RoomExit(38, 1, 1), ClientUI = "NOT_OBSERVED", Collision = "PENDING", ImportResolution = "PENDING"
        }, new JsonSerializerOptions { WriteIndented = true }));
        return Task.CompletedTask;
    }

    private static byte[] Archive(IReadOnlyDictionary<string, string> rows)
    {
        // Asset-free NKPI envelope, independently constructed from the existing
        // synthetic generator. No production PVF writer or private decoding profile.
        byte[] Compress(byte[] bytes)
        { using var output = new MemoryStream(); using (var stream = new ZLibStream(output, CompressionLevel.SmallestSize, true)) stream.Write(bytes); return output.ToArray(); }
        byte[] Pool(string key, uint mask, byte[] bytes)
        { byte[] encoded = Crypt(key, Compress(bytes), 0x269EC9); byte[] prefix = new byte[8]; BinaryPrimitives.WriteUInt32LittleEndian(prefix, (uint)encoded.Length ^ mask); return prefix.Concat(encoded).ToArray(); }
        string strings = string.Join('\0', rows.Keys.SelectMany(path => new[] { Path.GetFileName(path), path[..path.LastIndexOf('/')] }).Distinct(StringComparer.Ordinal)) + '\0';
        using var data = new MemoryStream(); byte[] table = new byte[rows.Count * 24]; int index = 0;
        foreach (var row in rows)
        {
            int at = index++ * 24; byte[] body = Encoding.UTF8.GetBytes(row.Value);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(at), strings.IndexOf(Path.GetFileName(row.Key) + '\0', StringComparison.Ordinal) * 2);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(at + 4), strings.IndexOf(row.Key[..row.Key.LastIndexOf('/')] + '\0', StringComparison.Ordinal) * 2);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(at + 12), (int)data.Length);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(at + 16), body.Length); data.Write(body);
        }
        byte[] chunk = Crypt("mAIn", Compress(data.ToArray()), 0x269EC3);
        byte[] names = new byte[8].Concat(Pool("stAs", 0xE7ADF7EA, Encoding.ASCII.GetBytes(strings))).Concat(Pool("stWs", 0xB8DEA7AC, [0, 0])).ToArray();
        byte[] header = new byte[48]; BinaryPrimitives.WriteUInt32LittleEndian(header, 0x69706B6E);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), rows.Count); BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), chunk.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36), 1); BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(44), names.Length);
        byte[] group = new byte[8]; BinaryPrimitives.WriteInt32LittleEndian(group, chunk.Length);
        return Crypt("iNfO", header, 0x269EC3).Concat(table).Concat(names).Concat(Crypt("Gidx", group, 0x269EC3)).Concat(chunk).ToArray();
    }
    private static byte[] Crypt(string key, byte[] raw, uint magic)
    {
        uint seed = unchecked(0x339E9711U * key[0] + 0x393U * (key[3] + 0x393U * (key[2] + 0x393U * key[1]))); byte[] result = (byte[])raw.Clone();
        for (int at = 0; at < result.Length; at += 4)
        {
            uint first = unchecked(0x343FDU * seed + magic); seed = unchecked(0x343FDU * first + magic); uint mask = (first & 0xFFFF0000U) + (seed >> 16);
            for (int offset = 0; offset < 4 && at + offset < result.Length; offset++) result[at + offset] ^= (byte)(mask >> (offset * 8));
        }
        return result;
    }
}
