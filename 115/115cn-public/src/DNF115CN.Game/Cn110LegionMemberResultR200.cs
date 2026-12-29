#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Records completion of the full, already-committed result projection for one
/// legion member.  This receipt never grants an item and never advances the
/// run; the existing reward transition and result-return acknowledgement keep
/// those responsibilities.  Its purpose is to distinguish a transport failure
/// from a completed member projection after a server restart.
/// </summary>
public sealed partial class Cn115LegionPreparation
{
    private void ConfirmMemberResultR200(GameConnectionState connection, LegionRun run)
    {
        if (connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character ||
            run.State != LegionRun.RunState.Result ||
            !run.Owns(account, character, connection.ConnectionId) ||
            !run.Participated(character) ||
            !run.Members.Any(member => member.Account == account && member.Character == character) ||
            run.RulesHash.Length != 64 || run.RulesHash.Any(value => !Uri.IsHexDigit(value)) ||
            string.IsNullOrWhiteSpace(run.Content) || string.IsNullOrWhiteSpace(run.Difficulty) ||
            run.Attempt <= 0 || run.Phase < 0 || run.RewardStageIndex < 0 ||
            run.FrozenReward.Length == 0 || run.RewardDraw.Length == 0)
            throw new InvalidDataException("Legion member result is not a complete owned projection");

        string id = run.Id.ToString("N");
        string rewardHash = Convert.ToHexString(SHA256.HashData(run.FrozenReward));
        string drawHash = Convert.ToHexString(SHA256.HashData(run.RewardDraw));
        string key = $"member-result-r200:{run.Phase}:{run.Attempt}:{character}";
        byte[] identity = Encoding.UTF8.GetBytes(string.Join('|',
            id, run.Content, run.RulesHash, run.Difficulty, run.Phase,
            run.Attempt, run.RewardStageIndex, account, character, rewardHash, drawHash));
        var owner = new SpecialDungeonOwner(account, character);
        var committed = runs.Execute(owner, id, key, identity, Clock.GetUtcNow(), next =>
        {
            if (next.State != LegionRun.RunState.Result || next.Content != run.Content ||
                next.RulesHash != run.RulesHash || next.Difficulty != run.Difficulty ||
                next.Phase != run.Phase || next.Attempt != run.Attempt ||
                next.RewardStageIndex != run.RewardStageIndex ||
                !next.Owns(account, character, connection.ConnectionId) ||
                !next.Participated(character) ||
                !next.Members.Any(member => member.Account == account && member.Character == character) ||
                !next.FrozenReward.AsSpan().SequenceEqual(run.FrozenReward) ||
                !next.RewardDraw.AsSpan().SequenceEqual(run.RewardDraw))
                throw new InvalidDataException("Legion member result changed before confirmation");
            return new LegionRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
        });
        if (committed is null)
            throw new InvalidDataException("Legion member result confirmation conflicted");
    }
}
