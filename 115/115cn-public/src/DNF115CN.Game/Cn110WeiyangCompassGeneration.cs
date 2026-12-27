using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WeiyangApproximateLoot
{
    // Native 115b3c0 takes an item route, since populations vary within a floor.
    private byte[] NewCompass(int item)
    {
        var route = catalog.Routes[item];
        var groups = rewards.Floors[route.Floor.Number].Compasses
            .Where(g => g.RawWeight > 0 && g.Choices.Any(c => c.RawWeight > 0)).ToList();
        int count = route.Floor.OptionCount;
        if (groups.Count < count) throw new InvalidDataException("Insufficient distinct compass effect groups");
        byte[] data = new byte[16];
        tail.CopyTo(data, 8);
        for (int i = 0; i < count; i++)
        {
            var group = Pick(groups, g => g.RawWeight);
            groups.Remove(group);
            data[i] = Pick(group.Choices, c => c.RawWeight).Option;
        }
        var population = PvfWeiyangPopulation.Read(catalog.Scripts.GetProperty(catalog.Dungeons[route.Route.Dungeon].Path).GetProperty("tokens"));
        data[8] = checked((byte)population.FollowerCountFor(data.AsSpan(0, 8), compass));
        data[9] = checked((byte)population.CommonCount);
        return data;
    }
}
