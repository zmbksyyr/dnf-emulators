// 拍卖行页：手动上架 + 现有挂单列表（读 auction.json）。
// 写数据默认走“停服改文件”的路：服务端在跑时上架/下架按钮会拒绝并提示先停服。
// 与 WinForms 版 AuctionPage 同款（定价、手续费、辟邪玉约束见 auction_store.dart）。
import 'package:flutter/material.dart';

import '../services/app_config.dart';
import '../services/auction_store.dart';
import '../services/item_index.dart';
import '../services/server_process.dart';
import 'widgets.dart';

class AuctionPage extends StatefulWidget {
  final AppConfig cfg;
  final void Function(String message) onOpLog;

  const AuctionPage({super.key, required this.cfg, required this.onOpLog});

  @override
  State<AuctionPage> createState() => _AuctionPageState();
}

class _AuctionPageState extends State<AuctionPage> {
  List<AuctionListing> _listings = [];
  int _nextId = 1;
  List<ItemEntry> _items = [];

  /// 性能（2026-12-04 滚动卡死修复）：物品按 id 建一次索引，之后查名字是 O(1)；
  /// 之前每行都线性扫 304,143 件，滚动一帧扫好几次。
  Map<int, ItemEntry> _itemsById = {};

  /// 性能：分类过滤用的 kind→id 集合，一次建好；之前每次 build 都全量扫一遍重建。
  Map<String, Set<int>> _idsByKind = {};

  /// 性能：过滤后的挂单缓存，只有挂单/搜索词/分类变了才重算；
  /// 之前是 getter，每次 build 都拷贝 + 排序 10,475 条。
  List<AuctionListing> _filtered = [];

  /// 后台加载状态：解析放 Isolate，界面先画出来再填数据（之前 initState 里
  /// 同步解析 27MB 索引 + 挂单，UI 线程堵约 1 秒）。
  bool _loadingItems = true;
  bool _loadingListings = true;
  ItemEntry? _selectedItem;

  final _txtSearch = TextEditingController();
  final _txtItemId = TextEditingController();
  final _txtItemName = TextEditingController();
  final _txtCount = TextEditingController(text: '1');
  final _txtPrice = TextEditingController(text: '100');
  final _txtLevel = TextEditingController(text: '100');
  String _hours = '24 小时';
  int _rarity = 2;
  List<ItemEntry> _searchResults = [];
  String _indexHint = '';

  final _txtGridSearch = TextEditingController();
  String _kindFilter = '全部分类';

  @override
  void initState() {
    super.initState();
    // 索引和挂单都在后台 Isolate 里解析，解析完再回 UI 线程填数据；
    // 界面先画出来（带“正在加载…”提示），不堵 UI 线程。
    loadItemsAsync(widget.cfg).then((items) {
      if (!mounted) return;
      setState(() {
        _items = items;
        _itemsById = buildItemsById(items);
        _idsByKind = buildIdsByKind(items);
        _loadingItems = false;
        if (_items.isEmpty) {
          _indexHint =
              '没找到 items.json 索引：先用 GmWeb 生成物品索引（GmWeb → 发放物品页 → 生成物品+任务索引），再把 items.json 放到本程序 exe 旁边；也可以直接填物品编号上架。';
        }
        _refreshFiltered();
      });
    });
    _loadListings();
    _txtItemId.addListener(_onItemIdChanged);
    _txtCount.addListener(_updateMoney);
    _txtPrice.addListener(_updateMoney);
  }

  @override
  void dispose() {
    _txtSearch.dispose();
    _txtItemId.dispose();
    _txtItemName.dispose();
    _txtCount.dispose();
    _txtPrice.dispose();
    _txtLevel.dispose();
    _txtGridSearch.dispose();
    super.dispose();
  }

  Future<void> _loadListings() async {
    setState(() => _loadingListings = true);
    final loaded = await loadAuctionAsync(widget.cfg.auctionJsonPath);
    if (!mounted) return;
    setState(() {
      _listings = loaded.listings;
      _nextId = loaded.nextId;
      _loadingListings = false;
      _refreshFiltered();
    });
  }

  /// 只有挂单/搜索词/分类变了才重算过滤结果，不要在每次 build 里重算。
  void _refreshFiltered() {
    _filtered = filterListings(
      _listings,
      _txtGridSearch.text.trim(),
      _kindFilter,
      _idsByKind,
    );
  }

