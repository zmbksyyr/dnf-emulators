using System.Collections.Immutable;

namespace Serve100.Game;

internal static class LocalPreparedGameplayProof
{
    public static void Validate(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot planned)
    {
        planned=LocalBattlePassGameplayProgress.Normalize(write,account,before,character,planned);
        var assets=write.ProposedAssets;var next=write.ProposedAccount;
        LocalAssetsRules.Validate(assets,next);
        if(assets.Revision==before.Revision)
        {
            // A read-only preparation may publish transient run/recovery state,
            // but it must retain every durable fact and the original revision.
            var selected=character with {Revision=before.Revision,Weapon=planned.Equipped,Worn=planned.Worn};
            var unchanged=account with {Selected=selected,
                Characters=account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
            if(planned.Owner!=before.Owner || planned.Epoch!=before.Epoch || planned.CharacterId!=before.CharacterId
                || planned.Revision!=before.Revision && planned.Revision!=checked(before.Revision+1)
                || planned.LastMove!=before.LastMove || assets.LastMove!=before.LastMove
                || !LocalItemRules.SameAssets(before,planned) || !LocalItemRules.SameAssets(before,assets)
                || !LocalAssetsRules.SameAccountFacts(account,unchanged) || !LocalAssetsRules.SameAccountFacts(account,next))
                throw new InvalidDataException("Read-only gameplay preparation changes a durable fact");
            return;
        }
        if(!LocalAssetsRules.MatchesMaterialization(before,planned,assets))throw new InvalidDataException("Prepared gameplay changes its frozen asset plan");
        if(next.Selected is null||!LocalSpecialAssetsRules.MatchesSpecialMaterialization(character.Gameplay,next.Selected.Gameplay))
            throw new InvalidDataException("Prepared gameplay changes its frozen special acquisition plan");
        var materializedCharacter=character with {Gameplay=character.Gameplay with {SpecialAssets=next.Selected.Gameplay.SpecialAssets}};
        // MatchesMaterialization 已逐格核对模板、属性和既有实例。新穿戴物的
        // Guid.Empty 由事务分配，检查人物穿戴投影时须用刚核对过的正式实例。
        var expected=LocalAssetsRules.ProposedGameplayAccount(account,before,materializedCharacter,planned with
            {Items=assets.Items,Weapons=assets.Weapons,AccountRevision=assets.AccountRevision,Exchange=assets.Exchange,PendingExchange=null});
        if(!LocalAssetsRules.SameAccountFacts(expected,next))throw new InvalidDataException("Prepared gameplay changes its character or unrelated account facts");
        foreach(var pair in planned.Receipts.Where(p=>!before.Receipts.ContainsKey(p.Key)&&!p.Value.SpecialGrants.IsDefault))
        {
            var grants=LocalSpecialReceiptRules.Materialize(pair.Value.SpecialGrants,character.Gameplay,next.Selected!.Gameplay);
            if(!LocalSpecialReceiptRules.Same(grants,assets.Receipts[pair.Key].SpecialGrants))
                throw new InvalidDataException("Prepared receipt differs from its actual special inventory identities");
        }
    }
}
