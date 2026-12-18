// auction.json 的读写 + 定价规则（与 WinForms 版 AuctionStore 同款）。
// 读写都走整文件 JSON，只改 Listings 和 NextId，
// 其他字段（Bids/History/机器人池子）原样保留。
// 写文件前调用方必须先确认服务端已停（程序里会提示），不要在服务端运行时硬写。
import 'dart:convert';
import 'dart:io';
import 'dart:isolate';

import 'item_index.dart' show isJade;

class AuctionListing {
  final int id;
  final int sellerCharId;
  final String sellerAccount;
  final String sellerName;
  final int itemId;
  final int count;
  final int unitPrice;
  final int totalPrice;
  final int level;
  final int rarity;
  final bool isConsignment;
  final int consignDir;
  final int goldAmount;
  final int ceraAmount;
  final bool isBot;
  final int listedAt;
  final int expiresAt;
  final int topBidPrice;
  final int topBidderCharId;
  final String topBidderAccount;

  /// 物品实例原始字节（只有辟邪玉用：153 字节 raw，4 条随机属性；
  /// JSON 里按 base64 读写，与服务端 AuctionListing.RawItem 同格式）。
  /// 2026-12-04 补：手动上架的新单 RawItem 为 null，服务端在序列化/购买时
  /// 现生成；已有挂单的 RawItem 保存时原样保留，不会把已挂辟邪玉的属性洗掉。
  final List<int>? rawItem;

  const AuctionListing({
    required this.id,
    this.sellerCharId = 0,
    this.sellerAccount = '',
    this.sellerName = '',
    required this.itemId,
    required this.count,
    required this.unitPrice,
    required this.totalPrice,
    this.level = 100,
    this.rarity = 2,
    this.isConsignment = false,
    this.consignDir = 0,
    this.goldAmount = 0,
    this.ceraAmount = 0,
    this.isBot = false,
    required this.listedAt,
    required this.expiresAt,
    this.topBidPrice = 0,
    this.topBidderCharId = 0,
    this.topBidderAccount = '',
    this.rawItem,
  });

  factory AuctionListing.fromJson(Map<String, dynamic> json) {
    int asInt(Object? v) {
      if (v is int) return v;
      if (v is num) return v.toInt();
      return 0;
    }

    String asString(Object? v) => v?.toString() ?? '';
    bool asBool(Object? v) => v == true;
    List<int>? raw;
    final r = json['rawItem'] ?? json['RawItem'];
    if (r is String && r.isNotEmpty) {
      try {
        raw = base64Decode(r);
      } catch (_) {
        raw = null;
      }
    } else if (r is List) {
      raw = r.whereType<int>().toList();
    }
    return AuctionListing(
      id: asInt(json['id'] ?? json['Id']),
      sellerCharId: asInt(json['sellerCharId'] ?? json['SellerCharId']),
      sellerAccount: asString(json['sellerAccount'] ?? json['SellerAccount']),
      sellerName: asString(json['sellerName'] ?? json['SellerName']),
      itemId: asInt(json['itemId'] ?? json['ItemId']),
      count: asInt(json['count'] ?? json['Count']),
      unitPrice: asInt(json['unitPrice'] ?? json['UnitPrice']),
      totalPrice: asInt(json['totalPrice'] ?? json['TotalPrice']),
      level: asInt(json['level'] ?? json['Level']),
      rarity: asInt(json['rarity'] ?? json['Rarity']),
      isConsignment: asBool(json['isConsignment'] ?? json['IsConsignment']),
      consignDir: asInt(json['consignDir'] ?? json['ConsignDir']),
      goldAmount: asInt(json['goldAmount'] ?? json['GoldAmount']),
      ceraAmount: asInt(json['ceraAmount'] ?? json['CeraAmount']),
      isBot: asBool(json['isBot'] ?? json['IsBot']),
      listedAt: asInt(json['listedAt'] ?? json['ListedAt']),
      expiresAt: asInt(json['expiresAt'] ?? json['ExpiresAt']),
      topBidPrice: asInt(json['topBidPrice'] ?? json['TopBidPrice']),
      topBidderCharId: asInt(
        json['topBidderCharId'] ?? json['TopBidderCharId'],
      ),
      topBidderAccount: asString(
        json['topBidderAccount'] ?? json['TopBidderAccount'],
      ),
      rawItem: raw,
    );
  }

