// GM 命名管道协议（纯 Dart，不依赖 win32，可在 Linux 上单测）：
// 管道名 = "DNF100-GM-" + SHA256(UTF8(store.json 完整路径转大写)) 前 24 个十六进制字符；
// 每条消息 = 4 字节小端长度 + UTF-8 JSON {"operation": "...", "payload": {...}}；
// 回复 = {"success": bool, "data": ..., "error": "..."}。
// 与 GmWeb / GmTool.exe / WinForms 版 GmPipeClient 完全一致。
// 注意：Windows 盘符路径在 Windows 上 GetFullPath 是恒等操作；
// 本函数不对路径做规范化，调用方传进来的应是完整路径。
import 'dart:convert';

import 'package:crypto/crypto.dart';

/// GM 调用结果。data 是服务端回包里 "data"（或兼容 "result"）的原始 JSON 值。
class GmResult {
  final bool success;
  final Object? data;
  final String error;

  const GmResult({required this.success, this.data, this.error = ''});

  factory GmResult.ok(Object? data) => GmResult(success: true, data: data);

  factory GmResult.fail(String error) =>
      GmResult(success: false, error: error);
}

/// 管道名。store.json 路径先转大写再算 SHA256，取前 24 个 hex（大写）。
String gmPipeName(String storeJsonPath) {
  final full = storeJsonPath.toUpperCase();
  final hex = sha256.convert(utf8.encode(full)).toString().toUpperCase();
  return 'DNF100-GM-${hex.substring(0, 24)}';
}

/// 拼一条请求帧：4 字节小端长度 + UTF-8 JSON。
List<int> buildGmRequestFrame(String operation, Object? payload) {
  final body = utf8.encode(
    jsonEncode({'operation': operation, 'payload': payload ?? {}}),
  );
  final frame = <int>[
    body.length & 0xFF,
    (body.length >> 8) & 0xFF,
    (body.length >> 16) & 0xFF,
    (body.length >> 24) & 0xFF,
    ...body,
  ];
  return frame;
}

/// 解析一条回复帧体（不含 4 字节头）：{"success":..,"data":..,"error":..}。
GmResult parseGmResponse(List<int> bodyBytes) {
  try {
    final root = jsonDecode(utf8.decode(bodyBytes));
    if (root is! Map<String, dynamic>) {
      return GmResult.fail('GM 回复不是 JSON 对象。');
    }
    final ok = root['success'] == true;
    final err = root['error']?.toString() ?? '';
    Object? data;
    if (root.containsKey('data')) {
      data = root['data'];
    } else if (root.containsKey('result')) {
      data = root['result'];
    }
    return GmResult(success: ok, data: data, error: err);
  } catch (e) {
    return GmResult.fail('GM 回复解析失败：$e');
  }
}

/// 数字/字符串双兼容读整数：服务端 characters 回包的 accountId 是 JSON 字符串
/// （如 "local"），characterId 是数字；GmWeb 的 FindAccountIdAsync
/// 在这里调 GetInt32() 必抛错（见 gmweb-fix-server-20261203.md §5）。
int? gmTryGetInt(Object? value) {
  if (value is int) return value;
  if (value is num) return value.toInt();
  if (value is String) return int.tryParse(value);
  return null;
}

/// 数字/字符串双兼容读字符串：字符串原样取，数字取原始文本。
String gmGetString(Object? value) {
  if (value is String) return value;
  if (value is num) return value.toString();
  return '';
}

/// 在 characters 回包里找 cid 对应的 accountId（字符串原样返回，找不到返回 null）。
/// accountId 可能是字符串 "local"，也可能是数字。
String? findAccountId(Object? charactersData, int characterId) {
  if (charactersData is! List) return null;
  for (final ch in charactersData) {
    if (ch is! Map<String, dynamic>) continue;
    final cid = gmTryGetInt(ch['characterId']);
    if (cid == characterId && ch.containsKey('accountId')) {
      return gmGetString(ch['accountId']);
    }
  }
  return null;
}

/// 拼 mail 的 grant JSON。accountId 能解析成整数就发数字（GmWeb 同款），
/// 否则发字符串（服务端 MailAsync 数字/字符串双兼容；"local" 这种账号只能发字符串）。
Map<String, dynamic> buildMailGrant(
  int characterId,
  String accountId,
  int itemId,
  int count,
  int enhance,
  String amp,
) {
  var mode = 'None';
  var attribute = 'None';
  if (enhance > 0) {
    mode = 'Reinforcement';
    if (amp.toLowerCase() != 'none') {
      mode = 'Amplification';
      attribute = amp;
    }
  }
  final accountToken = int.tryParse(accountId) != null ? accountId : '"$accountId"';
  // accountId 是数字时发裸数字、字符串时发 JSON 字符串：先拼字符串再整体解析，
  // 与 WinForms 版 BuildMailGrant 的输出一致。
  final raw =
      '{"requestId":"${_newRequestId()}","characterId":$characterId,'
      '"accountId":$accountToken,"itemId":$itemId,"count":$count,"gold":0,'
      '"text":"GM发放","mode":"$mode","level":$enhance,'
      '"attribute":"$attribute","reason":"GM tool item grant"}';
  return jsonDecode(raw) as Map<String, dynamic>;
}

String _newRequestId() {
  final now = DateTime.now().microsecondsSinceEpoch;
  return 'gm-$now';
}

/// 发放前的客户端拦截（与 WinForms 版 GrantMailAsync 同款，不发到服务端碰运气）：
/// 返回 null 表示可以通过，否则返回要显示给用户的拦截原因。
/// [isJade] 由调用方按 ItemIndex.isJade 传入，避免本纯协议层依赖物品索引。
String? validateMailGrant({
  required int itemId,
  required int count,
  required int enhance,
  required String amp,
  required bool isJade,
}) {
  if (enhance < 0 || enhance > 31) return '强化/增幅等级须为 0 到 31。';
  if (enhance > 0 &&
      amp.toLowerCase() != 'none' &&
      !{'strength', 'intelligence', 'vitality', 'spirit'}
          .contains(amp.toLowerCase())) {
    return '增幅属性只能是 Strength / Intelligence / Vitality / Spirit。';
  }
  if (enhance > 0 || amp.toLowerCase() != 'none') {
    return '强化/增幅发放暂不支持：服务端背包没有装备强化/增幅实例模型'
        '（背包只存 slot/itemId/count，邮件附件只存 itemId/count），'
        '带强化/增幅的装备发到邮箱、领取后会丢属性；'
        '请先发 +0 装备（enhance=0），等装备实例模型实现后再发强化/增幅装。';
  }
  if (isJade && count != 1) {
    return '辟邪玉一次只能发 1 个：服务端领取时要求 count=1，数量不是 1 的'
        '辟邪玉邮件领不出来（服务端 ClaimAuctionItem 要求 count=1 且 RawItem 必须有）；'
        '属性由服务端随机生成 4 条，领取后进辟邪玉背包（200 格），不在普通背包。';
  }
  return null;
}
