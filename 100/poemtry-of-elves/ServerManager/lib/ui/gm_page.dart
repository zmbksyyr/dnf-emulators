// GM 工具页：移植 GmWeb 现在的全部 31 个功能（见 gmweb-functions-20261203.md）。
// 走 GmWeb 同样的数据路：GM 命名管道（store.json 路径算管道名）+ 本地
// items.json/quests.json 索引。
// 状态（2026-12-04）：可用 26 项；D1 查看邮箱 / D2 发放物品已上线
// （线上 DLL CAC0B9C7，含 GM mail/inbox + 辟邪玉适配）；D2 的强化/增幅
// 服务端不支持，界面直接拦住不让发；辟邪玉一次只能发 1 个；
// G 副本次数、H 账号安全 5 项已坏（SQLite 直读直写 vs store.json），
// 界面上标“待修复”，按钮禁用，不编新逻辑。
// accountId 是字符串（如 "local"），characters 回包里数字/字符串双兼容解析。
import 'dart:io';

import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';

import '../services/app_config.dart';
import '../services/gm_client.dart';
import '../services/gm_protocol.dart';
import '../services/item_index.dart';
import 'activity_page.dart';
import 'widgets.dart';

class GmPage extends StatefulWidget {
  final AppConfig cfg;
  final void Function(String message) onOpLog;

  const GmPage({super.key, required this.cfg, required this.onOpLog});

  @override
  State<GmPage> createState() => _GmPageState();
}

class _GmPageState extends State<GmPage> with SingleTickerProviderStateMixin {
  late final GmClient _gm;
  late final TabController _tabs;

  List<GmCharacter> _chars = [];
  String? _selectedAccount;
  GmCharacter? _selectedChar;

  final _opLines = <String>[];
  final _outputs = <String, String>{};

  // 各区共用的 cid 输入框：选了角色后自动填，仍可手动改（WinForms 版同款）。
  final _cidBoxes = <TextEditingController>[];

  // 配置页
  final _txtStore = TextEditingController();
  final _txtPvf = TextEditingController();

  // 邮箱与物品
  final _cidInbox = TextEditingController();
  final _cidMail = TextEditingController();
  final _txtMailItem = TextEditingController();
  final _txtMailCount = TextEditingController(text: '1');
  final _txtMailEnh = TextEditingController(text: '0');
  String _mailAmp = 'None';
  final _txtItemSearch = TextEditingController();
  String _itemKind = '';
  List<ItemEntry> _itemResults = [];

  // 角色属性
  final _cidFatigue = TextEditingController();
  final _txtFatigueAmount = TextEditingController(text: '156');
  final _cidGold = TextEditingController();
  final _txtGoldAmount = TextEditingController(text: '1000000');
  final _cidCera = TextEditingController();
  final _txtCeraAmount = TextEditingController(text: '1000');
  final _cidLevel = TextEditingController();
  final _txtLevel = TextEditingController(text: '100');

  // 任务
  final _cidQuests = TextEditingController();
  final _txtQuestSearch = TextEditingController();
  List<QuestEntry> _questResults = [];
  final _cidComplete = TextEditingController();
  final _txtQuestIds = TextEditingController();
  final _cidCompleteAll = TextEditingController();
  final _cidUncomplete = TextEditingController();
  final _txtUncompleteId = TextEditingController();

  List<ItemEntry> _items = [];
  List<QuestEntry> _quests = [];

  @override
  void initState() {
    super.initState();
    _gm = GmClient(widget.cfg.storeJsonPath);
    _tabs = TabController(length: 8, vsync: this);
    _txtStore.text = widget.cfg.storeJsonPath;
    _txtPvf.text = widget.cfg.pvfPath;
    _cidBoxes.addAll([
      _cidInbox,
      _cidMail,
      _cidFatigue,
      _cidGold,
      _cidCera,
      _cidLevel,
      _cidQuests,
      _cidComplete,
      _cidCompleteAll,
      _cidUncomplete,
    ]);
    _items = loadItems(widget.cfg);
    _quests = loadQuests(widget.cfg);
    _loadCharacters();
  }

  @override
  void dispose() {
    _tabs.dispose();
    for (final c in _cidBoxes) {
      c.dispose();
    }
    _txtStore.dispose();
    _txtPvf.dispose();
    _txtMailItem.dispose();
    _txtMailCount.dispose();
    _txtMailEnh.dispose();
    _txtItemSearch.dispose();
    _txtFatigueAmount.dispose();
    _txtGoldAmount.dispose();
    _txtCeraAmount.dispose();
    _txtLevel.dispose();
    _txtQuestSearch.dispose();
    _txtQuestIds.dispose();
    _txtUncompleteId.dispose();
    super.dispose();
  }