  Map<String, dynamic> toJson() {
    final m = <String, dynamic>{
      'id': id,
      'sellerCharId': sellerCharId,
      'sellerAccount': sellerAccount,
      'sellerName': sellerName,
      'itemId': itemId,
      'count': count,
      'unitPrice': unitPrice,
      'totalPrice': totalPrice,
      'level': level,
      'rarity': rarity,
      'isConsignment': isConsignment,
      'consignDir': consignDir,
      'goldAmount': goldAmount,
      'ceraAmount': ceraAmount,
      'isBot': isBot,
      'listedAt': listedAt,
      'expiresAt': expiresAt,
      'topBidPrice': topBidPrice,
      'topBidderCharId': topBidderCharId,
      'topBidderAccount': topBidderAccount,
    };
    if (rawItem != null) m['rawItem'] = base64Encode(rawItem!);
    return m;
  }

  String get expiresText {
    final left = DateTime.fromMillisecondsSinceEpoch(
      expiresAt * 1000,
    ).difference(DateTime.now());
    if (left.inSeconds <= 0) return '已过期';
    return '剩余 ${left.inHours} 小时 ${left.inMinutes % 60} 分';
  }
}

const List<String> rarityNames = ['普通', '高级', '稀有', '神器', '史诗', '传说'];

String rarityName(int r) =>
    r >= 0 && r < rarityNames.length ? rarityNames[r] : '稀有度$r';

/// 读 auction.json，返回（挂单列表，下一个 Id）。文件不存在或坏了返回空列表。
/// 同步版（单测/兼容用）；界面用 [loadAuctionAsync]，不要在 UI 线程上同步解析。
({List<AuctionListing> listings, int nextId}) loadAuction(String path) =>
    parseAuctionFile(path);

/// 后台解析入口（Isolate.run 用）：读文件 + 解析。
/// 之前 initState / 每次刷新都在 UI 线程上同步解析（实测 10,475 条约 64ms，
/// 且每次刷新都堵一次）。
({List<AuctionListing> listings, int nextId}) parseAuctionFile(String path) {
  final list = <AuctionListing>[];
  var nextId = 1;
  try {
    final f = File(path);
    if (!f.existsSync()) return (listings: list, nextId: nextId);
    final root = jsonDecode(f.readAsStringSync());
    if (root is! Map<String, dynamic>) return (listings: list, nextId: nextId);
    nextId = (root['NextId'] as num?)?.toInt() ?? 1;
    final arr = root['Listings'];
    if (arr is List) {
      for (final n in arr) {
        if (n is Map<String, dynamic>) {
          list.add(AuctionListing.fromJson(n));
        }
      }
    }
  } catch (_) {
    // 读坏了就当空。
  }
  return (listings: list, nextId: nextId);
}

/// 异步读 auction.json：解析放后台 Isolate，UI 线程只等结果。
Future<({List<AuctionListing> listings, int nextId})> loadAuctionAsync(
  String path,
) => Isolate.run(() => parseAuctionFile(path));

/// 纯函数：过滤 + 按 id 倒序（2026-12-04 滚动卡死修复）。
/// 调用方缓存结果，只有输入（挂单/搜索词/分类）变了才重算；
/// 之前是 getter，每次 build() 都拷贝 + 排序 10,475 条，
/// 且分类过滤每次都要全量扫 304,143 件物品重建 id 集合（实测约 37ms）。
/// kind 映射与旧版 _filteredListings 完全一致（材料/消耗品/任务物品都按 stackable 算）。
List<AuctionListing> filterListings(
  List<AuctionListing> all,
  String query,
  String kindFilter,
  Map<String, Set<int>> idsByKind,
) {
  var rows = all;
  final q = query.trim();
  if (q.isNotEmpty) {
    rows = rows
        .where(
          (l) => l.itemId.toString().contains(q) || l.sellerName.contains(q),
        )
        .toList();
  }
  if (kindFilter != '全部分类') {
    final kindEn = switch (kindFilter) {
      '装备' => 'equipment',
      '材料' => 'stackable',
      '消耗品' => 'stackable',
      '任务物品' => 'stackable',
      '宠物' => 'creature',
      '皮肤' => 'skin',
      _ => '',
    };
    if (kindEn.isNotEmpty) {
      final ids = idsByKind[kindEn] ?? const <int>{};
      rows = rows.where((l) => ids.contains(l.itemId)).toList();
    }
  }
  rows = [...rows]..sort((a, b) => b.id.compareTo(a.id));
  return rows;
}

