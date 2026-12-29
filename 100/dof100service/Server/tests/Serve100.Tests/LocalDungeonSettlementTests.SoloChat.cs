using System.Text;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task SoloLessonChat()
    {
        var f=await StoryActor(39,0,45);
        var c=f.Account.Selected! with {X=1934,Y=162};
        static byte[] Message(string text,byte mode=2)=>new PacketWriter().U8(mode).U16(0).U32(0)
            .Block(CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes(text)).Bytes();
        foreach(string lesson in new[]{"单挑","擂台","配合","个人","独胜","双胜","助阵"})
            foreach(string action in new[]{"接取","挑战","交付","请教"})
                Check.True(LocalQuestsModule.LessonRequest(c,Message(lesson+action))==lesson+action);
        var body=Message("独胜挑战",3);
        Check.True(LocalQuestsModule.LessonRequest(c,body)=="独胜挑战");
        Check.True(LocalQuestsModule.LessonRequest(c with {Level=34},body) is null);
        Check.True(LocalQuestsModule.LessonRequest(c with {Area=1},body) is null);
        Check.True(LocalQuestsModule.LessonRequest(c with {X=2095},body) is null);
        Check.True(LocalQuestsModule.LessonRequest(c,Message("爱莎指引"))=="爱莎指引");
        Check.True(LocalQuestsModule.LessonRequest(c,Message("单挑挑战",5)) is null);
        Check.True(LocalQuestsModule.LessonRequest(c,Message("考验接取")) is null);
        Check.True(LocalQuestsModule.LessonRequest(c,Message("个人挑战！")) is null);
        Check.True(LocalQuestsModule.LessonRequest(c,Message("个人组队")) is null);
        body[7]=7;
        Check.True(LocalQuestsModule.LessonRequest(c,body) is null);
    }
}
