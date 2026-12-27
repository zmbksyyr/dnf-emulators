using System.Collections.Immutable;
using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

// Piece identities and soul quantities are paired by output ID, not by their row order.
public sealed class LocalEpicPieceCatalog
{
    private readonly ImmutableDictionary<uint,LocalEpicPieceRecipe> _recipes;
    private readonly int _minimum,_maximum;
    public LocalEpicPieceCatalog(PvfResourceProvider resources)
    {
        var counts=Integers(Section(resources.ReadText("etc/disjoint.etc",1048576),"epicpiece disjoint result"));
        if(counts.Length!=2||counts[0]<=0||counts[1]<counts[0]||counts[1]==int.MaxValue)
            throw new InvalidDataException("Epic fragment disassembly range is invalid");
        (_minimum,_maximum)=(counts[0],counts[1]);
        var text=resources.ReadText("etc/epicpieceinfo.etc",1048576);
        var pairs=Integers(Section(text,"piece list"));
        var pieces=new Dictionary<int,int>();
        if(pairs.IsEmpty||pairs.Length%2!=0)throw new InvalidDataException("Incomplete epic fragment catalog");
        for(int i=0;i<pairs.Length;i+=2)
            if(pairs[i]<=0||pairs[i+1]<=0||!pieces.TryAdd(pairs[i],pairs[i+1]))throw new InvalidDataException("Invalid epic fragment pair");
        var recipes=ImmutableDictionary.CreateBuilder<uint,LocalEpicPieceRecipe>();
        foreach(string block in Blocks(Section(text,"equipment recipe info"),"info"))
        {
            int equipment=Scalar(block,"output",-1);
            var row=Integers(Section(block,"recipe"));
            if(row is not [>0,>0,10099775,>0,10158124,>0]||pieces.GetValueOrDefault(equipment)!=row[0]
                ||!recipes.TryAdd((uint)equipment,new((uint)row[0],(uint)row[1],(uint)row[3],(uint)row[5])))
                throw new InvalidDataException("Epic equipment recipe does not match its fragments");
        }
        if(recipes.Count!=pieces.Count||pieces.Values.Distinct().Count()!=pieces.Count)
            throw new InvalidDataException("Incomplete or duplicate epic fragment definitions");
        _recipes=recipes.ToImmutable();
    }
    public int Count=>_recipes.Count;
    public LocalEpicPieceRecipe? Recipe(uint equipment)=>_recipes.GetValueOrDefault(equipment);
    public (uint Piece,uint Count)? Roll(uint equipment,Random random)=>Recipe(equipment) is {} recipe
        ?(recipe.Piece,(uint)random.Next(_minimum,_maximum+1)):null;
}
