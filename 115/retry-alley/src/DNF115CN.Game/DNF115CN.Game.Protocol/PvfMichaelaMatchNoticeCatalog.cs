using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Read-only current-CN Michaela match system notice catalog.</summary>
public sealed class PvfMichaelaMatchNoticeCatalog
{
    public const string Path = "contents/2026/fallensaintmichaela/etc/michaelaraidmatchsystemnotice.ctp";

    public sealed record Source(string Path, string Sha256, int Bytes);

    public sealed record Notice(int Record, IReadOnlyList<PvfCompiledCell> CheckCells, string Event, IReadOnlyList<string> MessageTexts, IReadOnlyList<string> AssetPaths, IReadOnlyList<string> ObjectTypes);

    public Source Table { get; }
    public IReadOnlyList<Notice> Notices { get; }
    public string Fingerprint { get; }

    public PvfMichaelaMatchNoticeCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        PvfCompiledTable table = read(Path);
        Validate(table);
        Table = new Source(table.Path, table.Sha256, table.Bytes);
        PvfCompiledRecord[] roots = table.Records.Where(record => record.Parent == -1 && record.Name == "[NOTICE]").OrderBy(record => record.Index).ToArray();
        if (roots.Length == 0) throw Bad("Missing Michaela match notices");
        List<Notice> notices = new List<Notice>(roots.Length);
        foreach (PvfCompiledRecord root in roots)
        {
            PvfCompiledRecord eventRecord = Child(table, root.Index, "[EVENT]");
            PvfCompiledRecord checkRecord = Child(table, root.Index, "[CHECK VALUE]");
            if (eventRecord.Cells.Length != 1) throw Bad("Expected one Michaela notice event value");
            if (checkRecord.Cells.Length == 0) throw Bad("Missing Michaela notice check cells");
            string eventName = Text(eventRecord.Cells[0]);
            PvfCompiledCell[] checkCells = checkRecord.Cells.ToArray();
            List<string> messages = new List<string>();
            List<string> assets = new List<string>();
            List<string> objectTypes = new List<string>();
            foreach (PvfCompiledRecord child in table.Records.Where(record => record.Parent == root.Index))
            {
                if (child.Name == "[RAID MESSAGE]" || child.Name == "[SCREEN NOTICE]")
                {
                    foreach (PvfCompiledRecord field in table.Records.Where(record => record.Parent == child.Index))
                    {
                        foreach (PvfCompiledCell cell in field.Cells)
                        {
                            if (cell.Text is not string text || text.Length == 0) continue;
                            if (field.Name is "[MESSAGE]" or "[SPEECH]") messages.Add(text);
                            else if (field.Name is "[IMG PACK]" or "[ANI PATH]" or "[SOUND TAG]") assets.Add(text);
                            else if (field.Name == "[SHOW ONLY OBJECT TYPE]") objectTypes.Add(text);
                        }
                    }
                }
            }
            if (messages.Count == 0 && assets.Count == 0) throw Bad("Empty Michaela match notice");
            notices.Add(new Notice(root.Index, Array.AsReadOnly(checkCells), eventName, messages.AsReadOnly(), assets.AsReadOnly(), objectTypes.AsReadOnly()));
        }
        Notices = Array.AsReadOnly(notices.ToArray());
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(table.Path + ":" + table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private static PvfCompiledRecord Child(PvfCompiledTable table, int parent, string name)
    {
        PvfCompiledRecord[] rows = table.Records.Where(record => record.Parent == parent && record.Name == name).ToArray();
        if (rows.Length != 1) throw Bad("Missing or ambiguous Michaela notice field " + name);
        return rows[0];
    }

    private static int Integer(PvfCompiledCell cell)
    {
        if (cell.Number is double number && double.IsFinite(number) && number == Math.Truncate(number) && number >= int.MinValue && number <= int.MaxValue) return checked((int)number);
        throw Bad("Expected integer Michaela notice check");
    }

    private static string Text(PvfCompiledCell cell) => !string.IsNullOrWhiteSpace(cell.Text) ? cell.Text : throw Bad("Expected text Michaela notice value");

    private static void Validate(PvfCompiledTable table)
    {
        if (table.Path != Path || table.Bytes < 36 || table.Records.Length == 0 || table.Sha256.Length != 64 || table.Sha256.Any(character => !Uri.IsHexDigit(character))) throw Bad("Unowned Michaela notice table");
        foreach (PvfCompiledRecord record in table.Records)
        {
            if (record.Index < 0 || record.Index >= table.Records.Length || !ReferenceEquals(record, table.Records[record.Index]) || record.Parent < -1 || record.Parent >= record.Index || record.Offset < 0 || record.Offset >= table.Bytes) throw Bad("Invalid Michaela notice ownership");
        }
    }

    private static InvalidDataException Bad(string message) => new InvalidDataException(message);
}
