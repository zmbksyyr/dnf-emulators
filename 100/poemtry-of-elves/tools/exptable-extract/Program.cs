// exptable-extract: read the REAL level-up experience curve from the
// user's own Script.pvf and emit it as a C# table ready to paste into
// DnfServer.Game/Characters/Leveling.cs, replacing the n*100 placeholder.
//
// WHY THIS EXISTS
//   Leveling.cs currently uses ExpForLevel(n) = n*100. That curve is
//   WRONG: main quest 3150 alone awards 84656 exp (Quest.cs:117), and
//   under n*100 a single Lv.13 turn-in jumps ~28 levels (Lv.13 -> ~41).
//   The real curve must come from the PVF, not from any other server
//   source: the rewrite rules forbid lifting data out of the 37.8
//   decompiled tree (only the main quest line and skills may reference
//   it), so the PVF on the user's own PC is the one legitimate source.
//
// PVF SOURCE
//   character/exptable.tbl -- one threshold per level (exp needed to go
//   from level n to n+1), 100 rows for Lv.1..100. Record format, as
//   documented by S9A1's PvfArchive.DecodeExperienceThresholds:
//   5-byte records; type byte 0 = i32 LE threshold; type byte 9 = a
//   high/low u32 pair (10 bytes total, value = (hi << 32) | lo) for
//   thresholds above 2^31. If the entry ever decodes as plain text
//   instead, whitespace-separated integers are accepted as fallback.
//   Either way the result is validated here: >= 100 rows, all >= 0,
//   non-decreasing. No validation, no output.
//
// SANITY CHECK (printed with every run)
//   Starting exactly at Lv.13 (total exp = sum of thresholds 1..12),
//   hand in quest 3150 (+84656 exp): the resulting level must be 13
//   or 14. Under the n*100 placeholder it is ~41 -- that is the bug
//   this tool exists to kill. If the extracted table still jumps more
//   than one level, the table and the quest rewards disagree and the
//   run prints a WARNING instead of silently emitting the table.
//
// USAGE (on the PC that holds Script.pvf + the original DNF.exe):
//   dotnet run -c Release -- <Script.pvf> <DNF.exe> [output.txt]
//   dotnet run -c Release -- --selftest     (no PVF needed; checks the
//                                            decoder + validation on
//                                            synthetic bytes, exit 0 = pass)

using System.Buffers.Binary;
using DfoPvf;

const string ExptablePath = "character/exptable.tbl";
const int MaxLevel = 100;
const long Quest3150Exp = 84656;

if (args.Length == 1 && args[0] == "--selftest")
    return SelfTest() ? 0 : 1;

if (args.Length < 2)
{
    Console.WriteLine("usage: exptable-extract <Script.pvf> <DNF.exe> [output.txt]");
    Console.WriteLine("       exptable-extract --selftest");
    return 2;
}

string pvfPath = args[0];
string exePath = args[1];
string outPath = args.Length >= 3 ? args[2] : "exptable.txt";

if (!File.Exists(pvfPath)) { Console.WriteLine($"ERROR: PVF not found: {pvfPath}"); return 1; }
if (!File.Exists(exePath)) { Console.WriteLine($"ERROR: DNF.exe not found: {exePath}"); return 1; }

long[] thresholds;
try
{
    using PvfArchive archive = PvfArchive.Open(pvfPath, PvfArchiveProfile.Dfo20210930, exePath);
    int idx = archive.FindFileIndex(ExptablePath);
    Console.WriteLine($"fileIndex={idx} fileCount={archive.FileCount}");
    if (idx < 0) { Console.WriteLine($"ERROR: NOT FOUND: {ExptablePath}"); return 1; }
    byte[]? raw = archive.GetFileRawData(idx);
    if (raw is null || raw.Length == 0) { Console.WriteLine("ERROR: exptable.tbl is empty"); return 1; }
    Console.WriteLine($"rawBytes={raw.Length}");
    thresholds = Decode(raw);
}
catch (Exception ex)
{
    Console.WriteLine("ERROR: " + ex.GetType().Name + ": " + ex.Message);
    return 1;
}

string report = BuildReport(thresholds, pvfPath);
File.WriteAllText(outPath, report);
Console.WriteLine(report);
Console.WriteLine($"OK wrote {outPath}");
return 0;