  int get _count => int.tryParse(_txtCount.text.trim()) ?? 1;
  int get _unitPrice => int.tryParse(_txtPrice.text.trim()) ?? 0;
  int get _level => int.tryParse(_txtLevel.text.trim()) ?? 100;

  int? get _itemId => int.tryParse(_txtItemId.text.trim());

  String get _itemName => _txtItemName.text;

  int get _total => _unitPrice * _count;

  String? get _warning {
    final w = priceWarning(_unitPrice, _itemName);
    if (w != null) return w;
    final id = _itemId;
    if (id != null) return jadeCountError(id, _count);
    return null;
  }

  int? get _referencePrice {
    final id = _itemId;
    if (id == null) return null;
    return referencePrice(id, _itemName, _listings);
  }

  void _updateMoney() => setState(() {});

  void _onItemIdChanged() {
    final id = _itemId;
    if (id == null) {
      _txtItemName.text = '';
      setState(() {});
      return;
    }
    _selectedItem = _itemsById[id];
    _txtItemName.text =
        _selectedItem == null ? '' : displayItemName(_selectedItem!);
    final ref = _referencePrice;
    if (ref != null) {
      _txtPrice.text = ref.toString();
    }
    setState(() {});
  }

  void _doSearch() {
    if (_loadingItems) {
      showMessage(context, '物品索引正在加载，稍等一下再搜。');
      return;
    }
    if (_items.isEmpty) {
      showMessage(
        context,
        '没找到 items.json 索引：先用 GmWeb 生成物品索引，再把 items.json 放到本程序 exe 旁边；也可以直接填物品编号上架。',
      );
      return;
    }
    // 搜索结果上限 50 条 + ListView.builder 只建可见条目（等同分页效果），
    // 搜一次是单次全量扫（实测罕见关键词约 43ms），点按钮才触发，不在滚动路径上。
    setState(() {
      _searchResults = searchItems(_items, _txtSearch.text, '', limit: 50);
    });
  }

  void _pickItem(ItemEntry it) {
    setState(() {
      _selectedItem = it;
      _txtItemId.text = it.id.toString();
      _txtItemName.text = displayItemName(it);
      final ref = referencePrice(it.id, displayItemName(it), _listings);
      if (ref != null) _txtPrice.text = ref.toString();
    });
  }

  Future<bool> _checkStopped() async {
    if (await ServerProcess.findRunning() != null) {
      if (!mounted) return false;
      await showMessage(
        context,
        '服务端正在运行：请先手动停止服务器（用停止服务器 bat 或关掉服务端窗口），再上架/下架'
        '（auction.json 是服务端在跑时用的文件，运行时改会冲突）。',
      );
      return false;
    }
    return true;
  }

  Future<void> _doList() async {
    final itemId = _itemId;
    if (itemId == null || itemId <= 0) {
      await showMessage(context, '物品编号不对：先搜一个物品，或直接填物品编号。');
      return;
    }
    final warn = priceWarning(_unitPrice, _itemName);
    if (warn != null) {
      final yes = await confirmDialog(context, '$warn\n仍要按这个价上架吗？');
      if (!yes || !mounted) return;
    }
    final jadeErr = jadeCountError(itemId, _count);
    if (jadeErr != null) {
      if (!mounted) return;
      await showMessage(context, jadeErr);
      return;
    }
    if (!await _checkStopped()) return;
    await _loadListings();
    final hours = switch (_hours) {
      '12 小时' => 12,
      '48 小时' => 48,
      '72 小时' => 72,
      _ => 24,
    };
    final listing = newManualListing(
      _nextId,
      itemId,
      _count,
      _unitPrice,
      _level,
      _rarity,
      hours,
    );
    final next = [..._listings, listing];
    try {
      saveAuction(widget.cfg.auctionJsonPath, next, _nextId + 1);
    } catch (e) {
      if (!mounted) return;
      await showMessage(context, '写 auction.json 失败：$e');
      return;
    }
    _loadListings();
    widget.onOpLog(
      '拍卖行上架：物品 $itemId（$_itemName）×$_count，单价 ${formatGold(_unitPrice)} 金。',
    );
    if (!mounted) return;
    await showMessage(
      context,
      '已上架：物品 $itemId ×$_count，单价 ${formatGold(_unitPrice)} 金，$hours 小时后过期。',
    );
  }

