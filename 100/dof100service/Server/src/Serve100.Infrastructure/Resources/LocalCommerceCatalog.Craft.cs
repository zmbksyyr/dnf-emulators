using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    // 强化、增幅、锻造和改装窗口由客户端打开，请求里的 NPC 号不参与判断。
    public void RequireCraft(LocalCharacter character,LocalEquipmentCraftMethod method,short npc)=>Ready();
}
