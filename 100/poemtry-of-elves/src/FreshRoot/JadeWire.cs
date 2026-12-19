using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FreshRoot;

// The save format and roll pools index each PVF section separately (1-based).
// On the wire both odd types share one client enum. Never translate the stored
// instance in place: auctions, mail and a second login reuse the same bytes.
public static class JadeWire
{
    private static readonly Dictionary<string,byte> Codes = new(StringComparer.Ordinal)
    {
        ["all add absolute damage amplify"] = 1,
        ["dark add absolute damage amplify"] = 2,
        ["light add absolute damage amplify"] = 3,
        ["fire add absolute damage amplify"] = 4,
        ["water add absolute damage amplify"] = 5,
        ["skill attack bonus amplify"] = 6,
        ["increase critical damage amplify"] = 7,
        ["increase damage amplify"] = 8,
        ["all attack bonus amplify"] = 9,
        ["physical_magical attack amplify"] = 10,
        ["equipment attack amplify"] = 11,
        ["all elemental attack amplify"] = 12,
        ["buffer buff status"] = 13,
        ["buffer buff status rate"] = 14,
        ["buffer buff equipment damage"] = 15,
        ["buffer buff equipment damage rate"] = 16,
        ["buffer awaken status"] = 17,
        ["buffer awaken status rate"] = 18,
        ["hp max"] = 19,
        ["mp max"] = 20,
        ["physical defence"] = 21,
        ["magical defence"] = 22,
        ["physical critical"] = 23,
        ["magical critical"] = 24,
        ["dark element defence"] = 25,
        ["light element defence"] = 26,
        ["fire element defence"] = 27,
        ["water element defence"] = 28,
        ["speed"] = 29,
        ["avoid"] = 30,
        ["stuck"] = 31,
        ["jump"] = 32,
        ["hp regen"] = 33,
        ["mp regen"] = 34,
        ["dark element"] = 35,
        ["light element"] = 36,
        ["fire element"] = 37,
        ["water element"] = 38,
        ["10_15 skill level up"] = 39,
        ["20_25 skill level up"] = 40,
        ["30_35 skill level up"] = 41,
        ["40_45 skill level up"] = 42,
        ["55_60 skill level up"] = 43,
        ["65_70 skill level up"] = 44,
        ["75_80 skill level up"] = 45,
        ["awaken skill 1 level skill up"] = 46,
        ["awaken skill 2 level skill up"] = 47,
        ["inventory max weight"] = 49,
        ["add damage by bleeding"] = 50,
        ["add damage by blind"] = 51,
        ["add damage by burn"] = 52,
        ["add damage by confuse"] = 53,
        ["add damage by curse"] = 54,
        ["add damage by freeze"] = 55,
        ["add damage by hold"] = 56,
        ["add damage by lightning"] = 57,
        ["add damage by poison"] = 58,
        ["add damage by sleep"] = 59,
        ["add damage by slow"] = 60,
        ["add damage by stone"] = 61,
        ["add damage by stun"] = 62,
        ["add bleeding"] = 63,
        ["add blind"] = 64,
        ["add burn"] = 65,
        ["add confuse"] = 66,
        ["add curse"] = 67,
        ["add freeze"] = 68,
        ["add hold"] = 69,
        ["add lightning"] = 70,
        ["add poison"] = 71,
        ["add sleep"] = 72,
        ["add slow"] = 73,
        ["add stone"] = 74,
        ["add stun"] = 75,
        ["add bleeding resist"] = 76,
        ["add blind resist"] = 77,
        ["add burn resist"] = 78,
        ["add confuse resist"] = 79,
        ["add curse resist"] = 80,
        ["add freeze resist"] = 81,
        ["add hold resist"] = 82,
        ["add lightning resist"] = 83,
        ["add poison resist"] = 84,
        ["add sleep resist"] = 85,
        ["add slow resist"] = 86,
        ["add stone resist"] = 87,
        ["add stun resist"] = 88,
        ["add critical resist"] = 89,
        ["decrease bleeding"] = 90,
        ["decrease blind"] = 91,
        ["decrease burn"] = 92,
        ["decrease confuse"] = 93,
        ["decrease curse"] = 94,
        ["decrease freeze"] = 95,
        ["decrease hold"] = 96,
        ["decrease lightning"] = 97,
        ["decrease poison"] = 98,
        ["decrease sleep"] = 99,
        ["decrease slow"] = 100,
        ["decrease stone"] = 101,
        ["decrease stun"] = 102,
        ["decrease fire resist"] = 103,
        ["decrease water resist"] = 104,
        ["decrease light resist"] = 105,
        ["decrease dark resist"] = 106,
        ["decrease physical damage reduce"] = 107,
        ["decrease magical damage reduce"] = 108,
        ["add damage by counter"] = 109,
        ["super armor"] = 110,
        ["hold immune"] = 111,
        ["add damage by beast"] = 112,
        ["add damage by devil"] = 113,
        ["add damage by human"] = 114,
        ["add damage by organic"] = 115,
        ["add damage by spirit"] = 116,
        ["add damage by undead"] = 117,
        ["add damage by back attack"] = 118,
        ["aura add all attack bonus rate"] = 119,
        ["aura physical defence"] = 120,
        ["aura magical defence"] = 121,
        ["add damage by oddpower"] = 122,
        ["dochel power"] = 123,
        ["dool power"] = 124,
        ["gunggi power"] = 125,
        ["hondon power"] = 126,
        ["dual hpmax physicaldefence"] = 127,
        ["dual hpmax magicaldefence"] = 128,
        ["skill attack bonus"] = 129,
        ["increase critical damage"] = 130,
        ["increase damage"] = 131,
        ["all attack bonus"] = 132,
        ["physical_magical attack"] = 133,
        ["equipment attack"] = 134,
    };

    private static byte[] Map(MiangCatalog.OddOptionDef[] defs)
    {
        var map = new byte[defs.Length+1];
        foreach(var d in defs)
        {
            if (d.Id == 0 || d.Id >= map.Length || map[d.Id] != 0 ||
                !Codes.TryGetValue(d.Name, out var code) || code == 0)
                throw new InvalidDataException($"Unmapped Miang option {d.Name} ({d.Id})");
            map[d.Id] = code;
        }
        return map;
    }

    private static class Tables
    {
        internal static readonly byte[] Real = Map(MiangCatalog.Current.Data.RealOddOptions);
        internal static readonly byte[] Virtual = Map(MiangCatalog.Current.Data.VirtualOddOptions);
    }

    public static byte[] ForClient(byte[] stored)
    {
        var raw = (byte[])stored.Clone();
        if (raw.Length != 153) return raw;
        var id = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(2));
        if (MiangCatalog.Current.FindOdd(id) is not {} odd) return raw;
        var map = odd.Real ? Tables.Real : Tables.Virtual;
        for(int i=128;i<132;i++)
        {
            var type=stored[i];
            raw[i]=type<map.Length ? map[type] : (byte)0;
        }
        return raw;
    }
}