  Future<void> _doRemove(AuctionListing listing) async {
    final yes = await confirmDialog(context, '确定下架挂单 #${listing.id} 吗？');
    if (!yes) return;
    if (!await _checkStopped()) return;
    await _loadListings();
    final next = _listings.where((l) => l.id != listing.id).toList();
    if (next.length == _listings.length) {
      if (!mounted) return;
      await showMessage(context, '这条挂单已经不在了，刷新一下列表。');
      return;
    }
    try {
      saveAuction(widget.cfg.auctionJsonPath, next, _nextId);
    } catch (e) {
      if (!mounted) return;
      await showMessage(context, '写 auction.json 失败：$e');
      return;
    }
    widget.onOpLog('拍卖行下架：挂单 #${listing.id}。');
    _loadListings();
  }

  String _listingName(AuctionListing l) {
    // O(1) 查索引；之前每行线性扫 304,143 件，滚动时每帧扫好几次。
    final found = _itemsById[l.itemId];
    return found == null ? '物品 ${l.itemId}' : displayItemName(found);
  }

  @override
  Widget build(BuildContext context) {
    return SingleChildScrollView(
      padding: const EdgeInsets.all(16),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SizedBox(width: 430, child: _buildFormCard()),
          const SizedBox(width: 12),
          Expanded(child: _buildListCard()),
        ],
      ),
    );
  }

  Widget _buildFormCard() {
    final ref = _referencePrice;
    final warn = _warning;
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SectionTitle('手动上架'),
          if (_indexHint.isNotEmpty) ...[
            const SizedBox(height: 8),
            HintText(_indexHint),
          ],
          const SizedBox(height: 12),
          const Text('物品搜索（名字/编号）：'),
          const SizedBox(height: 4),
          Row(
            children: [
              Expanded(child: TextField(controller: _txtSearch)),
              const SizedBox(width: 8),
              SecondaryButton('搜索', onPressed: _doSearch),
            ],
          ),
          const SizedBox(height: 8),
          SizedBox(
            height: 110,
            child: Container(
              decoration: BoxDecoration(
                border: Border.all(color: Theme.of(context).colorScheme.outlineVariant),
                borderRadius: BorderRadius.circular(6),
              ),
              child: _loadingItems
                  ? const Center(child: HintText('正在加载物品索引…'))
                  : _searchResults.isEmpty
                      ? const Center(child: HintText('（搜到的物品显示在这里）'))
                      : ListView.builder(
                      itemCount: _searchResults.length,
                      itemBuilder: (ctx, i) {
                        final it = _searchResults[i];
                        return ListTile(
                          dense: true,
                          title: Text(
                            '${it.id}　${displayItemName(it)} [${it.kind}]',
                          ),
                          onTap: () => _pickItem(it),
                        );
                      },
                    ),
            ),
          ),
          const SizedBox(height: 12),
          Row(
            children: [
              const SizedBox(width: 90, child: Text('物品编号：')),
              Expanded(
                child: TextField(
                  controller: _txtItemId,
                  keyboardType: TextInputType.number,
                ),
              ),
              const SizedBox(width: 12),
              const SizedBox(width: 50, child: Text('名称：')),
              Expanded(child: TextField(controller: _txtItemName, readOnly: true)),
            ],
          ),
          const SizedBox(height: 8),
          Row(
            children: [
              const SizedBox(width: 90, child: Text('参考价：')),
              Text(
                ref == null ? '无参考价（查 PVF 或看同物品挂单）' : '${formatGold(ref)} 金',
                style: const TextStyle(fontWeight: FontWeight.bold),
              ),
            ],
          ),
          const SizedBox(height: 8),
          Row(
            children: [
              const SizedBox(width: 90, child: Text('数量：')),
              Expanded(
                child: TextField(
                  controller: _txtCount,
                  keyboardType: TextInputType.number,
                ),
              ),
              const SizedBox(width: 12),
              const SizedBox(width: 90, child: Text('单价（金）：')),
              Expanded(
                child: TextField(
                  controller: _txtPrice,
                  keyboardType: TextInputType.number,
                ),
              ),
            ],
          ),
          const SizedBox(height: 8),
          Row(
            children: [
              const SizedBox(width: 90, child: Text('时长：')),
              DropdownButton<String>(
                value: _hours,
                items: const ['12 小时', '24 小时', '48 小时', '72 小时']
                    .map((h) => DropdownMenuItem(value: h, child: Text(h)))
                    .toList(),
                onChanged: (v) => setState(() => _hours = v ?? '24 小时'),
              ),
              const SizedBox(width: 12),
              const SizedBox(width: 50, child: Text('等级：')),
              Expanded(
                child: TextField(
                  controller: _txtLevel,
                  keyboardType: TextInputType.number,
                ),
              ),
            ],
          ),
          const SizedBox(height: 8),
          Row(
            children: [
              const SizedBox(width: 90, child: Text('稀有度：')),
              DropdownButton<int>(
                value: _rarity,
                items: List.generate(
                  rarityNames.length,
                  (i) => DropdownMenuItem(value: i, child: Text(rarityNames[i])),
                ),
                onChanged: (v) => setState(() => _rarity = v ?? 2),
              ),
            ],
          ),
          const Divider(),
          _moneyRow('总价：', _total),
          _moneyRow('手续费 5%：', auctionFee(_total)),
          _moneyRow('到手：', auctionNet(_total)),
          if (warn != null) ...[
            const SizedBox(height: 8),
            Text(warn, style: const TextStyle(color: Colors.red, fontSize: 12.5)),
          ],
          const SizedBox(height: 8),
          const HintText(
            '辟邪玉（史诗辟邪玉）一次只能上架 1 个，属性由服务端随机生成 4 条；买家领取后进辟邪玉背包（200 格）。',
          ),
          const SizedBox(height: 12),
          SizedBox(
            width: double.infinity,
            child: PrimaryButton('上架到拍卖行', onPressed: _doList),
          ),
        ],
      ),
    );
  }

  Widget _moneyRow(String label, int amount) {
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 2),
      child: Row(
        children: [
          SizedBox(width: 90, child: Text(label)),
          Text(
            '${formatGold(amount)} 金',
            style: const TextStyle(fontWeight: FontWeight.bold),
          ),
        ],
      ),
    );
  }

  Widget _buildListCard() {
    // 已缓存的过滤结果（_filtered），只有挂单/搜索词/分类变了才重算；
    // 滚动本身不重建列表：ListView.builder 只建可见条目。
    final rows = _filtered;
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              const SectionTitle('现有挂单'),
              const SizedBox(width: 12),
              if (_loadingListings)
                const HintText('正在加载挂单…')
              else
                HintText('共 ${rows.length} 条'),
            ],
          ),
          const SizedBox(height: 12),
          Row(
            children: [
              SizedBox(
                width: 220,
                child: TextField(
                  controller: _txtGridSearch,
                  decoration: const InputDecoration(hintText: '搜物品编号/卖家…'),
                  onChanged: (_) => setState(() => _refreshFiltered()),
                ),
              ),
              const SizedBox(width: 8),
              DropdownButton<String>(
                value: _kindFilter,
                items: const ['全部分类', '装备', '材料', '消耗品', '任务物品', '宠物', '皮肤']
                    .map((k) => DropdownMenuItem(value: k, child: Text(k)))
                    .toList(),
                onChanged: (v) => setState(() {
                  _kindFilter = v ?? '全部分类';
                  _refreshFiltered();
                }),
              ),
              const Spacer(),
              SecondaryButton('刷新', onPressed: _loadListings),
            ],
          ),
          const SizedBox(height: 8),
          SizedBox(
            height: 480,
            child: _loadingListings && rows.isEmpty
                ? const Center(child: HintText('正在加载挂单…'))
                : rows.isEmpty
                    ? const Center(child: HintText('（没有挂单）'))
                    : ListView.builder(
                        itemCount: rows.length,
                        itemBuilder: (ctx, i) {
                          final l = rows[i];
                          return ListTile(
                            dense: true,
                            title: Text(
                              '#${l.id}　${_listingName(l)} ×${l.count}',
                            ),
                            subtitle: Text(
                              '单价 ${formatGold(l.unitPrice)} 金　总价 ${formatGold(l.totalPrice)} 金　'
                              '${l.sellerName}${l.isBot ? '（机器人）' : ''}　${l.expiresText}',
                            ),
                            trailing: DangerButton(
                              '下架',
                              onPressed: () => _doRemove(l),
                            ),
                          );
                        },
                      ),
          ),
          const HintText('上架/下架要先停服：auction.json 是服务端在跑时用的文件，运行时改会冲突。'),
        ],
      ),
    );
  }
}
