using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Game.Protocol;

public static class Cn110WorldBossDayR29
{
    // The schedule is reproducible after a process restart. Channel, mode, and character
    // are deliberately excluded. The source list is the current PVF's type-113 dungeon IDs.
    public static int Select(DateOnly localDate,IEnumerable<int> registered)
    {
        var targets=registered.Distinct().Order().ToArray();
        if (targets.Length==0 || targets[0]<=0) throw new InvalidDataException("Invalid world boss dungeon list");
        string salt="DNF115CN/worldboss/"+localDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var bytes=SHA256.HashData(Encoding.ASCII.GetBytes(salt));
        return targets[BinaryPrimitives.ReadUInt32LittleEndian(bytes) % (uint)targets.Length];
    }
}

public sealed partial class Cn115Fatigue
{
    public DateOnly CalendarDate() => DateOnly.FromDateTime(Clock.GetUtcNow().ToOffset(offset).Date);
}