// Decode raw exptable.tbl bytes into per-level thresholds.
// Binary layout: 5-byte records, type 0 = i32 LE, type 9 = hi/lo u32
// pair (10 bytes). Falls back to whitespace-separated integers if the
// bytes are plain text (the other shape S9A1's provider accepts).
static long[] Decode(byte[] raw)
{
    Exception? binaryError = null;
    try { return DecodeBinary(raw); }
    catch (Exception ex) { binaryError = ex; }
    try { return DecodeText(raw); }
    catch (Exception textError)
    {
        throw new InvalidDataException(
            $"exptable.tbl decoded neither as binary records ({binaryError?.Message}) " +
            $"nor as text integers ({textError.Message})");
    }
}

static long[] DecodeBinary(byte[] raw)
{
    if (raw.Length == 0 || raw.Length % 5 != 0)
        throw new InvalidDataException($"binary length {raw.Length} is not a multiple of 5");
    var rows = new List<long>();
    for (int at = 0; at < raw.Length;)
    {
        long threshold;
        if (raw[at] == 0)
        {
            threshold = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at + 1));
            if (threshold < 0) throw new InvalidDataException("negative threshold");
            at += 5;
        }
        else if (raw[at] == 9)
        {
            if (at + 10 > raw.Length || raw[at + 5] != 9)
                throw new InvalidDataException("incomplete high/low word pair");
            ulong high = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 1));
            ulong low = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 6));
            ulong value = (high << 32) | low;
            if (value > long.MaxValue) throw new InvalidDataException("threshold exceeds Int64");
            threshold = (long)value;
            at += 10;
        }
        else throw new InvalidDataException($"unexpected record type {raw[at]} at offset {at}");
        rows.Add(threshold);
    }
    return Validate(rows);
}