  void _log(String line) {
    setState(() => _opLines.add(line));
    widget.onOpLog(line);
  }

  void _out(String key, String text) => setState(() => _outputs[key] = text);

  String _outText(String key) => _outputs[key] ?? '';

  Future<void> _loadCharacters() async {
    final (r, chars) = await _gm.characters();
    if (!mounted) return;
    if (!r.success) {
      _log('读角色列表失败：${r.error}');
      return;
    }
    setState(() => _chars = chars);
  }

  List<String> get _accounts =>
      _chars.map((c) => c.accountId).toSet().toList();

  List<GmCharacter> get _accountChars => _chars
      .where((c) => _selectedAccount == null || c.accountId == _selectedAccount)
      .toList();

  void _onSelectChar(GmCharacter? c) {
    setState(() => _selectedChar = c);
    if (c == null) return;
    for (final box in _cidBoxes) {
      box.text = c.characterId.toString();
    }
  }

  int? _parseCid(TextEditingController c, BuildContext context) {
    final v = int.tryParse(c.text.trim());
    if (v == null) {
      showMessage(context, '角色编号不对。');
    }
    return v;
  }

  /// 通用 GM 调用：显示结果到指定输出区，并记一条操作记录。
  Future<void> _attrCall({
    required String outKey,
    required String label,
    required Future<GmResult> Function() run,
  }) async {
    final r = await run();
    if (!mounted) return;
    if (r.success) {
      _out(outKey, prettyJson(r.data));
      _log('$label：成功。');
    } else {
      _out(outKey, '失败：${r.error}');
      _log('$label：失败：${r.error}');
    }
  }

  @override
  Widget build(BuildContext context) {
    return Column(
      children: [
        _buildSelectorBar(),
        TabBar(
          controller: _tabs,
          isScrollable: true,
          labelColor: Theme.of(context).colorScheme.primary,
          unselectedLabelColor: Theme.of(context).textTheme.bodySmall?.color,
          tabs: const [
            Tab(text: '配置'),
            Tab(text: '服务器状态'),
            Tab(text: '角色'),
            Tab(text: '邮箱与物品'),
            Tab(text: '角色属性'),
            Tab(text: '任务'),
            Tab(text: '活动管理'),
            Tab(text: '账号安全'),
          ],
        ),
        Expanded(
          child: TabBarView(
            controller: _tabs,
            children: [
              _buildConfigTab(),
              _buildStatusTab(),
              _buildCharsTab(),
              _buildMailTab(),
              _buildAttrTab(),
              _buildQuestTab(),
              _buildDungeonTab(),
              _buildAccountTab(),
            ],
          ),
        ),
        _buildOpLog(),
      ],
    );
  }

  Widget _buildSelectorBar() {
    return Container(
      color: Colors.white,
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
      child: Row(
        children: [
          const Text('账号：'),
          SizedBox(
            width: 200,
            child: DropdownButton<String>(
              value: _selectedAccount,
              isExpanded: true,
              hint: const Text('（未加载到账号时手动填 cid）'),
              items: _accounts
                  .map((a) => DropdownMenuItem(value: a, child: Text(a)))
                  .toList(),
              onChanged: (v) => setState(() {
                _selectedAccount = v;
                _selectedChar = null;
              }),
            ),
          ),
          const SizedBox(width: 16),
          const Text('角色：'),
          SizedBox(
            width: 280,
            child: DropdownButton<GmCharacter>(
              value: _selectedChar,
              isExpanded: true,
              items: _accountChars
                  .map((c) => DropdownMenuItem(value: c, child: Text(c.toString())))
                  .toList(),
              onChanged: _onSelectChar,
            ),
          ),
          const SizedBox(width: 16),
          SecondaryButton('刷新角色列表', onPressed: _loadCharacters),
        ],
      ),
    );
  }