/// 整文件回写：只替换 Listings 和 NextId，其余字段原样保留。
void saveAuction(
  String path,
  List<AuctionListing> listings,
  int nextId,
) {
  Map<String, dynamic> root;
  try {
    final f = File(path);
    if (f.existsSync()) {
      final parsed = jsonDecode(f.readAsStringSync());
      root = parsed is Map<String, dynamic>
          ? Map<String, dynamic>.from(parsed)
          : <String, dynamic>{};
    } else {
      root = <String, dynamic>{};
    }
  } catch (_) {
    root = <String, dynamic>{};
  }
  root['NextId'] = nextId;
  root['Listings'] = listings.map((l) => l.toJson()).toList();
  File(path).writeAsStringSync(
    const JsonEncoder.withIndent('  ').convert(root),
  );
}

int nowUnix() => DateTime.now().toUtc().millisecondsSinceEpoch ~/ 1000;

/// 手动上架一条新挂单（卖家 = GM手动上架）。调用方负责先停服、再 Save。
/// RawItem 为 null：普通物品不需要；辟邪玉由服务端在序列化/购买时现生成随机 raw
/// （JadeInventory.Create，4 条随机属性），手动上架不用、也不应自己编 raw。
AuctionListing newManualListing(
  int nextId,
  int itemId,
  int count,
  int unitPrice,
  int level,
  int rarity,
  int hours,
) {
  final now = nowUnix();
  return AuctionListing(
    id: nextId,
    sellerCharId: 0,
    sellerAccount: '',
    sellerName: 'GM手动上架',
    itemId: itemId,
    count: count,
    unitPrice: unitPrice,
    totalPrice: unitPrice * count,
    level: level,
    rarity: rarity,
    listedAt: now,
    expiresAt: now + hours * 3600,
  );
}

// ---- 定价规则（用户 2026-12-03 定） ----

/// 小晶块固定价：无色 100、白 200、红 400、蓝 800、黑 1600。不是小晶块返回 null。
int? crystalPrice(int itemId) {
  switch (itemId) {
    case 3037:
      return 100; // 无色小晶块
    case 3034:
      return 200; // 白色小晶块
    case 3035:
      return 400; // 红色小晶块
    case 3036:
      return 800; // 蓝色小晶块
    case 3033:
      return 1600; // 黑色小晶块
    default:
      return null;
  }
}

/// 时装礼盒固定价 200,000,000。判断：名字含“时装”且是盒子类。
/// （WinForms 版同款：名字含“时装”即判为时装礼盒。）
bool isFashionBox(String itemName) =>
    itemName.trim().isNotEmpty && itemName.contains('时装');

const int fashionBoxPrice = 200000000;

/// 参考价：小晶块取固定价；时装礼盒取 2 亿；否则取当前同物品挂单的中位单价；
/// 都没有返回 null。
int? referencePrice(
  int itemId,
  String itemName,
  List<AuctionListing> current,
) {
  final c = crystalPrice(itemId);
  if (c != null) return c;
  if (isFashionBox(itemName)) return fashionBoxPrice;
  final same =
      current.where((l) => l.itemId == itemId).map((l) => l.unitPrice).toList()
        ..sort();
  if (same.isEmpty) return null;
  return same[same.length ~/ 2];
}

/// 2 亿校验：只有时装礼盒能是 2 亿，其他道具报警告
/// （用户原话：只有时装礼盒是这个价格，其他的不要）。
String? priceWarning(int unitPrice, String itemName) {
  if (unitPrice == fashionBoxPrice && !isFashionBox(itemName)) {
    return '只有时装礼盒是 200,000,000 金，这个道具不是时装礼盒，请改价。';
  }
  return null;
}

/// 辟邪玉上架数量校验（2026-12-04 Codex 适配）：拍卖行购买要求辟邪玉 count=1
/// （服务端 jade-buy-count：wantCount!=1 或挂单 Count!=1 直接 Fail(20)），
/// 数量不是 1 的辟邪玉挂单买不了；领取时也要求 count=1。不是辟邪玉返回 null。
String? jadeCountError(int itemId, int count) => isJade(itemId) && count != 1
    ? '辟邪玉一次只能上架 1 个：拍卖行购买要求 count=1（jade-buy-count），'
        '数量不是 1 的辟邪玉挂单买不了；属性由服务端随机生成 4 条，'
        '买家领取后进辟邪玉背包。'
    : null;

const double feeRate = 0.05; // 手续费 5%
int auctionFee(int total) => (total * feeRate).round();
int auctionNet(int total) => total - auctionFee(total);