static long[] DecodeText(byte[] raw)
{
    string text = System.Text.Encoding.UTF8.GetString(raw);
    var rows = new List<long>();
    foreach (string token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
    {
        if (!long.TryParse(token, out long n) || n < 0)
            throw new InvalidDataException($"non-integer token in text table: {token}");
        rows.Add(n);
    }
    return Validate(rows);
}

static long[] Validate(List<long> rows)
{
    if (rows.Count < MaxLevel)
        throw new InvalidDataException($"only {rows.Count} rows, need >= {MaxLevel}");
    for (int i = 1; i < rows.Count; i++)
        if (rows[i] < rows[i - 1])
            throw new InvalidDataException($"not monotonic at row {i}: {rows[i]} < {rows[i - 1]}");
    return rows.Take(MaxLevel).ToArray();
}

// Total exp needed to REACH `level` (Lv.1 needs 0).
static long TotalExpForLevel(long[] t, int level)
{
    long total = 0;
    for (int n = 1; n < level && n <= t.Length; n++) total += t[n - 1];
    return total;
}

static int LevelForTotalExp(long[] t, long total)
{
    int level = 1;
    long acc = 0;
    for (int n = 1; n < MaxLevel; n++)
    {
        acc += t[n - 1];
        if (total < acc) break;
        level = n + 1;
    }
    return level;
}

static string BuildReport(long[] t, string pvfPath)
{
    var w = new System.Text.StringBuilder();
    w.AppendLine($"// Real S4 experience curve, extracted from {ExptablePath}");
    w.AppendLine($"// Source PVF: {pvfPath}");
    w.AppendLine($"// Rows: {t.Length} (Lv.1->2 .. Lv.99->100), all >= 0, non-decreasing -- validated by exptable-extract.");
    w.AppendLine("// Paste into DnfServer.Game/Characters/Leveling.cs, replacing ExpForLevel /");
    w.AppendLine("// TotalExpForLevel / LevelForTotalExp (n*100 placeholder). Keep MaxLevel = 100.");
    w.AppendLine();
    w.AppendLine("private static readonly long[] Thresholds =");
    w.AppendLine("{");
    for (int i = 0; i < t.Length; i += 10)
        w.AppendLine("    " + string.Join(", ", t.Skip(i).Take(10)) + ",");
    w.AppendLine("};");
    w.AppendLine();
    w.AppendLine("// Exp needed to advance from `level` to `level + 1`.");
    w.AppendLine("// public static long ExpForLevel(int level) => Thresholds[level - 1];");
    w.AppendLine("// Total exp to REACH `level`: sum of Thresholds[0..level-2].");
    w.AppendLine("// Level for a total: walk the prefix sums (binary search over 100 rows).");
    w.AppendLine();
    w.AppendLine("Sanity checks (computed from this table):");
    w.AppendLine($"  Lv.1->2:  {t[0]}");
    w.AppendLine($"  Lv.13->14: {t[12]}   (quest 3150 at Lv.13 awards {Quest3150Exp})");
    w.AppendLine($"  Lv.40->41: {t[39]}");
    w.AppendLine($"  Lv.99->100: {t[98]}");
    w.AppendLine($"  Total exp to reach Lv.14: {TotalExpForLevel(t, 14)}");
    w.AppendLine($"  Total exp to reach Lv.40: {TotalExpForLevel(t, 40)}");
    w.AppendLine($"  Total exp to reach Lv.100: {TotalExpForLevel(t, 100)}");
    long at13 = TotalExpForLevel(t, 13);
    int after3150 = LevelForTotalExp(t, at13 + Quest3150Exp);
    w.AppendLine($"  Quest 3150 at Lv.13 (+{Quest3150Exp} exp): Lv.13 -> Lv.{after3150}");
    if (after3150 > 14)
        w.AppendLine("  WARNING: 3150 still jumps more than one level -- table and quest rewards disagree, do not ship as-is.");
    else
        w.AppendLine("  OK: 3150 moves at most one level, as a main-quest turn-in should.");
    return w.ToString();
}

static bool SelfTest()
{
    int failures = 0;
    void Check(bool ok, string name)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}");
        if (!ok) failures++;
    }

    // Synthetic binary stream: type-0 rows 100, 200, 300; a type-9 pair
    // hi=1 lo=0 -> 2^32; then a type-0 row equal to 2^32 would overflow
    // i32, so the monotonic check is exercised with a second type-9 pair
    // hi=1 lo=500 -> 2^32 + 500.
    var raw = new List<byte>();
    void Type0(int v) { raw.Add(0); raw.AddRange(BitConverter.GetBytes(v)); }
    void Type9(uint hi, uint lo)
    {
        raw.Add(9); raw.AddRange(BitConverter.GetBytes(hi));
        raw.Add(9); raw.AddRange(BitConverter.GetBytes(lo));
    }
    Type0(100); Type0(200); Type0(300);
    Type9(1, 0); Type9(1, 500);
    // Pad to 100 rows with the same max value so validation passes.
    for (int i = 5; i < 100; i++) Type9(1, 500);
    long[] decoded;
    try { decoded = Decode(raw.ToArray()); }
    catch (Exception ex) { Console.WriteLine($"FAIL decode threw: {ex.Message}"); return false; }
    Check(decoded.Length == 100, "decode yields 100 rows");
    Check(decoded[0] == 100 && decoded[1] == 200 && decoded[2] == 300, "type-0 rows decode");
    Check(decoded[3] == 4294967296L, "type-9 hi/lo pair decodes to 2^32");
    Check(decoded[4] == 4294967296L + 500, "type-9 pair with lo word decodes");

    // Text fallback.
    long[] textDecoded = Decode(System.Text.Encoding.UTF8.GetBytes(
        string.Join(" ", Enumerable.Range(1, 100).Select(n => (n * 100).ToString()))));
    Check(textDecoded.Length == 100 && textDecoded[99] == 10000, "text fallback decodes");

    // Validation rejects bad tables.
    bool threw = false;
    try
    {
        var bad = new List<byte>();
        for (int i = 0; i < 100; i++) { bad.Add(0); bad.AddRange(BitConverter.GetBytes(i == 50 ? 100 : 1000 + i)); }
        Decode(bad.ToArray()); // row 50 drops 1049 -> 100
    }
    catch { threw = true; }
    Check(threw, "non-monotonic table rejected");
    threw = false;
    try { Decode(new byte[] { 0, 100, 0, 0, 0 }); } catch { threw = true; }
    Check(threw, "short table (<100 rows) rejected");

    // Sanity math: synthetic table where Lv.13->14 costs 60000 -- one
    // 3150 turn-in (+84656) from exactly Lv.13 must land on Lv.14.
    long[] synth = Enumerable.Repeat(60000L, 100).ToArray();
    int after = LevelForTotalExp(synth, TotalExpForLevel(synth, 13) + Quest3150Exp);
    Check(after == 14, "3150 sanity: Lv.13 +84656 -> Lv.14 on 60000/level table");
    // And the n*100 placeholder must FAIL the same check (the known bug).
    long[] placeholder = Enumerable.Range(1, 100).Select(n => (long)n * 100).ToArray();
    int afterPlaceholder = LevelForTotalExp(placeholder, TotalExpForLevel(placeholder, 13) + Quest3150Exp);
    Check(afterPlaceholder > 14, $"3150 sanity catches n*100 placeholder (lands Lv.{afterPlaceholder})");

    Console.WriteLine(failures == 0 ? "SELFTEST ALL PASS" : $"SELFTEST {failures} FAILURES");
    return failures == 0;
}