  Widget _buildOpLog() {
    return Container(
      color: Colors.white,
      padding: const EdgeInsets.all(12),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              const SectionTitle('操作记录'),
              const Spacer(),
              SecondaryButton('清空', onPressed: () => setState(_opLines.clear)),
            ],
          ),
          const SizedBox(height: 8),
          OpLogBox(_opLines, height: 100),
        ],
      ),
    );
  }

  Widget _tabScroll(Widget child) {
    return SingleChildScrollView(
      padding: const EdgeInsets.all(12),
      child: child,
    );
  }

  Widget _section(String title, List<Widget> children) {
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SectionTitle(title),
          const SizedBox(height: 10),
          ...children,
        ],
      ),
    );
  }

  Widget _outBox(String key) {
    final t = _outText(key);
    if (t.isEmpty) return const SizedBox.shrink();
    return Container(
      width: double.infinity,
      padding: const EdgeInsets.all(8),
      decoration: BoxDecoration(
        color: Theme.of(context).scaffoldBackgroundColor,
        borderRadius: BorderRadius.circular(6),
      ),
      child: SelectableText(
        t,
        style: const TextStyle(fontFamily: 'Consolas', fontSize: 12),
      ),
    );
  }

  // ---------- 配置（A1–A3 + D6） ----------

  Widget _buildConfigTab() {
    final st = getIndexStatus(widget.cfg);
    return _tabScroll(
      Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          _section('数据源配置', [
            LabeledField(
              label: 'store.json 路径：',
              field: Row(
                children: [
                  Expanded(child: TextField(controller: _txtStore)),
                  const SizedBox(width: 8),
                  SecondaryButton(
                    '浏览…',
                    onPressed: () async {
                      final files = await FilePicker.pickFiles(
                        dialogTitle: '选择 store.json',
                        type: FileType.custom,
                        allowedExtensions: ['json'],
                      );
                      if (files.isNotEmpty &&
                          files.first.path != null &&
                          mounted) {
                        setState(() => _txtStore.text = files.first.path!);
                      }
                    },
                  ),
                ],
              ),
            ),
            const SizedBox(height: 8),
            LabeledField(
              label: 'PVF 路径：',
              field: Row(
                children: [
                  Expanded(child: TextField(controller: _txtPvf)),
                  const SizedBox(width: 8),
                  SecondaryButton(
                    '浏览…',
                    onPressed: () async {
                      final files = await FilePicker.pickFiles(
                        dialogTitle: '选择 Script.pvf',
                        type: FileType.custom,
                        allowedExtensions: ['pvf'],
                      );
                      if (files.isNotEmpty &&
                          files.first.path != null &&
                          mounted) {
                        setState(() => _txtPvf.text = files.first.path!);
                      }
                    },
                  ),
                ],
              ),
            ),
            const SizedBox(height: 8),
            const HintText(
              'store.json 路径只用来算 GM 管道名，不直接打开 store.json；'
              'PVF 路径留空则用服务器 Data\\Pvf\\Script.pvf。',
            ),
            const SizedBox(height: 8),
            Align(
              alignment: Alignment.centerLeft,
              child: PrimaryButton(
                '保存数据源',
                onPressed: () {
                  widget.cfg.storeJsonPath = _txtStore.text.trim();
                  widget.cfg.pvfPath = _txtPvf.text.trim();
                  final err = widget.cfg.save();
                  if (err != null) {
                    showMessage(context, '保存配置失败：$err');
                  } else {
                    _log('配置已保存。');
                    showMessage(context, '配置已保存。');
                  }
                },
              ),
            ),
          ]),
          const SizedBox(height: 12),
          _section('索引状态（D6）', [
            Text(
              '物品索引：${st.itemsExists ? '${st.itemsCount} 条' : '没有（先用 GmWeb 生成）'}'
              '${st.itemsTime != null ? '　生成于 ${st.itemsTime}' : ''}',
            ),
            Text(
              '任务索引：${st.questsExists ? '${st.questsCount} 条' : '没有（先用 GmWeb 生成）'}'
              '${st.questsTime != null ? '　生成于 ${st.questsTime}' : ''}',
            ),
            Text(
              '字符串表：${st.stringsExists ? '${st.stringsCount} 条' : '没有'}',
            ),
            const SizedBox(height: 4),
            const HintText('索引文件（items.json / quests.json / strings.json）放在本程序 exe 旁边。'),
          ]),
        ],
      ),
    );
  }

  // ---------- 服务器状态（B1） ----------

  Widget _buildStatusTab() {
    return _tabScroll(
      _section('服务器状态（B1）', [
        PrimaryButton(
          '查看状态',
          onPressed: () => _attrCall(
            outKey: 'status',
            label: '查看服务器状态',
            run: _gm.status,
          ),
        ),
        const SizedBox(height: 8),
        _outBox('status'),
      ]),
    );
  }

  // ---------- 角色（C1–C2） ----------

  Widget _buildCharsTab() {
    return _tabScroll(
      _section('角色（C1）', [
        PrimaryButton(
          '查看角色',
          onPressed: () async {
            final (r, chars) = await _gm.characters();
            if (!mounted) return;
            if (r.success) {
              setState(() => _chars = chars);
              _out(
                'chars',
                chars.map((c) => c.toString()).join('\n'),
              );
              _log('查看角色：${chars.length} 个。');
            } else {
              _out('chars', '失败：${r.error}');
            }
          },
        ),
        const SizedBox(height: 8),
        const HintText('顶栏的账号 → 角色选择器（C2）选好后，自动填进各区的角色编号框，仍可手动改。'),
        const SizedBox(height: 8),
        _outBox('chars'),
      ]),
    );
  }

  // ---------- 邮箱与物品（D1–D6） ----------

  Widget _buildMailTab() {
    return _tabScroll(
      Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          _section('查看邮箱（D1）', [
            Row(
              children: [
                const SizedBox(width: 90, child: Text('角色编号：')),
                SizedBox(width: 160, child: TextField(controller: _cidInbox)),
                const SizedBox(width: 8),
                PrimaryButton(
                  '查看邮箱',
                  onPressed: () {
                    final cid = _parseCid(_cidInbox, context);
                    if (cid == null) return;
                    _attrCall(
                      outKey: 'inbox',
                      label: '查看邮箱',
                      run: () => _gm.inbox(cid),
                    );
                  },
                ),
                const SizedBox(width: 12),
                const Expanded(
                  child: HintText('GM inbox 已上线（线上 DLL CAC0B9C7，2026-12-04，含 mail/inbox + 辟邪玉）。在线角色也能查。'),
                ),
              ],
            ),
            const SizedBox(height: 8),
            _outBox('inbox'),
          ]),
          const SizedBox(height: 12),
          _section('发放物品到邮箱（D2）', [
            Row(
              children: [
                const SizedBox(width: 90, child: Text('角色编号：')),
                SizedBox(width: 140, child: TextField(controller: _cidMail)),
                const SizedBox(width: 12),
                const SizedBox(width: 80, child: Text('物品编号：')),
                SizedBox(width: 140, child: TextField(controller: _txtMailItem)),
                const SizedBox(width: 12),
                const SizedBox(width: 50, child: Text('数量：')),
                SizedBox(
                  width: 90,
                  child: TextField(
                    controller: _txtMailCount,
                    keyboardType: TextInputType.number,
                  ),
                ),
                const SizedBox(width: 12),
                PrimaryButton('发放到邮箱', onPressed: _doGrantMail),
              ],
            ),
            const SizedBox(height: 8),
            Row(
              children: [
                const SizedBox(width: 90, child: Text('强化/增幅 0–31：')),
                SizedBox(
                  width: 90,
                  child: TextField(
                    controller: _txtMailEnh,
                    keyboardType: TextInputType.number,
                  ),
                ),
                const SizedBox(width: 12),
                const SizedBox(width: 80, child: Text('增幅属性：')),
                DropdownButton<String>(
                  value: _mailAmp,
                  items: const [
                    'None',
                    'Strength（力量）',
                    'Intelligence（智力）',
                    'Vitality（体力）',
                    'Spirit（精神）',
                  ]
                      .map(
                        (a) => DropdownMenuItem(
                          value: a.split('（').first,
                          child: Text(a),
                        ),
                      )
                      .toList(),
                  onChanged: (v) => setState(() => _mailAmp = v ?? 'None'),
                ),
              ],
            ),
            const SizedBox(height: 8),
            const HintText(
              '强化/增幅暂不支持：服务端没有装备强化/增幅实例模型，非零强化/增幅发出去服务端会拒绝——填了 +10 也发不出去，请发 +0 装备、材料、礼盒、券或金币。在线也能发，进游戏开邮箱领。'
              '辟邪玉（史诗辟邪玉，400410174 / 400410181 / 400410194 / 400410198）一次只能发 1 个，属性由服务端随机生成 4 条，领取后进辟邪玉背包（200 格），不在普通背包。',
            ),
            const SizedBox(height: 8),
            _outBox('mail'),
          ]),
          const SizedBox(height: 12),
          _section('物品搜索（D3，需先生成索引）', [
            Row(
              children: [
                SizedBox(
                  width: 300,
                  child: TextField(
                    controller: _txtItemSearch,
                    decoration: const InputDecoration(
                      hintText: '名字或编号（支持 itemId=3051 / id:3051 / 纯数字）',
                    ),
                  ),
                ),
                const SizedBox(width: 8),
                DropdownButton<String>(
                  value: _itemKind,
                  items: const {
                    '': '全部',
                    'equipment': '装备',
                    'creature': '宠物',
                    'skin': '皮肤',
                  }.entries
                      .map((e) => DropdownMenuItem(value: e.key, child: Text(e.value)))
                      .toList(),
                  onChanged: (v) => setState(() => _itemKind = v ?? ''),
                ),
                const SizedBox(width: 8),
                PrimaryButton('搜索', onPressed: _doSearchItems),
              ],
            ),
            const SizedBox(height: 4),
            const HintText('双击一条结果，物品编号自动填进上面的发放栏。材料/消耗品/任务物品分不开（索引里堆叠类未分子类型），不在分类里。辟邪玉搜“辟邪玉”或按编号搜，4 个都叫“史诗辟邪玉”。'),
            const SizedBox(height: 8),
            SizedBox(
              height: 120,
              child: Container(
                decoration: BoxDecoration(
                  border: Border.all(color: Theme.of(context).colorScheme.outlineVariant),
                  borderRadius: BorderRadius.circular(6),
                ),
                child: ListView.builder(
                  itemCount: _itemResults.length,
                  itemBuilder: (ctx, i) {
                    final it = _itemResults[i];
                    return ListTile(
                      dense: true,
                      title: Text('${it.id}　${displayItemName(it)} [${it.kind}]'),
                      onTap: () => setState(
                        () => _txtMailItem.text = it.id.toString(),
                      ),
                    );
                  },
                ),
              ),
            ),
          ]),
          const SizedBox(height: 12),
          _section('生成物品+任务索引 / 导出字符串表（D4/D5，走 GmWeb）', [
            const HintText(
              '本程序不带 PvfLib，不自己解析 PVF。索引用 GmWeb 生成：GmWeb → 发放物品页 → “生成物品+任务索引”（第一次几分钟），再把 items.json / quests.json / strings.json 放到本程序 exe 旁边。',
            ),
            const SizedBox(height: 8),
            SecondaryButton('打开 GmWeb（若在本程序旁边）', onPressed: _openGmWeb),
          ]),
        ],
      ),
    );
  }

  Future<void> _doGrantMail() async {
    final cid = _parseCid(_cidMail, context);
    final itemId = int.tryParse(_txtMailItem.text.trim());
    if (cid == null || itemId == null || itemId <= 0) {
      await showMessage(context, '角色编号或物品编号不对。');
      return;
    }
    final count = int.tryParse(_txtMailCount.text.trim()) ?? 1;
    final enhance = int.tryParse(_txtMailEnh.text.trim()) ?? 0;
    if (enhance > 0 || _mailAmp != 'None') {
      await showMessage(
        context,
        '强化/增幅发放暂不支持：服务端背包没有装备强化/增幅实例模型（背包只存 slot/itemId/count，邮件附件只存 itemId/count），带强化/增幅的装备发到邮箱、领取后会丢属性。\n\n请把强化/增幅改回 0 / None，先发 +0 装备、材料、礼盒、券或金币。',
      );
      return;
    }
    await _attrCall(
      outKey: 'mail',
      label: '发放物品 $itemId×$count 到角色 $cid 的邮箱',
      run: () => _gm.grantMail(
        characterId: cid,
        itemId: itemId,
        count: count,
        enhance: enhance,
        amp: _mailAmp,
        isJade: isJade(itemId),
      ),
    );
  }

  void _doSearchItems() {
    if (_items.isEmpty) {
      showMessage(
        context,
        '没找到 items.json 索引：先用 GmWeb 生成物品索引，再把 items.json 放到本程序 exe 旁边。',
      );
      return;
    }
    setState(() {
      _itemResults = searchItems(_items, _txtItemSearch.text, _itemKind, limit: 50);
    });
    _log('物品搜索“${_txtItemSearch.text}”：${_itemResults.length} 条。');
  }

  Future<void> _openGmWeb() async {
    final exeDir = AppConfig.exeDir();
    final gmExe = '$exeDir${Platform.pathSeparator}GmWeb.exe';
    if (File(gmExe).existsSync()) {
      await Process.start(gmExe, [], runInShell: true);
      _log('已打开 GmWeb。');
    } else {
      await showMessage(
        context,
        '本程序旁边没有 GmWeb.exe：把 GmWeb.exe 放到本程序 exe 同一文件夹，再点这个按钮；或直接打开 GmWeb（http://localhost:5051/）。',
      );
    }
  }

  // ---------- 角色属性（E1–E8） ----------

  Widget _buildAttrTab() {
    return _tabScroll(
      Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          _attrSection(
            title: '疲劳（E1–E3）',
            cidController: _cidFatigue,
            outKey: 'fatigue',
            amountController: _txtFatigueAmount,
            amountLabel: '疲劳值：',
            buttons: [
              ('查看疲劳', () {
                final cid = _parseCid(_cidFatigue, context);
                if (cid == null) return;
                _attrCall(outKey: 'fatigue', label: '查看疲劳', run: () => _gm.fatigueStatus(cid));
              }),
              ('补满疲劳', () {
                final cid = _parseCid(_cidFatigue, context);
                if (cid == null) return;
                _attrCall(outKey: 'fatigue', label: '补满疲劳', run: () => _gm.fatigueFull(cid));
              }),
              ('设置疲劳数值', () {
                final cid = _parseCid(_cidFatigue, context);
                if (cid == null) return;
                final amount = int.tryParse(_txtFatigueAmount.text.trim()) ?? 0;
                _attrCall(outKey: 'fatigue', label: '设置疲劳数值', run: () => _gm.fatigueSet(cid, amount));
              }),
            ],
          ),
          const SizedBox(height: 12),
          _attrSection(
            title: '金币（E4–E5，角色必须离线）',
            cidController: _cidGold,
            outKey: 'gold',
            amountController: _txtGoldAmount,
            amountLabel: '金币：',
            buttons: [
              ('查看金币', () {
                final cid = _parseCid(_cidGold, context);
                if (cid == null) return;
                _attrCall(outKey: 'gold', label: '查看金币', run: () => _gm.goldStatus(cid));
              }),
              ('金币设为', () {
                final cid = _parseCid(_cidGold, context);
                if (cid == null) return;
                final amount = int.tryParse(_txtGoldAmount.text.trim()) ?? 0;
                _attrCall(outKey: 'gold', label: '金币设为', run: () => _gm.goldSet(cid, amount));
              }),
              ('金币增加', () {
                final cid = _parseCid(_cidGold, context);
                if (cid == null) return;
                final amount = int.tryParse(_txtGoldAmount.text.trim()) ?? 0;
                _attrCall(outKey: 'gold', label: '金币增加', run: () => _gm.goldAdd(cid, amount));
              }),
            ],
          ),
          const SizedBox(height: 12),
          _attrSection(
            title: '点券（E6–E7，角色必须离线）',
            cidController: _cidCera,
            outKey: 'cera',
            amountController: _txtCeraAmount,
            amountLabel: '点券：',
            buttons: [
              ('查看点券', () {
                final cid = _parseCid(_cidCera, context);
                if (cid == null) return;
                _attrCall(outKey: 'cera', label: '查看点券', run: () => _gm.ceraStatus(cid));
              }),
              ('点券设为', () {
                final cid = _parseCid(_cidCera, context);
                if (cid == null) return;
                final amount = int.tryParse(_txtCeraAmount.text.trim()) ?? 0;
                _attrCall(outKey: 'cera', label: '点券设为', run: () => _gm.ceraSet(cid, amount));
              }),
              ('点券增加', () {
                final cid = _parseCid(_cidCera, context);
                if (cid == null) return;
                final amount = int.tryParse(_txtCeraAmount.text.trim()) ?? 0;
                _attrCall(outKey: 'cera', label: '点券增加', run: () => _gm.ceraAdd(cid, amount));
              }),
            ],
          ),
          const SizedBox(height: 12),
          _attrSection(
            title: '等级（E8，角色必须离线，1–100）',
            cidController: _cidLevel,
            outKey: 'level',
            amountController: _txtLevel,
            amountLabel: '等级：',
            buttons: [
              ('设置等级', () {
                final cid = _parseCid(_cidLevel, context);
                if (cid == null) return;
                final level = int.tryParse(_txtLevel.text.trim()) ?? 1;
                _attrCall(outKey: 'level', label: '设置等级', run: () => _gm.setLevel(cid, level));
              }),
            ],
          ),
        ],
      ),
    );
  }

  Widget _attrSection({
    required String title,
    required TextEditingController cidController,
    required String outKey,
    required TextEditingController amountController,
    required String amountLabel,
    required List<(String, VoidCallback)> buttons,
  }) {
    return _section(title, [
      Row(
        children: [
          const SizedBox(width: 90, child: Text('角色编号：')),
          SizedBox(width: 160, child: TextField(controller: cidController)),
          const SizedBox(width: 12),
          SizedBox(width: 90, child: Text(amountLabel)),
          SizedBox(
            width: 140,
            child: TextField(
              controller: amountController,
              keyboardType: TextInputType.number,
            ),
          ),
          const SizedBox(width: 12),
          ...buttons.map(
            (b) => Padding(
              padding: const EdgeInsets.only(right: 8),
              child: PrimaryButton(b.$1, onPressed: b.$2),
            ),
          ),
        ],
      ),
      const SizedBox(height: 8),
      _outBox(outKey),
    ]);
  }

  // ---------- 任务（F1–F6） ----------

  Widget _buildQuestTab() {
    return _tabScroll(
      Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          _section('查看角色任务（F1）', [
            Row(
              children: [
                const SizedBox(width: 90, child: Text('角色编号：')),
                SizedBox(width: 160, child: TextField(controller: _cidQuests)),
                const SizedBox(width: 8),
                PrimaryButton(
                  '查看这个角色的任务',
                  onPressed: () {
                    final cid = _parseCid(_cidQuests, context);
                    if (cid == null) return;
                    _attrCall(
                      outKey: 'quests',
                      label: '查看角色任务',
                      run: () => _gm.quests(cid),
                    );
                  },
                ),
              ],
            ),
            const SizedBox(height: 8),
            _outBox('quests'),
          ]),
          const SizedBox(height: 12),
          _section('任务搜索（F2，需先生成索引）', [
            Row(
              children: [
                SizedBox(
                  width: 300,
                  child: TextField(
                    controller: _txtQuestSearch,
                    decoration: const InputDecoration(hintText: '任务名字或编号'),
                  ),
                ),
                const SizedBox(width: 8),
                PrimaryButton('搜索', onPressed: _doSearchQuests),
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
                child: ListView.builder(
                  itemCount: _questResults.length,
                  itemBuilder: (ctx, i) {
                    final q = _questResults[i];
                    return ListTile(
                      dense: true,
                      title: Text('${q.id}　${q.name} [${questCategory(q)}]'),
                    );
                  },
                ),
              ),
            ),
          ]),
          const SizedBox(height: 12),
          _section('完成任务（F3，离线，一次最多 50 个）', [
            Row(
              children: [
                const SizedBox(width: 90, child: Text('角色编号：')),
                SizedBox(width: 160, child: TextField(controller: _cidComplete)),
                const SizedBox(width: 8),
                Expanded(
                  child: TextField(
                    controller: _txtQuestIds,
                    decoration: const InputDecoration(
                      hintText: '任务编号，英文逗号隔开，如 1001,1002',
                    ),
                  ),
                ),
                const SizedBox(width: 8),
                PrimaryButton('完成任务', onPressed: _doQuestComplete),
              ],
            ),
            const SizedBox(height: 4),
            const HintText('只标记完成、处理转职/觉醒和称号，不发任务奖励经验/金币/物品，不授予副职业；角色必须离线。'),
            const SizedBox(height: 8),
            _outBox('quest-complete'),
          ]),
          const SizedBox(height: 12),
          _section('一键完成全部主线 / 支线（F4/F5，离线）', [
            Row(
              children: [
                const SizedBox(width: 90, child: Text('角色编号：')),
                SizedBox(width: 160, child: TextField(controller: _cidCompleteAll)),
                const SizedBox(width: 8),
                PrimaryButton('一键完成全部主线', onPressed: () => _doCompleteAll('主线')),
                const SizedBox(width: 8),
                PrimaryButton('一键完成全部支线', onPressed: () => _doCompleteAll('支线')),
              ],
            ),
            const SizedBox(height: 4),
            const HintText('先统计确认再执行，按 100 个一批；跳过已完成的；中途失败可再点一次。'),
            const SizedBox(height: 8),
            _outBox('quest-complete-all'),
          ]),
          const SizedBox(height: 12),
          _section('取消任务完成（F6，离线）', [
            Row(
              children: [
                const SizedBox(width: 90, child: Text('角色编号：')),
                SizedBox(width: 160, child: TextField(controller: _cidUncomplete)),
                const SizedBox(width: 8),
                const SizedBox(width: 90, child: Text('任务编号：')),
                SizedBox(width: 140, child: TextField(controller: _txtUncompleteId)),
                const SizedBox(width: 8),
                PrimaryButton('取消完成', onPressed: _doQuestUncomplete),
              ],
            ),
            const SizedBox(height: 4),
            const HintText(
              '待确认：本地旧树操作表里没有 quest-uncomplete，当前 FreshRoot 树里有没有未经实证；'
              '服务端没有时点按会返回服务器错误。把已完成改回未完成，可重新接；账号共享任务会同时影响同账号角色。',
            ),
            const SizedBox(height: 8),
            _outBox('quest-uncomplete'),
          ]),
        ],
      ),
    );
  }

  void _doSearchQuests() {
    if (_quests.isEmpty) {
      showMessage(
        context,
        '没找到 quests.json 索引：先用 GmWeb 生成任务索引，再把 quests.json 放到本程序 exe 旁边。',
      );
      return;
    }
    setState(() {
      _questResults = searchQuests(_quests, _txtQuestSearch.text, limit: 50);
    });
  }

  Future<void> _doQuestComplete() async {
    final cid = _parseCid(_cidComplete, context);
    if (cid == null) return;
    final ids = _txtQuestIds.text
        .split(',')
        .map((s) => int.tryParse(s.trim()))
        .whereType<int>()
        .toList();
    if (ids.isEmpty) {
      await showMessage(context, '任务编号不对：英文逗号隔开，如 1001,1002。');
      return;
    }
    if (ids.length > 50) {
      await showMessage(context, '一次最多 50 个任务。');
      return;
    }
    await _attrCall(
      outKey: 'quest-complete',
      label: '完成任务',
      run: () => _gm.questComplete(cid, ids),
    );
  }

  Future<void> _doCompleteAll(String label) async {
    final cid = _parseCid(_cidCompleteAll, context);
    if (cid == null) return;
    if (_quests.isEmpty) {
      await showMessage(context, '没找到 quests.json 索引：先用 GmWeb 生成任务索引。');
      return;
    }
    final categoryIds = _quests
        .where((q) => questCategory(q) == label)
        .map((q) => q.id)
        .toSet()
        .toList()
      ..sort();
    final r = await _gm.quests(cid);
    if (!r.success) {
      _out('quest-complete-all', '查角色任务失败：${r.error}');
      return;
    }
    final completed = <int>{};
    final data = r.data;
    if (data is Map<String, dynamic>) {
      final qs = data['quests'];
      if (qs is List) {
        for (final q in qs) {
          if (q is Map<String, dynamic>) {
            final id = gmTryGetInt(q['questId'] ?? q['id']);
            if (id != null) completed.add(id);
          }
        }
      }
    }
    final toComplete =
        categoryIds.where((id) => !completed.contains(id)).toList();
    if (!mounted) return;
    final yes = await confirmDialog(
      context,
      '一键完成全部$label：共 ${categoryIds.length} 个，已完成 '
      '${categoryIds.length - toComplete.length} 个，还要完成 ${toComplete.length} 个。\n'
      '只标记完成、处理转职/觉醒和称号，不发任务奖励。确定执行吗？',
    );
    if (!yes) return;
    final result = await _gm.completeAllQuests(
      characterId: cid,
      allQuestIds: categoryIds,
      completedIds: completed,
      sendBatch: (batch) => _gm.questComplete(cid, batch),
    );
    _out(
      'quest-complete-all',
      result.firstError.isNotEmpty
          ? '中途失败：${result.firstError}（已完成 ${result.done} 个，可再点一次继续）'
          : '全部$label完成：共完成 ${result.done} 个（本来已完成 ${result.alreadyDone} 个）。',
    );
    _log('一键完成全部$label：完成 ${result.done} 个。');
  }

  Future<void> _doQuestUncomplete() async {
    final cid = _parseCid(_cidUncomplete, context);
    final qid = int.tryParse(_txtUncompleteId.text.trim());
    if (cid == null || qid == null) {
      await showMessage(context, '角色编号或任务编号不对。');
      return;
    }
    await _attrCall(
      outKey: 'quest-uncomplete',
      label: '取消任务完成',
      run: () => _gm.questUncomplete(cid, qid),
    );
  }

  // ---------- 副本次数（G1–G3，待修复） ----------

  // ---------- 活动管理（替代原来已坏的“副本次数”子标签） ----------
  // 原来的副本次数（G1–G3）已坏：GmWeb 里它们用 SQLite 直读/直写，但数据源
  // 现在填的是 store.json（JSON 文件），SQLite 打开 JSON 文件查表必报
  // "file is not a database"。这里改成活动开关（427 奇迹缝纫机等），
  // 走 GM 管道 events-status / events-update（服务端在跑时），
  // 或直接读写 activities.json（服务端停着时）。
  Widget _buildDungeonTab() {
    return _tabScroll(
      ActivityPage(cfg: widget.cfg, onOpLog: widget.onOpLog),
    );
  }

  // ---------- 账号安全（H1–H2，待修复，无界面入口） ----------

  Widget _buildAccountTab() {
    return _tabScroll(
      Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          _section('账号安全（H1–H2）— 待修复', [
            const HintText(
              '这 2 项是 API（只供登录器调），GmWeb 界面里本来就没有入口。同样坏在 SQLite 直读/直写：'
              'FreshRoot 没有 SQLite accounts 表（账号在 store.json 里，登录按 MAC 匹配，不用密码），'
              '且 SQLite 打开 store.json 必失败。先照 GmWeb 现状留着，等服务端定新的账号方案再接。',
            ),
          ]),
          const SizedBox(height: 12),
          _section('登录验证 / 设密码（已禁用）', [
            Row(
              children: [
                const SizedBox(width: 90, child: Text('账号：')),
                const SizedBox(width: 180, child: TextField(enabled: false)),
                const SizedBox(width: 8),
                const SecondaryButton('登录验证', onPressed: null),
              ],
            ),
            const SizedBox(height: 8),
            Row(
              children: [
                const SizedBox(width: 90, child: Text('密码：')),
                const SizedBox(width: 180, child: TextField(enabled: false, obscureText: true)),
                const SizedBox(width: 8),
                const SecondaryButton('设密码（≥4 位）', onPressed: null),
              ],
            ),
          ]),
        ],
      ),
    );
  }
}
