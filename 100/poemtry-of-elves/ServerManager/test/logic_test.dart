// 纯逻辑单测（Linux 上可跑）：管道名/帧编解码、定价、挂单读写、索引搜索、
// 发放拦截、GM 客户端流程（假传输）。
// 对标 WinForms 版 tests/LogicTest（94 项）：这里覆盖同样的纯逻辑；
// GUI 本身、命名管道真连通、Windows 编译只能在 Windows 上验证（见 README）。
import 'dart:convert';
import 'dart:io';
import 'dart:isolate';

import 'package:flutter_test/flutter_test.dart';
import 'package:server_manager/services/activity_store.dart';
import 'package:server_manager/services/app_config.dart';
import 'package:server_manager/services/auction_store.dart';
import 'package:server_manager/services/dungeon_counts_store.dart';
import 'package:server_manager/services/gm_client.dart';
import 'package:server_manager/services/gm_pipe.dart';
import 'package:server_manager/services/gm_protocol.dart';
import 'package:server_manager/services/item_index.dart';
import 'package:server_manager/services/server_process.dart';

class FakeTransport implements GmPipeTransport {
  final Map<String, GmResult> canned;
  final List<String> seenOperations = [];

  FakeTransport(this.canned);

  @override
  Future<bool> probe(String storeJsonPath, {int timeoutSeconds = 2}) async =>
      true;

  @override
  Future<GmResult> call(
    String storeJsonPath,
    String operation,
    Object? payload, {
    int timeoutSeconds = 10,
  }) async {
    seenOperations.add(operation);
    return canned[operation] ?? GmResult.fail('没有预设的 fake 回包');
  }
}

