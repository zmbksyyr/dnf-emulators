// GM 高层操作（与 WinForms 版 GmPage / GmPipeClient 同款流程，
// 操作名与参数格式以 gmweb-functions-20261203.md 为准）。
// 本层不直接碰 win32，传输可注入（单测用假传输）。
import 'gm_pipe.dart';
import 'gm_protocol.dart';

/// characters 回包里的一行角色。
class GmCharacter {
  final int characterId;
  final String accountId;
  final String name;
  final int level;

  const GmCharacter({
    required this.characterId,
    required this.accountId,
    required this.name,
    required this.level,
  });

  factory GmCharacter.fromJson(Map<String, dynamic> json) {
    return GmCharacter(
      characterId: gmTryGetInt(json['characterId']) ?? 0,
      accountId: gmGetString(json['accountId']),
      name: gmGetString(json['name']),
      level: gmTryGetInt(json['level']) ?? 0,
    );
  }

  @override
  String toString() => '$characterId　$name　Lv.$level';
}

class GmClient {
  final String storeJsonPath;
  final GmPipeTransport _transport;

  GmClient(this.storeJsonPath, {GmPipeTransport? transport})
    : _transport = transport ?? createPipeTransport();

  Future<GmResult> call(
    String operation,
    Object? payload, {
    int timeoutSeconds = 10,
  }) => _transport.call(
    storeJsonPath,
    operation,
    payload,
    timeoutSeconds: timeoutSeconds,
  );

  Future<bool> isServerRunning() =>
      _transport.probe(storeJsonPath, timeoutSeconds: 2);

  // ---- B1 服务器状态 ----
  Future<GmResult> status() => call('status', {});

  // ---- B0 活动开关 ----
  // events-status 回包 data 是活动快照 {Revision, MasterEnabled, Events:[...]}。
  Future<GmResult> eventsStatus() => call('events-status', {});

  // events-update：revision 必须和服务端当前一致（否则服务端拒绝，要求先刷新）。
  // changes 只发改过的行（id/name/enabled；不带日期时服务端保留原值）。
  Future<GmResult> eventsUpdate({
    required int revision,
    required bool masterEnabled,
    required List<Map<String, Object?>> changes,
  }) => call('events-update', {
        'revision': revision,
        'masterEnabled': masterEnabled,
        'changes': changes,
      });

  // ---- C1 角色列表 ----
  Future<(GmResult, List<GmCharacter>)> characters() async {
    final r = await call('characters', {});
    if (!r.success) return (r, <GmCharacter>[]);
    final list = <GmCharacter>[];
    if (r.data is List) {
      for (final item in r.data as List) {
        if (item is Map<String, dynamic>) {
          list.add(GmCharacter.fromJson(item));
        }
      }
    }
    return (r, list);
  }

  // ---- D1 查看邮箱（已上线：线上 DLL CAC0B9C7，2026-12-04）----
  Future<GmResult> inbox(int characterId) =>
      call('inbox', {'characterId': characterId});

  // ---- D2 发放物品到邮箱（已上线，同上）----
  // 流程（GmWeb 同款）：先走 characters 查 cid 对应 accountId，再走 mail 发 grant。
  // 强化/增幅、辟邪玉数量先在客户端拦截（见 gm_protocol.validateMailGrant），
  // 不发到服务端碰运气。
  Future<GmResult> grantMail({
    required int characterId,
    required int itemId,
    required int count,
    required int enhance,
    required String amp,
    required bool isJade,
  }) async {
    final blocked = validateMailGrant(
      itemId: itemId,
      count: count,
      enhance: enhance,
      amp: amp,
      isJade: isJade,
    );
    if (blocked != null) return GmResult.fail(blocked);
    final (charsResult, _) = await characters();
    if (!charsResult.success) {
      return GmResult.fail('查角色列表失败：${charsResult.error}');
    }
    final accountId = findAccountId(charsResult.data, characterId);
    if (accountId == null) {
      return GmResult.fail('角色列表里找不到 cid=$characterId，先在“角色”页确认编号。');
    }
    final grant = buildMailGrant(
      characterId,
      accountId,
      itemId,
      count,
      enhance,
      amp,
    );
    return call('mail', grant);
  }

  // ---- E1–E8 角色属性 ----
  Future<GmResult> fatigueStatus(int cid) =>
      call('fatigue-status', {'characterId': cid});
  Future<GmResult> fatigueFull(int cid) =>
      call('fatigue', {'characterId': cid, 'full': true});
  Future<GmResult> fatigueSet(int cid, int amount) =>
      call('fatigue', {'characterId': cid, 'amount': amount});
  Future<GmResult> goldStatus(int cid) =>
      call('gold-status', {'characterId': cid});
  Future<GmResult> goldSet(int cid, int amount) =>
      call('gold', {'characterId': cid, 'amount': amount, 'set': true});
  Future<GmResult> goldAdd(int cid, int amount) =>
      call('gold', {'characterId': cid, 'amount': amount, 'set': false});
  Future<GmResult> ceraStatus(int cid) =>
      call('cera-status', {'characterId': cid});
  Future<GmResult> ceraSet(int cid, int amount) =>
      call('cera', {'characterId': cid, 'amount': amount, 'set': true});
  Future<GmResult> ceraAdd(int cid, int amount) =>
      call('cera', {'characterId': cid, 'amount': amount, 'set': false});
  Future<GmResult> setLevel(int cid, int level) =>
      call('level', {'characterId': cid, 'level': level});

  // ---- F1 查看角色任务 ----
  Future<GmResult> quests(int cid) =>
      call('quests', {'characterId': cid});

  // ---- F3 完成任务（离线，一次最多 50 个）----
  Future<GmResult> questComplete(int cid, List<int> questIds) => call(
    'quest-complete',
    {'characterId': cid, 'questIds': questIds},
  );

  // ---- F6 取消任务完成（离线）----
  // 待确认：本地旧树操作表里没有 quest-uncomplete，当前 FreshRoot 树里
  // 有没有未经实证；服务端没有时点按会返回服务器错误（见 gmweb-functions §F6）。
  Future<GmResult> questUncomplete(int cid, int questId) => call(
    'quest-uncomplete',
    {'characterId': cid, 'questId': questId},
  );

  // ---- F4/F5 一键完成全部主线/支线 ----
  // [categoryOf] 是任务分类函数（ItemIndex.questCategory，名字优先于等级）；
  // [completedIds] 是服务端 quests 回包里已完成的任务编号集合；
  // [allQuestIds] 是索引里该分类的全部任务编号。
  // 先统计确认（调用方弹确认框），再按 100 个一批调 quest-complete；
  // 跳过已完成的；中途失败即停，调用方可再点一次。
  // 返回 (成功数, 本来已完成数, 首个错误)。
  Future<({int done, int alreadyDone, String firstError})>
  completeAllQuests({
    required int characterId,
    required List<int> allQuestIds,
    required Set<int> completedIds,
    required Future<GmResult> Function(List<int> batch) sendBatch,
  }) async {
    final toComplete =
        allQuestIds.where((id) => !completedIds.contains(id)).toList();
    var done = 0;
    var firstError = '';
    for (var i = 0; i < toComplete.length; i += 100) {
      final batch = toComplete.skip(i).take(100).toList();
      final r = await sendBatch(batch);
      if (!r.success) {
        firstError = r.error;
        break;
      }
      done += batch.length;
    }
    return (
      done: done,
      alreadyDone: allQuestIds.length - toComplete.length,
      firstError: firstError,
    );
  }
}
