using PvfLib;

namespace Dnf100.Multiplayer.Raids;

internal sealed record RaidCampRoute100(byte Channel, int Town, byte From, byte To, ushort X, ushort Y, int? RequiredMode)
{
    internal static RaidCampRoute100 Read(Cn20210930WorldResourceReader reader, RaidClient100Definition definition, RaidWaitingRoom camp)
    {
        if (camp.Town != definition.Town || camp.Area == definition.Area)
            throw new InvalidDataException("Raid camp must be separate from recruitment in the same town");
        var town = reader.ReadTown(camp.Town);
        var lobby = reader.ReadMapPath(town.Areas.Single(area => area.Id == definition.Area).MapPath);
        var waiting = reader.ReadMapPath(town.Areas.Single(area => area.Id == camp.Area).MapPath);
        var forward = lobby.TownTransitions.Single(row => row.TownId == camp.Town && row.AreaId == camp.Area);
        var reverse = waiting.TownTransitions.Single(row => row.TownId == camp.Town && row.AreaId == definition.Area);
        if (forward.Width <= 0 || forward.Height <= 0 || reverse.Width <= 0 || reverse.Height <= 0)
            throw new InvalidDataException("Raid camp gate has no meaningful rectangle");

        // The conditional scope immediately after the six transition values
        // belongs to that exit. The 57/1 guide gate shares its rectangle.
        var tokens = lobby.Document.Tokens.SkipWhile(token => token.ByteOffset < forward.ByteOffset + 30).Take(3).ToArray();
        int? requiredMode = null;
        if (tokens is [{ Type: 3, Reference: "[check condition]" }, ..])
        {
            if (tokens is not [{ Type: 3, Reference: "[check condition]" }, { Type: 0, Value: 1 or 2 } value,
                { Type: 3, Reference: "[/check condition]" }])
                throw new InvalidDataException("Unsupported raid camp gate condition");
            requiredMode = value.Value;
        }
        return new(definition.Channel, camp.Town, definition.Area, checked((byte)camp.Area),
            checked((ushort)(reverse.X + reverse.Width / 2)), checked((ushort)(reverse.Y + reverse.Height / 2)), requiredMode);
    }
}
