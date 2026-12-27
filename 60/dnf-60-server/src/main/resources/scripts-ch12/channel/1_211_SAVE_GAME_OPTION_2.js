// @kind protocol
// @scope channel
// @cls 1
// @id 211
// @name SAVE_GAME_OPTION_2
// @title 忽略 A12 1:211 源码路径遥测包
// @category 设置
// @desc 2011 国服 A12 客户端实际使用 1:235 保存键位；1:211 实测上报的是经 rotl2^0x76 混淆的 100 字节源码路径（D:\DNF\Src\...\GameCoreNetwork.cpp），并非键位。若误写入 s.account.settings.keyBindings 会覆盖玩家已保存的 160 字节键位，导致下次登录 keys=0 丢失。此处直接忽略。

function handle(s, pkt) {
  // 故意忽略：国服 A12 真实键位由 1:235（SAVE_GAME_OPTION_2_CN）保存
}
