using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Serve100.Game;

internal static class LocalOculusRewardJson
{
    // Existing reward receipts predate LocalItemTemplate.PetConsumable. Their
    // absent flag means false; accept that exact prior serializer shape without
    // rewriting permanent facts or accepting missing/unknown reward fields.
    private static readonly JsonSerializerOptions BeforePetConsumable=CreateLegacyRewardOptions();
    private static JsonSerializerOptions CreateLegacyRewardOptions()
    {
        var resolver=new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info=>
        {
            if(info.Type==typeof(LocalItemTemplate))
                info.Properties.Single(property=>property.Name==nameof(LocalItemTemplate.PetConsumable))
                    .ShouldSerialize=(_,value)=>value is true;
        });
        return new JsonSerializerOptions {TypeInfoResolver=resolver};
    }
    internal static bool Matches<T>(T value,string stored)
        =>JsonSerializer.Serialize(value)==stored||JsonSerializer.Serialize(value,BeforePetConsumable)==stored;
}