void main() {
  group('管道名（与 GmWeb / WinForms 版一致）', () {
    test('大写 + SHA256 + 前 24 个 hex（Python 交叉验证过）', () {
      expect(
        gmPipeName('/tmp/teststore/store.json'),
        'DNF100-GM-6758B5761941B17B918AE8E7',
      );
    });

    test('大小写路径算出同一个管道名', () {
      expect(
        gmPipeName(r'D:\FreshRoot\state\store.json'),
        gmPipeName(r'd:\freshroot\STATE\STORE.JSON'),
      );
    });
  });

  // 2026-12-04 用户实测：发邮件失败报“找不到 GM 管道”，其实服务端一直在跑。
  // 根因是服务端单实例管道在两次监听之间有个短暂空档，CreateFile 拿到
  // 错误 2（文件不存在）；旧代码只在错误 231（管道忙）时重试。
  group('GM 管道连接重试', () {
    test('231（管道忙）和 2（暂时不存在）都重试', () {
      expect(gmShouldRetryConnect(231), isTrue);
      expect(gmShouldRetryConnect(2), isTrue);
    });

    test('其他错误不重试（权限不足 5、路径不存在 3）', () {
      expect(gmShouldRetryConnect(5), isFalse);
      expect(gmShouldRetryConnect(3), isFalse);
      expect(gmShouldRetryConnect(0), isFalse);
    });
  });

  group('请求帧 / 回复解析', () {
    test('帧 = 4 字节 LE 长度 + UTF-8 JSON', () {
      final frame = buildGmRequestFrame('status', {});
      final len = frame[0] |
          (frame[1] << 8) |
          (frame[2] << 16) |
          (frame[3] << 24);
      expect(len, frame.length - 4);
      final body = jsonDecode(utf8.decode(frame.sublist(4)));
      expect(body['operation'], 'status');
    });

    test('成功回包解析', () {
      final r = parseGmResponse(
        utf8.encode('{"success":true,"data":{"online":3},"error":""}'),
      );
      expect(r.success, isTrue);
      expect((r.data as Map)['online'], 3);
    });

    test('失败回包解析 + result 兼容字段', () {
      final r = parseGmResponse(
        utf8.encode('{"success":false,"result":[1],"error":"nope"}'),
      );
      expect(r.success, isFalse);
      expect(r.error, 'nope');
      expect(r.data, [1]);
    });

    test('非法 JSON 不抛错', () {
      expect(parseGmResponse(utf8.encode('not json')).success, isFalse);
    });
  });

  group('数字/字符串双兼容', () {
    test('accountId 字符串 "local" 能找到', () {
      final data = [
        {'characterId': 5, 'accountId': 'local', 'name': 'test4'},
        {'characterId': 6, 'accountId': 123, 'name': 'test1'},
      ];
      expect(findAccountId(data, 5), 'local');
      expect(findAccountId(data, 6), '123');
      expect(findAccountId(data, 99), isNull);
    });

    test('buildMailGrant：数字账号发裸数字，字符串账号发字符串', () {
      final numGrant = buildMailGrant(5, '123', 3037, 10, 0, 'None');
      expect(numGrant['accountId'], 123);
      final strGrant = buildMailGrant(5, 'local', 3037, 10, 0, 'None');
      expect(strGrant['accountId'], 'local');
      expect(strGrant['mode'], 'None');
      expect(strGrant['gold'], 0);
    });
  });

  group('发放拦截（不发到服务端碰运气）', () {
    test('enhance=32 被拒', () {
      expect(
        validateMailGrant(
          itemId: 3037,
          count: 100,
          enhance: 32,
          amp: 'None',
          isJade: false,
        ),
        contains('0 到 31'),
      );
    });

    test('增幅属性非法被拒', () {
      expect(
        validateMailGrant(
          itemId: 3037,
          count: 100,
          enhance: 10,
          amp: 'Fire',
          isJade: false,
        ),
        contains('增幅属性'),
      );
    });

    test('非零强化/增幅被拒（无存储字段）', () {
      expect(
        validateMailGrant(
          itemId: 3037,
          count: 1,
          enhance: 10,
          amp: 'None',
          isJade: false,
        ),
        contains('暂不支持'),
      );
    });

    test('辟邪玉数量不是 1 被拒', () {
      expect(
        validateMailGrant(
          itemId: 400410174,
          count: 2,
          enhance: 0,
          amp: 'None',
          isJade: true,
        ),
        contains('一次只能发 1 个'),
      );
      expect(
        validateMailGrant(
          itemId: 400410174,
          count: 1,
          enhance: 0,
          amp: 'None',
          isJade: true,
        ),
        isNull,
      );
    });
  });

  group('GmClient 发放流程（假传输）', () {
    test('先查 characters 再发 mail', () async {
      final transport = FakeTransport({
        'characters': GmResult.ok([
          {'characterId': 5, 'accountId': 'local', 'name': 'test4'},
        ]),
        'mail': GmResult.ok({'mailId': 1}),
      });
      final client = GmClient(
        '/tmp/teststore/store.json',
        transport: transport,
      );
      final r = await client.grantMail(
        characterId: 5,
        itemId: 3037,
        count: 10,
        enhance: 0,
        amp: 'None',
        isJade: false,
      );
      expect(r.success, isTrue);
      expect(transport.seenOperations, ['characters', 'mail']);
    });

    test('找不到 cid 时不发 mail', () async {
      final transport = FakeTransport({
        'characters': GmResult.ok([
          {'characterId': 5, 'accountId': 'local', 'name': 'test4'},
        ]),
      });
      final client = GmClient(
        '/tmp/teststore/store.json',
        transport: transport,
      );
      final r = await client.grantMail(
        characterId: 99,
        itemId: 3037,
        count: 10,
        enhance: 0,
        amp: 'None',
        isJade: false,
      );
      expect(r.success, isFalse);
      expect(transport.seenOperations, ['characters']);
    });
  });

  group('定价规则', () {
    test('小晶块固定价', () {
      expect(crystalPrice(3037), 100);
      expect(crystalPrice(3034), 200);
      expect(crystalPrice(3035), 400);
      expect(crystalPrice(3036), 800);
      expect(crystalPrice(3033), 1600);
      expect(crystalPrice(3051), isNull);
    });

    test('时装礼盒 2 亿 + 2 亿校验', () {
      expect(isFashionBox('稀有时装自选礼盒'), isTrue);
      expect(isFashionBox('无色小晶块'), isFalse);
      expect(
        referencePrice(200000001, '稀有时装自选礼盒', []),
        fashionBoxPrice,
      );
      expect(
        priceWarning(200000000, '无色小晶块'),
        contains('只有时装礼盒'),
      );
      expect(priceWarning(200000000, '稀有时装自选礼盒'), isNull);
    });

    test('参考价取同物品挂单中位价', () {
      final listings = [100, 200, 300]
          .map(
            (p) => newManualListing(1, 3051, 1, p, 100, 2, 24),
          )
          .toList();
      expect(referencePrice(3051, '破旧的布片', listings), 200);
      expect(referencePrice(9999, '不存在', listings), isNull);
      expect(referencePrice(3037, '无色小晶块', listings), 100);
    });

    test('手续费 5% + 到手', () {
      expect(auctionFee(1000000), 50000);
      expect(auctionNet(1000000), 950000);
    });

    test('辟邪玉上架数量校验', () {
      expect(jadeCountError(400410174, 2), contains('一次只能上架 1 个'));
      expect(jadeCountError(400410174, 1), isNull);
      expect(jadeCountError(3037, 99), isNull);
    });
  });

  group('auction.json 读写', () {
    test('回写只改 Listings/NextId，其他字段原样保留；RawItem 不丢', () async {
      final dir = await Directory.systemTemp.createTemp('sm-auction-test');
      try {
        final path = '${dir.path}/auction.json';
        final raw = List<int>.generate(153, (i) => i % 256);
        final root = {
          'NextId': 5,
          'Bids': [
            {'id': 1},
          ],
          'RobotPool': 'keep-me',
          'Listings': [
            {
              'id': 4,
              'sellerName': '机器人',
              'itemId': 400410174,
              'count': 1,
              'unitPrice': 1000,
              'totalPrice': 1000,
              'level': 100,
              'rarity': 4,
              'isBot': true,
              'listedAt': 1000,
              'expiresAt': 2000,
              'rawItem': base64Encode(raw),
            },
          ],
        };
        File(path).writeAsStringSync(jsonEncode(root));
        final loaded = loadAuction(path);
        expect(loaded.listings.length, 1);
        expect(loaded.nextId, 5);
        expect(loaded.listings.first.rawItem, raw);
        expect(loaded.listings.first.isBot, isTrue);

        final added = newManualListing(5, 3037, 10, 100, 100, 2, 24);
        saveAuction(path, [...loaded.listings, added], 6);
        final again = jsonDecode(File(path).readAsStringSync());
        expect(again['Bids'], [
          {'id': 1},
        ]);
        expect(again['RobotPool'], 'keep-me');
        expect(again['NextId'], 6);
        expect((again['Listings'] as List).length, 2);
        final reloaded = loadAuction(path);
        expect(reloaded.listings.first.rawItem, raw);
      } finally {
        await dir.delete(recursive: true);
      }
    });

    test('文件不存在返回空列表', () {
      final loaded = loadAuction('/tmp/definitely-not-there-auction.json');
      expect(loaded.listings, isEmpty);
      expect(loaded.nextId, 1);
    });
  });

  group('物品/任务索引', () {
    final items = [
      const ItemEntry(id: 3037, name: '无色小晶块', kind: 'stackable'),
      const ItemEntry(id: 3033, name: '黑色小晶块', kind: 'stackable'),
      const ItemEntry(id: 400410174, name: '史诗辟邪玉', kind: 'equipment'),
      const ItemEntry(id: 400410181, name: '史诗辟邪玉', kind: 'equipment'),
      const ItemEntry(id: 3051, name: '破旧的布片', kind: 'stackable'),
    ];

    test('搜“辟邪玉”把 4 个真史诗辟邪玉都带上', () {
      final res = searchItems(items, '辟邪玉', '');
      expect(res.map((e) => e.id), containsAll([400410174, 400410181]));
    });

    test('编号容错 itemId= / id: / 纯数字', () {
      expect(searchItems(items, 'itemId=3037', '').first.id, 3037);
      expect(searchItems(items, 'id:3033', '').first.id, 3033);
      expect(searchItems(items, '3051', '').first.id, 3051);
    });

    test('Kind 推导：avatar 优先于 equipment', () {
      expect(
        deriveKind(
          const ItemEntry(
            id: 1,
            name: '',
            kind: '',
            path: 'equipment/character/common/avatar/hat.equ',
          ),
        ),
        'skin',
      );
      expect(
        deriveKind(
          const ItemEntry(
            id: 2,
            name: '',
            kind: '',
            path: 'equipment/sword/test.equ',
          ),
        ),
        'equipment',
      );
      expect(
        deriveKind(
          const ItemEntry(id: 3, name: '', kind: '', type: '`[odd]` 16'),
        ),
        '',
      );
    });

    test('任务分类：名字优先于等级', () {
      expect(
        questCategory(const QuestEntry(id: 1, name: '林纳斯的请求', grade: 'epic')),
        '主线',
      );
      expect(
        questCategory(const QuestEntry(id: 2, name: '觉醒：剑圣', grade: 'epic')),
        '觉醒',
      );
      expect(
        questCategory(const QuestEntry(id: 3, name: '副职业：分解师')),
        '副职业',
      );
      expect(
        questCategory(const QuestEntry(id: 4, name: '收集材料', grade: 'normal')),
        '支线',
      );
      expect(
        questCategory(const QuestEntry(id: 5, name: '神秘任务')),
        '其他',
      );
    });
  });

  group('拍卖行滚动卡死修复（2026-12-04）', () {
    const items = [
      ItemEntry(id: 3037, name: '无色小晶块', kind: 'stackable'),
      ItemEntry(id: 3051, name: '破旧的布片', kind: 'stackable'),
      ItemEntry(id: 1001, name: '测试短剑', kind: 'equipment'),
      ItemEntry(id: 1002, name: '测试皮甲', kind: 'equipment'),
      ItemEntry(id: 400410174, name: '史诗辟邪玉', kind: 'equipment'),
    ];

    AuctionListing mk(int id, int itemId, String seller) => AuctionListing(
          id: id,
          sellerName: seller,
          itemId: itemId,
          count: 1,
          unitPrice: 100,
          totalPrice: 100,
          listedAt: 1000,
          expiresAt: 2000,
        );

    test('buildItemsById：O(1) 查，重复 id 留第一个，查不到返回 null', () {
      final byId = buildItemsById([
        ...items,
        const ItemEntry(id: 3037, name: '重复的无色', kind: 'stackable'),
      ]);
      expect(byId[3037]?.name, '无色小晶块');
      expect(byId[1001]?.name, '测试短剑');
      expect(byId[9999], isNull);
      expect(byId.length, items.length);
    });

    test('buildIdsByKind：按 kind 分组', () {
      final byKind = buildIdsByKind(items);
      expect(byKind['equipment'], {1001, 1002, 400410174});
      expect(byKind['stackable'], {3037, 3051});
      expect(byKind['creature'], isNull);
    });

    test('filterListings：不过滤时全部按 id 倒序，且不改原列表', () {
      final all = [mk(3, 3037, 'a'), mk(1, 3051, 'b'), mk(2, 1001, 'c')];
      final res = filterListings(all, '', '全部分类', buildIdsByKind(items));
      expect(res.map((l) => l.id).toList(), [3, 2, 1]);
      expect(all.map((l) => l.id).toList(), [3, 1, 2]); // 原列表不动
    });

    test('filterListings：按编号/卖家搜', () {
      final all = [
        mk(1, 3037, '机器人'),
        mk(2, 3051, 'GM手动上架'),
        mk(3, 3037, 'test4'),
      ];
      final byKind = buildIdsByKind(items);
      expect(
        filterListings(all, '3037', '全部分类', byKind).map((l) => l.id),
        [3, 1],
      );
      expect(
        filterListings(all, '机器人', '全部分类', byKind).map((l) => l.id),
        [1],
      );
      expect(filterListings(all, '不存在', '全部分类', byKind), isEmpty);
    });

    test('filterListings：分类过滤走 kind→id 集合', () {
      final all = [mk(1, 3037, 'a'), mk(2, 1001, 'b'), mk(3, 3051, 'c')];
      final byKind = buildIdsByKind(items);
      expect(
        filterListings(all, '', '装备', byKind).map((l) => l.id),
        [2],
      );
      expect(
        filterListings(all, '', '材料', byKind).map((l) => l.id),
        [3, 1],
      );
      expect(
        filterListings(all, '', '宠物', byKind),
        isEmpty,
      );
    });

    test('parseItemsFile：解析 live 格式；Isolate 里跑同一函数结果一致', () async {
      final dir = await Directory.systemTemp.createTemp('sm-items-test');
      try {
        final path = '${dir.path}/items.json';
        File(path).writeAsStringSync(jsonEncode({
          'count': 2,
          'items': [
            {'id': 3037, 'name': '无色小晶块', 'kind': 'stackable'},
            {'id': 1001, 'name': '测试短剑', 'kind': 'equipment'},
          ],
        }));
        final parsed = parseItemsFile(path);
        expect(parsed.map((e) => e.id).toList(), [3037, 1001]);
        final viaIsolate = await Isolate.run(() => parseItemsFile(path));
        expect(viaIsolate.map((e) => e.id).toList(), [3037, 1001]);
      } finally {
        await dir.delete(recursive: true);
      }
    });

    test('parseAuctionFile / loadAuctionAsync：500 条文件同步与后台结果一致',
        () async {
      final dir = await Directory.systemTemp.createTemp('sm-auction-test2');
      try {
        final path = '${dir.path}/auction.json';
        final root = {
          'NextId': 501,
          'Bids': [],
          'Listings': [
            for (var i = 1; i <= 500; i++)
              {
                'id': i,
                'sellerName': i.isEven ? '机器人' : 'test4',
                'itemId': 3037 + (i % 5),
                'count': 1,
                'unitPrice': 100 + i,
                'totalPrice': 100 + i,
                'listedAt': 1000,
                'expiresAt': 2000,
                'isBot': i.isEven,
              },
          ],
        };
        File(path).writeAsStringSync(jsonEncode(root));
        final sync = parseAuctionFile(path);
        expect(sync.listings.length, 500);
        expect(sync.nextId, 501);
        final async = await loadAuctionAsync(path);
        expect(async.listings.length, 500);
        expect(async.nextId, 501);
        expect(
          async.listings.map((l) => l.id).toList(),
          sync.listings.map((l) => l.id).toList(),
        );
      } finally {
        await dir.delete(recursive: true);
      }
    });
  });

  group('活动管理（2026-12-04：activities.json 开关，427 缝纫机）', () {
    test('fromJson：PascalCase 和 camelCase 的键都认', () {
      final a = ActivitySnapshot.fromJson({
        'Revision': 5,
        'MasterEnabled': true,
        'Events': [
          {
            'Id': 427,
            'Name': '奇迹缝纫机',
            'Enabled': false,
            'StartUtc': null,
            'EndUtc': null,
          },
          {'id': 2520, 'name': '阿拉德探险记', 'enabled': true},
        ],
      });
      expect(a.revision, 5);
      expect(a.masterEnabled, isTrue);
      expect(a.events.length, 2);
      expect(a.events.first.id, 427);
      expect(a.events.first.name, '奇迹缝纫机');
      expect(a.events.first.enabled, isFalse);
      expect(a.events.last.id, 2520);
      expect(a.events.last.enabled, isTrue);
    });

    test('toChangeJson：只发 id/name/enabled（camelCase，不带日期）', () {
      const e = ActivityEntry(id: 427, name: '奇迹缝纫机', enabled: true);
      expect(
        e.toChangeJson(),
        {'id': 427, 'name': '奇迹缝纫机', 'enabled': true},
      );
      expect(e.copyWith(enabled: false).enabled, isFalse);
      expect(e.enabled, isTrue); // 原对象不动
    });

    test('loadFromFile + saveToFile：读、改 427、版本号 +1、备份、其他活动原样', () async {
      final dir = await Directory.systemTemp.createTemp('sm-activity-test');
      try {
        final path = '${dir.path}/activities.json';
        File(path).writeAsStringSync(jsonEncode({
          'Revision': 5,
          'MasterEnabled': true,
          'Events': [
            {
              'Id': 368,
              'Name': '升级加速作战',
              'Enabled': true,
              'StartUtc': null,
              'EndUtc': null,
            },
            {
              'Id': 427,
              'Name': '奇迹缝纫机',
              'Enabled': false,
              'StartUtc': null,
              'EndUtc': null,
            },
          ],
        }));
        final loaded = ActivityStore.loadFromFile(path);
        expect(loaded.error, isNull);
        expect(loaded.snapshot!.revision, 5);
        expect(loaded.snapshot!.masterEnabled, isTrue);
        expect(loaded.snapshot!.events.length, 2);

        final next = ActivitySnapshot(
          revision: loaded.snapshot!.revision,
          masterEnabled: loaded.snapshot!.masterEnabled,
          events: loaded.snapshot!.events
              .map(
                (e) => e.id == 427 ? e.copyWith(enabled: true) : e,
              )
              .toList(),
        );
        final saved = ActivityStore.saveToFile(path, next);
        expect(saved.ok, isTrue);
        expect(saved.message, contains('5 → 6'));

        final after = ActivityStore.loadFromFile(path);
        expect(after.snapshot!.revision, 6);
        expect(
          after.snapshot!.events
              .firstWhere((e) => e.id == 427)
              .enabled,
          isTrue,
        );
        expect(
          after.snapshot!.events
              .firstWhere((e) => e.id == 368)
              .enabled,
          isTrue,
        );
        // 备份文件存在且是改之前的内容（Revision 5、427 关）。
        final backups = dir
            .listSync()
            .where((e) => e.path.contains('activities.json.bak-'))
            .toList();
        expect(backups.length, 1);
        final bak = jsonDecode(File(backups.first.path).readAsStringSync());
        expect(bak['Revision'], 5);
        expect(
          (bak['Events'] as List).firstWhere((e) => e['Id'] == 427)['Enabled'],
          isFalse,
        );
      } finally {
        await dir.delete(recursive: true);
      }
    });

    test('loadFromFile：文件不存在 / 非对象时返回 error', () {
      final missing = ActivityStore.loadFromFile('/tmp/nope-activities.json');
      expect(missing.error, isNotNull);
      expect(missing.snapshot, isNull);
    });

    test('saveToFile：文件不存在时什么都不改', () async {
      final dir = await Directory.systemTemp.createTemp('sm-activity-test2');
      try {
        final r = ActivityStore.saveToFile(
          '${dir.path}/nope.json',
          const ActivitySnapshot(revision: 1, masterEnabled: true, events: []),
        );
        expect(r.ok, isFalse);
      } finally {
        await dir.delete(recursive: true);
      }
    });
  });

  group('副本次数（2026-12-04：洞察之眼 / 魔界大战，全服增加）', () {
    // 2026-12-04 是周五，2026-12-03 是周四。
    test('dayKey：中国 06:00 分界（06:00 前算前一天）', () {
      // 2026-12-04 21:00 中国时间 = 13:00 UTC。
      expect(
        DungeonCountsStore.dayKey(DateTime.utc(2026, 12, 4, 13)),
        '20261204',
      );
      // 2026-12-05 03:00 中国时间 = 2026-12-04 19:00 UTC，06:00 前算 12-04。
      expect(
        DungeonCountsStore.dayKey(DateTime.utc(2026, 12, 4, 19)),
        '20261204',
      );
      // 2026-12-05 06:00 中国时间 = 2026-12-04 22:00 UTC，算 12-05。
      expect(
        DungeonCountsStore.dayKey(DateTime.utc(2026, 12, 4, 22)),
        '20261205',
      );
    });

    test('weekKey：周四 06:00 分界（周四 06:00 前算上周）', () {
      // 2026-12-04 周五 21:00 中国时间 → 本周四 2026-12-03。
      expect(
        DungeonCountsStore.weekKey(DateTime.utc(2026, 12, 4, 13)),
        '20261203',
      );
      // 2026-12-03 周四 03:00 中国时间（06:00 前）→ 上周四 2026-11-26。
      expect(
        DungeonCountsStore.weekKey(DateTime.utc(2026, 12, 2, 19)),
        '20261126',
      );
      // 2026-12-03 周四 07:00 中国时间（06:00 后）→ 本周四 2026-12-03。
      expect(
        DungeonCountsStore.weekKey(DateTime.utc(2026, 12, 2, 23)),
        '20261203',
      );
    });

    test('load + applyToAll：读数、归零、全服加、备份、其他字段原样保留', () async {
      final dir = await Directory.systemTemp.createTemp('sm-counts-test');
      try {
        final path = '${dir.path}/store.json';
        final day = DungeonCountsStore.dayKey();
        final week = DungeonCountsStore.weekKey();
        final root = {
          'Accounts': [
            {'Id': 'local'},
          ],
          'NextCharId': 10,
          'Characters': [
            {
              'Id': 5,
              'AccountId': 'local',
              'Slot': 0,
              'Name': 'test4',
              'Level': 100,
              'Job': 37,
              'StateJson': jsonEncode({
                'gold': 99350115,
                'oculus_daily': 1,
                'oculus_weekly': 1,
                'oculus_reward_weekly': 1,
                'dungeon_counts_day': day,
                'dungeon_counts_week': week,
              }),
            },
            {
              'Id': 4,
              'AccountId': 'local',
              'Slot': 1,
              'Name': 'test1',
              'Level': 1,
              'Job': 0,
              'StateJson': jsonEncode({'gold': 0}),
            },
          ],
        };
        File(path).writeAsStringSync(jsonEncode(root));

        final loaded = DungeonCountsStore.load(path);
        expect(loaded.error, isNull);
        expect(loaded.rows.length, 2);
        final test4 = loaded.rows.firstWhere((r) => r.characterId == 5);
        expect(test4.oculusDaily, 1);
        expect(test4.oculusWeekly, 1);
        expect(test4.oculusRewardWeekly, 1);
        expect(test4.fiendDaily, 0);
        final test1 = loaded.rows.firstWhere((r) => r.characterId == 4);
        expect(test1.oculusDaily, 0);

        final applied = DungeonCountsStore.applyToAll(
          path,
          const DungeonCountDelta(oculusDaily: 1, fiendWeekly: 2),
        );
        expect(applied.ok, isTrue);
        expect(applied.message, contains('2 个角色'));

        final after = DungeonCountsStore.load(path);
        final t4 = after.rows.firstWhere((r) => r.characterId == 5);
        expect(t4.oculusDaily, 2);
        expect(t4.fiendWeekly, 2);
        final t1 = after.rows.firstWhere((r) => r.characterId == 4);
        expect(t1.oculusDaily, 1);
        expect(t1.fiendWeekly, 2);

        // 备份文件存在且是改之前的内容。
        final backups = dir
            .listSync()
            .where((e) => e.path.contains('store.json.bak-'))
            .toList();
        expect(backups.length, 1);
        final bak = jsonDecode(File(backups.first.path).readAsStringSync());
        expect((bak['Characters'] as List).length, 2);
        // 其他字段原样保留：gold、NextCharId、Accounts。
        final saved = jsonDecode(File(path).readAsStringSync());
        expect(saved['NextCharId'], 10);
        expect(saved['Accounts'], [
          {'Id': 'local'},
        ]);
        final savedState = jsonDecode(
          (saved['Characters'] as List).first['StateJson'] as String,
        );
        expect(savedState['gold'], 99350115);
      } finally {
        await dir.delete(recursive: true);
      }
    });

    test('load：旧日/周键的计数在内存里归零（不写回）', () async {
      final dir = await Directory.systemTemp.createTemp('sm-counts-test2');
      try {
        final path = '${dir.path}/store.json';
        File(path).writeAsStringSync(jsonEncode({
          'Characters': [
            {
              'Id': 5,
              'AccountId': 'local',
              'Name': 'test4',
              'Level': 100,
              'StateJson': jsonEncode({
                'oculus_daily': 1,
                'oculus_weekly': 2,
                'dungeon_counts_day': '20260101',
                'dungeon_counts_week': '20260101',
              }),
            },
          ],
        }));
        final loaded = DungeonCountsStore.load(path);
        expect(loaded.rows.first.oculusDaily, 0);
        expect(loaded.rows.first.oculusWeekly, 0);
        // 文件本身没动。
        final raw = jsonDecode(File(path).readAsStringSync());
        final state = jsonDecode(
          (raw['Characters'] as List).first['StateJson'] as String,
        );
        expect(state['oculus_daily'], 1);
      } finally {
        await dir.delete(recursive: true);
      }
    });

    test('applyToAll：全零 delta / 文件不存在时什么都不改', () async {
      final dir = await Directory.systemTemp.createTemp('sm-counts-test3');
      try {
        final path = '${dir.path}/store.json';
        File(path).writeAsStringSync(jsonEncode({
          'Characters': [],
        }));
        final zero = DungeonCountsStore.applyToAll(
          path,
          const DungeonCountDelta(),
        );
        expect(zero.ok, isFalse);
        final missing = DungeonCountsStore.applyToAll(
          '${dir.path}/nope.json',
          const DungeonCountDelta(oculusDaily: 1),
        );
        expect(missing.ok, isFalse);
        final loadMissing = DungeonCountsStore.load('${dir.path}/nope.json');
        expect(loadMissing.error, isNotNull);
        expect(loadMissing.rows, isEmpty);
      } finally {
        await dir.delete(recursive: true);
      }
    });

    // 2026-12-04 用户实测：store.json 存的是【已用次数】，旧版“全服增加”
    // 直接把已用次数 +1，等于让角色更快满上限（魔界每日已用 0 点增加后变 1，
    // 直接进不去了）。正确的“增加可用次数” = 已用次数 -N（下限 0）。
    test('applyAvailableToAll：增加可用次数 = 已用次数减掉（下限 0）', () async {
      final dir = await Directory.systemTemp.createTemp('sm-counts-test4');
      try {
        final path = '${dir.path}/store.json';
        final day = DungeonCountsStore.dayKey();
        final week = DungeonCountsStore.weekKey();
        File(path).writeAsStringSync(jsonEncode({
          'Characters': [
            {
              'Id': 5,
              'AccountId': 'local',
              'Name': 'test4',
              'Level': 100,
              'StateJson': jsonEncode({
                'oculus_daily': 1,
                'oculus_weekly': 2,
                'oculus_reward_weekly': 1,
                'fiend_daily': 1,
                'fiend_weekly': 1,
                'dungeon_counts_day': day,
                'dungeon_counts_week': week,
              }),
            },
            {
              'Id': 4,
              'AccountId': 'local',
              'Name': 'test1',
              'Level': 1,
              'StateJson': jsonEncode({'gold': 0}),
            },
          ],
        }));

        // 魔界每日已用 1（满上限、进不去）→ 可用 +1 → 已用变 0，又能进了。
        final r = DungeonCountsStore.applyAvailableToAll(
          path,
          const DungeonCountDelta(fiendDaily: 1),
        );
        expect(r.ok, isTrue);
        expect(r.message, contains('可用次数'));
        expect(r.message, contains('store.json'));
        expect(r.message, contains('2 个角色'));
        final after = DungeonCountsStore.load(path);
        final t4 = after.rows.firstWhere((r) => r.characterId == 5);
        expect(t4.fiendDaily, 0);
        // 其他计数没动。
        expect(t4.oculusDaily, 1);
        expect(t4.oculusRewardWeekly, 1);

        // 已用 0 时再加可用次数，已用仍是 0（不能小于 0）。
        final r2 = DungeonCountsStore.applyAvailableToAll(
          path,
          const DungeonCountDelta(fiendDaily: 1),
        );
        expect(r2.ok, isTrue);
        final after2 = DungeonCountsStore.load(path);
        expect(
          after2.rows.firstWhere((r) => r.characterId == 5).fiendDaily,
          0,
        );
      } finally {
        await dir.delete(recursive: true);
      }
    });

    test('clearEntryToAll：只清入场次数，奖励领取计数不动', () async {
      final dir = await Directory.systemTemp.createTemp('sm-counts-test5');
      try {
        final path = '${dir.path}/store.json';
        final day = DungeonCountsStore.dayKey();
        final week = DungeonCountsStore.weekKey();
        File(path).writeAsStringSync(jsonEncode({
          'Characters': [
            {
              'Id': 5,
              'AccountId': 'local',
              'Name': 'test4',
              'Level': 100,
              'StateJson': jsonEncode({
                'oculus_daily': 1,
                'oculus_weekly': 2,
                'oculus_reward_weekly': 1,
                'fiend_daily': 1,
                'fiend_weekly': 1,
                'dungeon_counts_day': day,
                'dungeon_counts_week': week,
              }),
            },
          ],
        }));
        final r = DungeonCountsStore.clearEntryToAll(path);
        expect(r.ok, isTrue);
        expect(r.message, contains('奖励领取计数没动'));
        final after = DungeonCountsStore.load(path);
        final t4 = after.rows.first;
        expect(t4.oculusDaily, 0);
        expect(t4.oculusWeekly, 0);
        expect(t4.fiendDaily, 0);
        expect(t4.fiendWeekly, 0);
        expect(t4.oculusRewardWeekly, 1);
      } finally {
        await dir.delete(recursive: true);
      }
    });

    test('clearRewardToAll：只清奖励领取次数，入场次数不动', () async {
      final dir = await Directory.systemTemp.createTemp('sm-counts-test6');
      try {
        final path = '${dir.path}/store.json';
        final day = DungeonCountsStore.dayKey();
        final week = DungeonCountsStore.weekKey();
        File(path).writeAsStringSync(jsonEncode({
          'Characters': [
            {
              'Id': 5,
              'AccountId': 'local',
              'Name': 'test4',
              'Level': 100,
              'StateJson': jsonEncode({
                'oculus_daily': 1,
                'oculus_weekly': 2,
                'oculus_reward_weekly': 1,
                'fiend_daily': 1,
                'fiend_weekly': 1,
                'dungeon_counts_day': day,
                'dungeon_counts_week': week,
              }),
            },
          ],
        }));
        final r = DungeonCountsStore.clearRewardToAll(path);
        expect(r.ok, isTrue);
        final after = DungeonCountsStore.load(path);
        final t4 = after.rows.first;
        expect(t4.oculusRewardWeekly, 0);
        expect(t4.oculusDaily, 1);
        expect(t4.oculusWeekly, 2);
        expect(t4.fiendDaily, 1);
        expect(t4.fiendWeekly, 1);
      } finally {
        await dir.delete(recursive: true);
      }
    });

    test('DungeonCountDelta.negated：可用 +N = 已用 -N', () {
      const d = DungeonCountDelta(oculusDaily: 1, fiendWeekly: 2);
      final n = d.negated();
      expect(n.oculusDaily, -1);
      expect(n.fiendWeekly, -2);
      expect(n.oculusWeekly, 0);
    });
  });

  group('服务器启停（2026-12-04：按钮映射到 bat）', () {
    test('Linux 上 findRunning 返回 null（不启动任何进程）', () async {
      expect(await ServerProcess.findRunning(), isNull);
    });

    test('readLogTail：文件不存在返回空列表', () {
      expect(ServerProcess.readLogTail('/nonexistent/server.log'), isEmpty);
    });

    test('readLogTail：只取最后 N 行', () async {
      final dir = await Directory.systemTemp.createTemp('sm-logtail');
      try {
        final path = '${dir.path}/server.log';
        File(path).writeAsStringSync(
          [for (var i = 1; i <= 10; i++) 'line $i'].join('\n'),
        );
        final tail = ServerProcess.readLogTail(path, lines: 3);
        expect(tail, ['line 8', 'line 9', 'line 10']);
      } finally {
        await dir.delete(recursive: true);
      }
    });

    test('buildWmiCreateCommand：含 Win32_Process Create，中文路径原样保留', () {
      const bat = r'D:\FreshRoot\Start-Server.bat';
      final cmd = ServerControl.buildWmiCreateCommand(bat);
      expect(cmd, contains('Win32_Process'));
      expect(cmd, contains('Create'));
      expect(cmd, contains(bat));
      expect(cmd, contains('cmd /c'));
    });

    test('buildWmiCreateCommand：路径里的单引号按 PowerShell 规则双写', () {
      final cmd =
          ServerControl.buildWmiCreateCommand(r"D:\FreshRoot\a'b.bat");
      expect(cmd, contains("a''b.bat"));
      expect(cmd, contains("cmd /c"));
    });

    test('parseWmiCreateOutput：正常 / 无 PID / 空 / 非法', () {
      final ok = ServerControl.parseWmiCreateOutput('0|1234');
      expect(ok?.returnValue, 0);
      expect(ok?.pid, 1234);
      final fail = ServerControl.parseWmiCreateOutput('2|');
      expect(fail?.returnValue, 2);
      expect(fail?.pid, 0);
      expect(ServerControl.parseWmiCreateOutput(''), isNull);
      expect(ServerControl.parseWmiCreateOutput('abc'), isNull);
      expect(ServerControl.parseWmiCreateOutput(' 0 | 56 '), isNotNull);
      expect(ServerControl.parseWmiCreateOutput(' 0 | 56 ')?.pid, 56);
    });

    test('launchBat：不存在的 bat 直接失败，不调 WMI', () async {
      final r = await ServerControl.launchBat(
        '/tmp/definitely-not-there-start.bat',
      );
      expect(r.ok, isFalse);
      expect(r.message, contains('找不到 bat'));
      expect(r.pid, 0);
    });

    test('AppConfig：bat 默认路径在 FreshRoot 下', () {
      final cfg = AppConfig(freshRoot: r'D:\portable\FreshRoot');
      // _join 用 Platform.pathSeparator，Linux 上是 /，只断言前后缀。
      expect(cfg.startBatPath, startsWith(cfg.freshRoot));
      expect(cfg.startBatPath, endsWith('Start-Server.bat'));
      expect(cfg.stopBatPath, startsWith(cfg.freshRoot));
      expect(cfg.stopBatPath, endsWith('停止服务器.bat'));
    });

    test('AppConfig：bat 路径 toJson/fromJson 往返保留；老配置缺键走默认', () {
      final cfg = AppConfig(
        startBatPath: r'D:\x\Start-Server.bat',
        stopBatPath: r'D:\x\停止服务器.bat',
      );
      final again = AppConfig.fromJson(cfg.toJson());
      expect(again.startBatPath, r'D:\x\Start-Server.bat');
      expect(again.stopBatPath, r'D:\x\停止服务器.bat');

      final old = AppConfig.fromJson({'freshRoot': r'D:\y\FreshRoot'});
      expect(old.startBatPath, startsWith(r'D:\y\FreshRoot'));
      expect(old.startBatPath, endsWith('Start-Server.bat'));
      expect(old.stopBatPath, startsWith(r'D:\y\FreshRoot'));
      expect(old.stopBatPath, endsWith('停止服务器.bat'));
      expect(old.storeJsonPath, startsWith(r'D:\y\FreshRoot'));
      expect(old.pvfPath, startsWith(r'D:\y\FreshRoot'));
      expect(old.gameIp, '127.0.0.1');
      expect(old.gamePort, 10019);
      expect(old.channelPort, 7001);
    });
  });
}
