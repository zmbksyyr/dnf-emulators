using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalQuestsModule
{
    internal IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> SoloRoutes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        LocalEntryModule entry,Func<ImmutableArray<LocalTitleRule>> titles)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,
                Class:1,Opcode:LocalPartyWorldPackets.ChatOpcode}
                ?new(route.Key,new SoloChat(this,entry,titles,route.Value)):route;
    }

    // 典藏 1.2 GameServer.SoloDuel.TrySoloLessonAsync：只截取爱莎身边的四字普通聊天。
    internal static string? LessonRequest(LocalCharacter c,ReadOnlySpan<byte> body)
    {
        if(body.Length!=19||body[0] is not (2 or 3)||BinaryPrimitives.ReadInt32LittleEndian(body[7..])!=8
            ||body[11..].Contains((byte)0)||!LocalSoloLessons.AtAisha(c))return null;
        string phrase=CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetString(LocalPartyWorldPackets.ReadChat(body).Text);
        if(phrase=="爱莎指引")return phrase;
        return phrase.Length==4&&phrase[..2] is "单挑" or "擂台" or "配合" or "个人" or "独胜" or "双胜" or "助阵"
            &&phrase[2..] is "接取" or "挑战" or "交付" or "请教"?phrase:null;
    }

    private sealed class SoloChat(LocalQuestsModule module,LocalEntryModule entry,Func<ImmutableArray<LocalTitleRule>> titles,
        IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var snapshot=context.Session.Snapshot;
            var channel=snapshot.Get<LocalChannelState>();
            if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} c} account
                ||channel is {Kind:not LocalChannelKind.Town}||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                ||LessonRequest(c,packet.Body) is not {} phrase)
                return await inner.HandleAsync(packet,context,token);
            async ValueTask<RouteResult> Hint(string text)
            {
                await SendTrialHint(context,packet.Sequence,"爱莎 · "+text,token);
                return new("LocalSoloLessonHint");
            }
            if(phrase=="爱莎指引")return await Hint("单挑、擂台、配合、个人可在这里接取、挑战和交付。独胜、双胜、助阵直接挑战。输入“单挑请教”查看要求。");
            if(LocalTutorialRules.Pending(c)||snapshot.Get<LocalOrdinaryPartyState>()?.Current(account,channel)==true
                ||await entry.InLessonPartyAsync(context.Session,token))
                return await Hint("请先完成教学、退出队伍，再独自前来。");
            var rules=titles();
            if(LocalSoloLessons.Resolve(phrase[..2],module._quests,rules) is not {} lesson)
                return await Hint("当前没有这项课程。");
            string action=phrase[2..];
            uint left;
            if(lesson.Title)
            {
                var rule=rules.Single(t=>t.Quest==lesson.Quest);
                if(c.Level<rule.MinimumLevel)return await Hint($"请达到 {rule.MinimumLevel} 级再挑战。");
                left=LocalTitleQuestRules.Remaining(c,rule);
                if(left==0)return await Hint("这项挑战已完成，请查看称号簿。");
            }
            else
            {
                if(c.Gameplay.Quests.Cleared.ContainsKey(lesson.Quest))return await Hint("这项课程已交付。");
                if(!c.Gameplay.Quests.Active.TryGetValue(lesson.Quest,out var active))
                {
                    if(action=="接取")return await new Handler(module).ExecuteAsync(new LocalQuestAcceptCommand(lesson.Quest),
                        (31,packet.Sequence),context,token);
                    return await Hint($"请先输入“{lesson.Name}接取”。");
                }
                if(action=="交付")return await new Handler(module).ExecuteAsync(new LocalQuestCompleteCommand(lesson.Quest),
                    (34,packet.Sequence),context,token);
                if(active.Remaining is not [>0]||active.GmReady)return await Hint($"请在这里输入“{lesson.Name}交付”。");
                left=active.Remaining[0];
            }
            if(action=="挑战")return await entry.EnterLessonAsync(lesson,packet.Sequence,context,token);
            string condition=lesson.Name switch
            {
                "配合"=>"12 秒内接连用两种已学主动技能，并打赢四轮，记一胜。",
                "助阵"=>"单人助阵按配合训练，12 秒内使用两种不同的已学主动技能并打赢四轮，记一次。",
                "双胜"=>"同一擂台每连续打倒两人记一次，四人最多两次。",
                "擂台"=>"四轮连胜记一场擂台胜利。",
                _=>"每打倒一名对手记一胜。"
            };
            return await Hint($"爱莎旁输入“{lesson.Name}挑战”。进度 {lesson.Goal-left}/{lesson.Goal}。{condition}");
        }
    }
}
