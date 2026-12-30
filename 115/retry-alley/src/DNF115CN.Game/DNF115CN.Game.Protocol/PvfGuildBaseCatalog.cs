using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Authored base levels in Etc/Guild.etc, read in native row order.</summary>
public sealed class PvfGuildBaseCatalog
{
    public const string ScriptPath = "etc/guild.etc";
    public const string SectionName = "agit upgrade info";
    public const int WarTicketItemId = 3261;

    /// <summary>The point field is a required amount. Its debit semantics remain unproven.</summary>
    public sealed record Level(int Number, int Gold, int RequiredWarPoints, int RequiredWarTickets);

    private PvfGuildBaseCatalog(Level[] levels) => Levels = Array.AsReadOnly(levels);

    public IReadOnlyList<Level> Levels { get; }
    public Level Creation => Levels[0];

    public static PvfGuildBaseCatalog Parse(IReadOnlyList<PvfToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var sections = PvfTokens.Sections(tokens, quotedLabels: false)
            .Where(section => section.Name == SectionName).ToArray();
        if (sections.Length != 1)
            throw new InvalidDataException("Guild base requires one authored upgrade section");
        var values = sections[0].Values;
        // Native 0x148573320 reads exactly five rows of four signed integers.
        // Native 0x144422C5D requires an 80-byte vector before creating a base.
        if (values.Count != 20 || values.Any(value => !value.IsInteger))
            throw new InvalidDataException("Guild base requires five four-integer rows");
        var levels = new Level[5];
        for (int i = 0; i < levels.Length; ++i)
        {
            int offset = i * 4;
            var row = new Level(values[offset].Bits, values[offset + 1].Bits,
                values[offset + 2].Bits, values[offset + 3].Bits);
            if (row.Number != i + 1 || row.Gold < 0 || row.RequiredWarPoints < 0
                || row.RequiredWarTickets < 0)
                throw new InvalidDataException("Invalid guild base level or resource requirement");
            levels[i] = row;
        }
        return new PvfGuildBaseCatalog(levels);
    }
}