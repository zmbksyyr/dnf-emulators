// Shared by the allocating launcher and the independently validating resource tool.
internal static class SceneCompatLayout
{
    internal const int SlotBytes=0x200,AllocationBytes=0x10000;
    internal const int ActorRaw8Offset=64*SlotBytes,Experience32Offset=67*SlotBytes;

    internal static void Validate(IReadOnlyList<(int Rva,string Expected,string Stub,int Target)> sites)
    {
        if(sites.Count>AllocationBytes/SlotBytes||sites.Select(site=>site.Rva).Distinct().Count()!=sites.Count
            ||sites.Any(site=>Convert.FromHexString(site.Stub).Length>SlotBytes))
            throw new InvalidDataException("Scene compatibility allocation exceeds its fixed layout");
        foreach(var anchor in new[]{(Call:0x375209B,Offset:ActorRaw8Offset),(Call:0x33FB3EB,Offset:Experience32Offset)})
        {
            var indices=Enumerable.Range(0,sites.Count).Where(index=>sites[index].Rva==anchor.Call).ToArray();
            if(indices.Length!=1||indices[0]*SlotBytes!=anchor.Offset)
                throw new InvalidDataException("Scene compatibility anchor differs from the paired experience layout");
        }
    }
}
