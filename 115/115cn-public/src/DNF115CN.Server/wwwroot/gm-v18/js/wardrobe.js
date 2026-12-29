(() => {
  'use strict';

  const context = window.DNF110GMContext;
  if (!context) return;

  const $ = id => document.getElementById(id);
  const escapeHtml = value => String(value ?? '')
    .replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;').replaceAll("'", '&#039;');
  const rarityLabels = ['普通', '高级', '稀有', '神器', '史诗', '勇者', '传说'];
  const jobTags = ['swordman', 'fighter', 'gunner', 'mage', 'priest', 'at gunner', 'thief', 'at fighter', 'at mage', 'demonic swordman', 'creator mage', 'at swordman', 'knight', 'demonic lancer', 'at priest', 'gun blader', 'archer','imperial knight'];
  const previewFrames = new Map([
    [0, 39],
  ]);
  const avatarReference = { bounds: { left: -42, top: -26, right: 3, bottom: 91 }, scale: 1.65, xOffset: -16 };
  const avatarBoundsCache = new Map();
  const slots = [
    { key: 'hair', tag: 'hair avatar', label: '头部', mark: '发', side: 'right', order: 1, resource: 'hair', layers: [[2000, 'hair_a']] },
    { key: 'hat', tag: 'hat avatar', label: '帽子', mark: '帽', side: 'left', order: 1, resource: 'cap', layers: [[2500, 'cap_c']] },
    { key: 'face', tag: 'face avatar', label: '脸部', mark: '脸', side: 'right', order: 2, resource: 'face', layers: [[260, 'face_b']] },
    { key: 'breast', tag: 'breast avatar', label: '胸部', mark: '胸', side: 'left', order: 2, resource: 'neck', layers: [[1975, 'neck_x'], [600, 'neck_d']] },
    { key: 'coat', tag: 'coat avatar', label: '上衣', mark: '衣', side: 'right', order: 3, resource: 'coat', layers: [[1800, 'coat_a']] },
    { key: 'waist', tag: 'waist avatar', label: '腰带', mark: '腰', side: 'left', order: 3, resource: 'belt', layers: [[1700, 'belt_a'], [1100, 'belt_b']] },
    { key: 'pants', tag: 'pants avatar', label: '下装', mark: '裤', side: 'right', order: 4, resource: 'pants', layers: [[1500, 'pants_a'], [1300, 'pants_b']] },
    { key: 'shoes', tag: 'shoes avatar', label: '鞋子', mark: '鞋', side: 'left', order: 4, resource: 'shoes', layers: [[1400, 'shoes_a'], [1200, 'shoes_b']] },
    { key: 'skin', tag: 'skin avatar', label: '皮肤', mark: '肤', side: 'right', order: 5, resource: 'skin', layers: [[0, 'body']] },
    { key: 'aurora', tag: 'aurora avatar', label: '光环', mark: '环', side: 'left', order: 5 },
    { key: 'weapon', tag: 'weapon avatar', label: '武器', mark: '武', side: 'right', order: 6 },
  ];
  // 保留全部槽位：头发/帽子/脸/胸/上衣/腰带/下装/鞋/皮肤/光环/武器装扮
  const slotByKey = new Map(slots.map(slot => [slot.key, slot]));
  const state = {
    characterId: '',
    characterToken: 0,
    character: null,
    career: null,
    draft: null,
    activeSlot: 'hair',
    catalogMode: 'item',
    selections: new Map(),
    items: [],
    sets: [],
    total: 0,
    offset: 0,
    limit: 18,
    token: 0,
    notConfigured: false,
    batchId: newBatchId(),
    sending: false,
    searchTimer: 0,
    previewToken: 0,
    previewSignature: '',
    motion: 'town',
    xbrz: false,
    previewJob: -1,
    previewBounds: null,
    equippedWeapon: null,
    detailCache: new Map(),
    auraTimers: new Set(),
  };

  let deliverySnapshot = null, lastDelivery = null, deliveryFailed = false;
  const deliveryBar = document.createElement('div');
  deliveryBar.className = 'wardrobe-delivery-bar';
  deliveryBar.innerHTML = '<span id="wardrobe-delivery-summary">先试穿喜欢的装扮，再发送到游戏邮箱。</span>' +
    '<div><button id="wardrobe-mail-view" class="secondary" type="button" hidden>查看邮件</button>' +
    '<button id="wardrobe-review" type="button" disabled>发送当前搭配</button></div>';
  document.querySelector('.wardrobe-stage').append(deliveryBar);
  const deliveryDialog = document.createElement('dialog');
  deliveryDialog.id = 'wardrobe-delivery-dialog'; deliveryDialog.className = 'wardrobe-delivery-dialog';
  deliveryDialog.setAttribute('aria-labelledby', 'wardrobe-delivery-title');
  deliveryDialog.innerHTML = '<div class="wardrobe-delivery-heading"><h3 id="wardrobe-delivery-title">确认发送搭配</h3>' +
    '<button id="wardrobe-delivery-close" type="button" class="secondary" aria-label="关闭搭配发送窗口">×</button></div>' +
    '<p id="wardrobe-delivery-recipient"></p><div id="wardrobe-delivery-items"></div>' +
    '<div class="wardrobe-delivery-result"></div><div class="wardrobe-delivery-actions">' +
    '<button id="wardrobe-send-again" type="button" class="secondary" hidden>再发一份</button>' +
    '<button id="wardrobe-delivery-mail" type="button" class="secondary" hidden>查看邮件</button></div>';
  document.body.append(deliveryDialog);
  deliveryDialog.querySelector('.wardrobe-delivery-result').append($('wardrobe-send-status'));
  deliveryDialog.querySelector('.wardrobe-delivery-actions').append($('wardrobe-send'));
  document.querySelector('.wardrobe-send-panel').remove();
  document.querySelector('.wardrobe-tray > summary').textContent = '搭配详情';
  $('wardrobe-review').onclick = reviewWardrobe;
  $('wardrobe-delivery-close').onclick = () => { if (!state.sending) deliveryDialog.close(); };
  deliveryDialog.addEventListener('cancel', event => { if (state.sending) event.preventDefault(); });
  async function viewDeliveryMail() {
    const recipient = lastDelivery?.recipient || deliverySnapshot?.recipient;
    if (!recipient || state.sending) return;
    deliveryDialog.close(); await context.openMail(recipient);
  }
  $('wardrobe-mail-view').onclick = $('wardrobe-delivery-mail').onclick = viewDeliveryMail;
  $('wardrobe-send-again').onclick = () => {
    if (state.sending) return;
    invalidateBatch('请再次确认收件角色和搭配。'); renderMailList(); reviewWardrobe();
  };

  function newBatchId() {
    if (window.crypto?.randomUUID) return window.crypto.randomUUID();
    return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, value => {
      const random = Math.random() * 16 | 0;
      return (value === 'x' ? random : (random & 3 | 8)).toString(16);
    });
  }

  function invalidateBatch(message = '搭配已更改，可保存为本地草稿。') {
    if (deliveryDialog.open && !state.sending) deliveryDialog.close();
    deliverySnapshot = lastDelivery = null; deliveryFailed = false;
    state.batchId = newBatchId();
    state.selections.forEach(selection => { selection.sent = false; });
    $('wardrobe-send-status').classList.remove('err');
    $('wardrobe-send-status').textContent = message;
  }

  function activeSlot() {
    return slotByKey.get(state.activeSlot) || slots[0];
  }

  function jobTag() {
    const job = Number(state.career?.job ?? -1);
    return job >= 0 && job < jobTags.length ? jobTags[job] : '';
  }

  function professionName() {
    return String(state.career?.profession_name || state.character?.job || '未知职业').trim();
  }

  function hasDraft() {
    return !!state.draft && String(state.draft.characterId) === state.characterId;
  }

  function iconMarkup(item, fallback, className = 'wardrobe-item-icon', urlOverride) {
    const url = urlOverride || (item ? context.itemIconUrl(item) : '');
    return `<span class="${className}"><span aria-hidden="true">${escapeHtml(fallback)}</span><img alt=""${url ? ` data-wardrobe-icon="${escapeHtml(url)}"` : ''}></span>`;
  }

  function bindIcons(root) {
    root.querySelectorAll('[data-wardrobe-icon]').forEach(image => context.bindItemIcon(image, image.dataset.wardrobeIcon));
  }

  function normalizeJob(value) {
    return String(value || '').trim().toLowerCase().replace(/^\[/, '').replace(/\]$/, '').replace(/\s+/g, ' ');
  }

  function selectedMotion() {
    return window.DNF110BaseAppearance?.[state.career?.job]?.motions?.[state.motion];
  }

  function avatarPreviewFrame() {
    return selectedMotion()?.frames?.[0] ?? previewFrames.get(Number(state.career?.job ?? -1)) ?? 0;
  }

  function avatarFrameUrl(resource, variation, palette, layer, frame = avatarPreviewFrame()) {
    const params = new URLSearchParams({
      job: String(Number(state.career?.job ?? -1)),
      part: resource,
      variation: String(Math.max(0, Number(variation || 0))),
      palette: String(Math.max(0, Number(palette || 0))),
      layer,
      frame: String(frame),
    });
    return `/api/avatar/frame?${params}`;
  }

  function auraFrameUrl(frame) {
    const params = new URLSearchParams({
      job: String(Number(state.career?.job ?? -1)),
      path: String(frame?.image_path || ''),
      index: String(Math.max(0, Number(frame?.image_index || 0))),
      x: String(Number(frame?.x || 0)),
      y: String(Number(frame?.y || 0)),
      effect: String(frame?.graphic_effect || ''),
      render: 'additive-alpha-v4',
    });
    return `/api/avatar/aura-frame?${params}`;
  }

  function auraAnimations(selection) {
    const animations = selection?.detail?.avatar_aura_animations;
    if (!Array.isArray(animations)) return [];
    return animations.filter(animation =>
      (animation?.layer === 'front' || animation?.layer === 'back') &&
      Array.isArray(animation?.frames) && animation.frames.length);
  }

  function auraBlendMode(frame) {
    const effect = String(frame?.graphic_effect || '').trim().toLowerCase().replaceAll(/\s+/g, '');
    if (effect === 'lineardodge' || effect === 'add' || effect === 'additive') return 'screen';
    if (effect === 'multiply' || effect === 'dark') return 'multiply';
    return 'normal';
  }

  function avatarVariation(selection) {
    const variations = selection?.detail?.avatar_variations;
    if (!Array.isArray(variations) || !variations.length) return null;
    // jobTags 用空格（'gun blader'/'demonic lancer'/'imperial knight'），
    // 但 weapon_variations.gz 里 animation_job 无空格（'gunblader'/'demoniclancer'/'imperialknight'），
    // 比较时去掉所有空格再匹配
    const norm = (v) => String(v || '').trim().toLowerCase().replace(/[\s\[\]]+/g, '');
    const currentJob = norm(jobTag());
    let match = variations.find(row => norm(row?.animation_job) === currentJob);
    if (match) return match;
    // at 系职业共用基础职业武器贴图， variations 里通常只录了基础职业名
    const baseJob = currentJob.replace(/^at/, '');
    if (baseJob !== currentJob) {
      match = variations.find(row => norm(row?.animation_job) === baseJob);
      if (match) return match;
    }
    // 新职业回落
    const fallbackMap = {
      'creatormage': 'mage',
      'demonicswordman': 'swordman',
    };
    const fallback = fallbackMap[currentJob];
    if (fallback) {
      match = variations.find(row => norm(row?.animation_job) === fallback);
      if (match) return match;
    }
    return null;
  }

  function weaponGroup(selection) {
    const detail = selection?.detail;
    const avatarGroup = String(detail?.avatar_weapon_group || '').trim().toLowerCase();
    if (/^[a-z0-9_]{1,24}$/.test(avatarGroup)) return avatarGroup;
    const direct = String(detail?.item_group_name || '').trim().toLowerCase();
    if (/^[a-z0-9_]{1,24}$/.test(direct)) return direct;
    const path = String(detail?.item?.pvf_path || selection?.item?.extra?.pvf_path || '').replaceAll('\\', '/').toLowerCase();
    const match = path.match(/\/weapon\/([^/]+)\//);
    return match && /^[a-z0-9_]{1,24}$/.test(match[1]) ? match[1] : '';
  }

  function avatarLayers() {
    const layers = [];
    const defaultProfile = window.DNF110BaseAppearance?.[state.career?.job]?.parts || {};
    for (const slot of slots) {
      const selected = state.selections.get(slot.key);
      if (slot.key === 'aurora') {
        // 服务端合成模式：back/front 各合成一层，每帧一个请求，加载大幅提速
        const itemId = selected?.item?.item_id || 0;
        const all = auraAnimations(selected);
        const backCount = Math.max(0, ...all.filter(a => a.layer === 'back').map(a => a.frames.length));
        const frontCount = Math.max(0, ...all.filter(a => a.layer === 'front').map(a => a.frames.length));
        const maxAura = Math.max(backCount, frontCount);
        if (itemId && maxAura > 0) {
          for (const [grp, layer, count] of [['back', 'back', backCount], ['front', 'front', frontCount]]) {
            if (!count) continue;
            const frames = [];
            // 大帧数光环（32 帧动画）逐帧渲染耗时长，预览按 stride=2 降采样，
            // 渲染次数减半，动画时长不变（100ms/帧 × 帧数），首次加载显著提速
            const stride = count > 16 ? 2 : 1;
            for (let k = 0; k < count; k += stride) frames.push(k);
            layers.push({
              key: `aurora:${itemId}:${grp}`,
              slot,
              order: layer === 'back' ? -100 : 3000,
              aura: true,
              frames,
              auraComp: { itemId, group: grp, stride },
            });
          }
        }
        continue;
      }
      const selection = slot.key === 'weapon'
        ? (selected && avatarVariation(selected) && weaponGroup(selected) ? selected : state.equippedWeapon)
        : selected;
      const defaultPart = defaultProfile?.[slot.key];
      // A missing profile key means the base character has no avatar in this
      // slot. For example, male swordman's face variation 0 is 恶鬼面罩, while
      // female swordman's variation-0 hat is an unrelated cash-shop helmet.
      if (!selection && defaultProfile && !defaultPart) continue;
      if (slot.key === 'face' && !selection && !defaultPart) continue;
      const resource = slot.key === 'weapon' ? `weapon:${weaponGroup(selection)}` : slot.resource;
      if (!resource || resource === 'weapon:') continue;
      const variation = avatarVariation(selection);
      let sourceLayers = variation
        ? (Array.isArray(variation.layers) && variation.layers.length
          ? variation.layers.map(row => [Number(row.order || 0), String(row.name || '')])
          : slot.layers)
        : (defaultPart?.layers || slot.layers || []);
      const sourceVariation = variation ? Number(variation.variation || 0) : Number(defaultPart?.variation || 0);
      const sourcePalette = variation ? Number(variation.palette || 0) : Number(defaultPart?.palette || 0);
      for (const [order, layer] of sourceLayers) {
        if (!layer) continue;
        layers.push({
          key: `${slot.key}:${resource}:${sourceVariation}:${sourcePalette}:${layer}`,
          slot,
          order: Number(order || 0),
          resource,
          variation: sourceVariation,
          palette: sourcePalette,
          layer,
        });
      }
      // 武器 g 层补全：equ 数据的武器层常只列 a/b/c/d，站街姿态的部件在 g 层文件
      // （如弓箭手 ac_sbowg：站街帧 b 层=右侧弓身 + g 层=左侧弓身，缺 g 层会只显示一半）。
      // 无 g 层文件的武器服务端返回空帧，不影响显示。
      if (slot.key === 'weapon' && sourceLayers.length) {
        const firstLayer = String(sourceLayers[0]?.[1] || '');
        const gm = firstLayer.match(/^(.*?)[a-z]\d*$/);
        if (gm) {
          const gLayer = gm[1] + 'g';
          if (!sourceLayers.some(row => String(row[1] || '').toLowerCase() === gLayer.toLowerCase())) {
            layers.push({
              key: `${slot.key}:${resource}:${sourceVariation}:${sourcePalette}:${gLayer}`,
              slot,
              order: 200,
              resource,
              variation: sourceVariation,
              palette: sourcePalette,
              layer: gLayer,
            });
          }
        }
      }
    }
    return layers.sort((left, right) => left.order - right.order || left.key.localeCompare(right.key));
  }

  let renderer = null;
  function preview() {
    if (!renderer) renderer = new window.DNF110Studio.StudioRenderer($('wardrobe-avatar-preview'), $('wardrobe-avatar-status'));
    return renderer;
  }
  function clearAuraTimers() { renderer?.clear(); }
  function renderAvatar() {
    if (!state.character || Number(state.career?.job ?? -1) < 0) {
      renderer?.clear(); state.previewSignature = ''; $('wardrobe-avatar-status').textContent = '选择角色后开始搭配'; return;
    }
    const currentJob = Number(state.career.job), motion = selectedMotion();
    $('wardrobe-motion').disabled = !window.DNF110BaseAppearance?.[currentJob]?.motions;
    if (state.previewJob !== currentJob) { state.previewJob = currentJob; preview().fit(); }
    const layers = avatarLayers();
    const signature = state.characterId + ':' + currentJob + ':' + state.motion + '|' + layers.map(row => row.key).join('|');
    preview().setSmooth(state.xbrz);
    if (signature === state.previewSignature) return;
    state.previewSignature = signature;
    const bodyFrames = motion?.frames?.length ? motion.frames : [avatarPreviewFrame()];
    const bodyDelays = motion?.delays || [1000];
    // 光环动画帧数远多于 body 关键帧，需要把帧序列拉长让光环完整播放
    const auraLayers = layers.filter(row => row.aura && row.frames?.length);
    const maxAuraFrames = auraLayers.reduce((acc, row) => Math.max(acc, row.frames.length), 0);
    const seqLen = Math.max(bodyFrames.length, maxAuraFrames);
    const frames = [];
    const delays = [];
    for (let k = 0; k < seqLen; k++) {
      frames.push(k);
      // 光环动画正常速度 100ms/帧（降采样 stride=2 时 200ms/帧，保持动画总时长一致）
      const stride = auraLayers[0]?.auraComp?.stride || 1;
      delays.push(maxAuraFrames > 0 ? 100 * stride : (bodyDelays[k] || bodyDelays[bodyDelays.length - 1] || 100));
    }
    preview().load({ identity: state.characterId, layers, frames, delays,
      url: (layer, frame) => {
        const k = Number(frame) || 0;
        if (layer.aura && layer.auraComp) {
          // 服务端合成帧：back/front 组内按帧索引循环
          const comp = layer.auraComp;
          const count = layer.frames.length;
          const fk = count ? ((k % count) + count) % count : 0;
          return `/api/avatar/aura-comp?item_id=${comp.itemId}&job=${currentJob}&frame=${fk}&group=${comp.group}`;
        }
        if (layer.aura && Array.isArray(layer.frames) && layer.frames.length) {
          const auraFrame = layer.frames[((k % layer.frames.length) + layer.frames.length) % layer.frames.length];
          return auraFrame ? auraFrameUrl(auraFrame) : '';
        }
        // body/weapon 层：把拉长后的 k 映射回 body 关键帧
        const bodyFrame = bodyFrames[Math.min(k, bodyFrames.length - 1)];
        return avatarFrameUrl(layer.resource, layer.variation, layer.palette, layer.layer, bodyFrame);
      } });
  }

  function getItemDetail(itemId) {
    const key = String(itemId);
    if (!state.detailCache.has(key)) {
      const request = context.api(`/api/items/${encodeURIComponent(key)}/detail`)
        .catch(error => {
          state.detailCache.delete(key);
          throw error;
        });
      state.detailCache.set(key, request);
    }
    return state.detailCache.get(key);
  }

  async function hydrateSelection(slotKey, selection) {
    if (!selection?.item || !slotByKey.has(slotKey)) return;
    selection.previewLoading = true;
    selection.previewError = '';
    renderAvatar();
    try {
      const detail = await getItemDetail(selection.item.item_id);
      if (state.selections.get(slotKey) !== selection) return;
      selection.detail = detail;
      const slot = slotByKey.get(slotKey);
      if (slotKey === 'weapon' && !avatarVariation(selection)) {
        selection.previewError = '该武器装扮没有可直接预览的独立外观';
      } else if (slotKey === 'weapon' && !weaponGroup(selection)) {
        selection.previewError = '无法定位这件武器装扮的客户端贴图';
      } else if (slotKey === 'aurora' && !auraAnimations(selection).length) {
        selection.previewError = '无法定位这件光环的客户端动画素材';
      } else if (slotKey === 'aurora') {
        // 光环：detail 返回后立即后台预热 back/front 前 8 帧（不阻塞 UI）。
        // 首次冷渲染约 3-4s/帧，动画帧数多（可达 32+ 帧）时逐帧等待会累积成
        // "加载半天"，预取前 8 帧后点试穿动画可立即连贯播放，剩余帧由
        // 服务端 prewarm 续渲染。
        const itemId = selection.item.item_id;
        const job = Number(state.career?.job ?? -1);
        const anims = auraAnimations(selection);
        if (itemId && job >= 0 && anims.length) {
          for (const anim of anims) {
            const group = anim.layer === 'front' ? 'front' : 'back';
            const count = Math.min(8, Math.max(0, ...anim.frames.length ? [anim.frames.length] : [0]));
            for (let k = 0; k < count; k++) {
              fetch(`/api/avatar/aura-comp?item_id=${itemId}&job=${job}&frame=${k}&group=${group}`).catch(() => {});
            }
          }
        }
      } else if (slot.resource && !avatarVariation(selection)) {
        selection.previewError = '当前职业没有这件时装的角色贴图变体';
      }
    } catch (error) {
      if (state.selections.get(slotKey) !== selection) return;
      selection.previewError = error.message || '时装预览信息读取失败';
    } finally {
      if (state.selections.get(slotKey) !== selection) return;
      selection.previewLoading = false;
      state.previewSignature = '';
      renderAvatar();
      renderCurrentDetail();
    }
  }

  function renderHeader() {
    const character = state.character;
    const profession = professionName();
    $('wardrobe-character-summary').textContent = character
      ? `${character.name} · Lv.${character.level} · ${profession}`
      : '选择角色后开始搭配';
    $('wardrobe-character-name').textContent = character?.name || '请选择角色';
    $('wardrobe-job-name').textContent = profession;
    $('wardrobe-load-draft').disabled = !hasDraft() || state.sending;
    $('wardrobe-save-draft').disabled = !state.selections.size || state.sending;
    $('wardrobe-reset').disabled = !state.selections.size || state.sending;
  }

  function renderPartTabs() {
    const root = $('wardrobe-part-tabs');
    const setMode = state.catalogMode === 'set';
    const parts = slots.map(slot => {
      const selection = state.selections.get(slot.key);
      const isActive = !setMode && state.activeSlot === slot.key;
      return `<button class="wardrobe-part-tab${isActive ? ' active' : ''}${selection?.item ? ' equipped' : ''}" type="button" data-wardrobe-part="${slot.key}">
        <span>${escapeHtml(slot.label)}</span>${selection?.item ? '<i aria-hidden="true"></i>' : ''}
      </button>`;
    }).join('');
    root.innerHTML = parts + `<button class="wardrobe-part-tab${setMode ? ' active' : ''}" type="button" data-wardrobe-part="set"><span>套装</span></button>`;
  }

  function renderPreview() {
    const root = $('wardrobe-preview-slots');
    root.innerHTML = slots.map(slot => {
      const selection = state.selections.get(slot.key);
      const item = selection?.item;
      const rarity = Math.max(0, Math.min(6, Number(item?.rarity || 0)));
      return `<button class="wardrobe-preview-slot ${slot.side} order-${slot.order}${state.activeSlot === slot.key ? ' active' : ''}${item ? ` equipped rarity-frame-${rarity}` : ''}" type="button" data-wardrobe-part="${slot.key}" aria-label="${escapeHtml(slot.label)}${item ? `：${item.name}` : '：未选择'}">
        ${iconMarkup(item, slot.mark, 'wardrobe-preview-icon')}
        <span class="wardrobe-preview-copy"><strong>${escapeHtml(slot.label)}</strong><small class="${item ? `rarity-${rarity}` : ''}">${item ? escapeHtml(item.name) : '选择时装'}</small></span>
      </button>`;
    }).join('');
    bindIcons(root);
  }

  function renderCurrentDetail() {
    const slot = activeSlot();
    const selection = state.selections.get(slot.key);
    const item = selection?.item;
    const root = $('wardrobe-current-detail');
    if (!item) {
      root.innerHTML = `${iconMarkup(null, slot.mark, 'wardrobe-current-icon')}<div><strong>${escapeHtml(slot.label)} · 尚未选择</strong><small>从右侧时装图鉴中选择一件${escapeHtml(slot.label)}装扮。</small></div>`;
    } else {
      const rarity = Math.max(0, Math.min(6, Number(item.rarity || 0)));
      const supportsPreview = Boolean(slot.resource || slot.key === 'weapon');
      const previewState = selection.previewLoading ? ' · 正在加载穿戴预览' : selection.previewError ? ` · ${selection.previewError}` : supportsPreview ? ' · 已穿到角色预览' : ' · 暂不支持角色贴图预览';
      root.innerHTML = `${iconMarkup(item, slot.mark, `wardrobe-current-icon rarity-frame-${rarity}`)}<div><strong class="rarity-${rarity}">${escapeHtml(item.name)}</strong><small>#${escapeHtml(item.item_id)} · ${escapeHtml(slot.label)} · ${escapeHtml(rarityLabels[rarity] || '未知稀有度')}${selection.sent ? ' · 已发送' : ''}${escapeHtml(previewState)}</small></div>`;
    }
    bindIcons(root);
  }

  function renderCatalog() {
    const root = $('wardrobe-results');
    const slot = activeSlot();
    const selectedId = Number(state.selections.get(slot.key)?.item?.item_id || 0);
    if (!state.character) {
      root.innerHTML = '<div class="hint">选择角色后读取时装。</div>';
      return;
    }
    if (state.notConfigured) {
      root.innerHTML = '<div class="wardrobe-empty"><strong>客户端资源未配置</strong><span>未找到时装索引（wardrobe.sqlite），请打开原生GM工具点击一次时装工作室建立索引，后续即可正常使用；或在「连接设置」中确认客户端目录。</span></div>';
      $('wardrobe-catalog-status').textContent = '未配置';
      $('wardrobe-page-status').textContent = '0 / 0';
      $('wardrobe-prev').disabled = true;
      $('wardrobe-next').disabled = true;
      return;
    }
    if (state.catalogMode === 'set') {
      root.innerHTML = state.sets.length ? state.sets.map(set => {
        const packageItem = set.package || {};
        const source = packageItem.extra?.source;
        const reference = source === 'market' ? `商城 · ${packageItem.extra.reference}`
          : source === 'selection' ? `自选礼包 #${packageItem.extra.source_id}` : `礼包 #${packageItem.item_id}`;
        const rows = Array.isArray(set.items) ? set.items.filter(row => slotByKey.has(row?.slot) && row?.item) : [];
        const applied = rows.length > 0 && rows.every(row => Number(state.selections.get(row.slot)?.item?.item_id || 0) === Number(row.item.item_id || 0));
        const partNames = rows.map(row => slotByKey.get(row.slot)?.label || row.slot).join(' · ');
        const setIconItem = Array.isArray(set.items) ? set.items.find(r => r?.item?.item_id)?.item : null;
        return `<button class="wardrobe-set-card${applied ? ' selected' : ''}" type="button" data-wardrobe-set="${escapeHtml(packageItem.item_id)}" aria-label="${applied ? '已试穿' : '整套试穿'}${escapeHtml(packageItem.name || '时装套装')}">
          ${iconMarkup(packageItem, '套', 'wardrobe-set-icon', setIconItem ? `/api/items/${setIconItem.item_id}/icon` : '')}
          <span class="wardrobe-set-copy"><strong>${escapeHtml(packageItem.name || '未命名时装套装')}</strong><small>${escapeHtml(reference)} · ${rows.length} 件</small><em>${escapeHtml(partNames)}</em></span>
          <span class="wardrobe-set-action">${applied ? '已试穿' : '整套试穿'}</span>
        </button>`;
      }).join('') : '<div class="wardrobe-empty"><strong>没有找到可整套试穿的时装</strong><span>按当前职业展示商城套装和礼包搭配，可尝试清除搜索条件。</span></div>';
      bindIcons(root);
      const first = state.total ? state.offset + 1 : 0;
      const last = Math.min(state.offset + state.sets.length, state.total);
      $('wardrobe-catalog-status').textContent = `套装 · ${state.total} 组（含配色）`;
      $('wardrobe-page-status').textContent = `${first}-${last} / ${state.total}`;
      $('wardrobe-prev').disabled = state.offset <= 0;
      $('wardrobe-next').disabled = state.offset + state.limit >= state.total;
      $('wardrobe-clear-slot').disabled = true;
      return;
    }
    root.innerHTML = state.items.length ? state.items.map(item => {
      const rarity = Math.max(0, Math.min(6, Number(item.rarity || 0)));
      const selected = Number(item.item_id) === selectedId;
      return `<button class="wardrobe-catalog-item${selected ? ' selected' : ''}" type="button" data-wardrobe-item="${escapeHtml(item.item_id)}" aria-label="选择${escapeHtml(item.name)}">
        ${iconMarkup(item, slot.mark)}
        <span class="wardrobe-catalog-copy"><strong class="rarity-${rarity}">${escapeHtml(item.name)}</strong><small>#${escapeHtml(item.item_id)} · ${escapeHtml(rarityLabels[rarity] || '未知')}</small></span>
        <span class="wardrobe-choice">${selected ? '已穿戴' : '试穿'}</span>
      </button>`;
    }).join('') : '<div class="wardrobe-empty"><strong>没有找到时装</strong><span>可以重置筛选或关闭“当前职业”“仅永久”。</span></div>';
    bindIcons(root);
    const first = state.total ? state.offset + 1 : 0;
    const last = Math.min(state.offset + state.items.length, state.total);
    $('wardrobe-catalog-status').textContent = `${slot.label} · ${state.total} 件`;
    $('wardrobe-page-status').textContent = `${first}-${last} / ${state.total}`;
    $('wardrobe-prev').disabled = state.offset <= 0;
    $('wardrobe-next').disabled = state.offset + state.limit >= state.total;
    $('wardrobe-clear-slot').disabled = !state.selections.has(slot.key) || state.sending;
  }

  function renderCatalogMode() {
    const setMode = state.catalogMode === 'set';
    $('wardrobe-catalog').classList.toggle('set-mode', setMode);
    $('wardrobe-search').classList.toggle('set-mode', setMode);
    $('wardrobe-results').classList.toggle('set-mode', setMode);
    const rarityControl = $('wardrobe-rarity').closest('.modern-select');
    if (rarityControl) rarityControl.hidden = setMode;
    $('wardrobe-query').placeholder = setMode ? '按照套装名称或礼包 ID 搜索' : '按照名称或物品 ID 搜索';
    $('wardrobe-rarity').disabled = setMode;
    $('wardrobe-job-filter').disabled = setMode;
    $('wardrobe-permanent-filter').disabled = setMode;
    $('wardrobe-clear-slot').hidden = setMode;
  }

  function renderMailList() {
    const selected = slots
      .map(slot => ({ slot, selection: state.selections.get(slot.key) }))
      .filter(row => row.selection?.item);
    $('wardrobe-selected-count').textContent = `${selected.length} / ${slots.length}`;
    const root = $('wardrobe-mail-list');
    root.innerHTML = selected.length ? selected.map(({ slot, selection }) => {
      const item = selection.item;
      const rarity = Math.max(0, Math.min(6, Number(item.rarity || 0)));
      return `<article class="wardrobe-mail-item${selection.sent ? ' sent' : ''}" data-wardrobe-summary-slot="${slot.key}">
        ${iconMarkup(item, slot.mark)}
        <div><strong class="rarity-${rarity}">${escapeHtml(slot.label)} · ${escapeHtml(item.name)}</strong><small>#${escapeHtml(item.item_id)}${selection.sent ? ' · 已发送' : ''}</small></div>
        <button class="secondary mini" type="button" data-wardrobe-remove="${slot.key}"${state.sending ? ' disabled' : ''}>移除</button>
      </article>`;
    }).join('') : '<div class="hint">尚未选择时装。</div>';
    bindIcons(root);
    const allSent = selected.length > 0 && selected.every(row => row.selection.sent);
    $('wardrobe-send').disabled = !selected.length || state.sending || allSent;
    $('wardrobe-send').textContent = state.sending ? '正在发送…' : `${deliveryFailed ? '重试发送' : '确认发送'}（${selected.length}件）`;
    $('wardrobe-review').disabled = !selected.length || state.sending;
    $('wardrobe-review').textContent = allSent ? '查看发送结果' : `发送当前搭配${selected.length ? '（' + selected.length + '件）' : ''}`;
    $('wardrobe-delivery-summary').textContent = allSent ? `已发送给「${state.character?.name}」，请在游戏邮箱领取。` :
      selected.length ? `收件角色：${state.character?.name} · 已搭配 ${selected.length} 件` : '先试穿喜欢的装扮，再发送到游戏邮箱。';
    $('wardrobe-mail-view').hidden = !lastDelivery;
    $('wardrobe-delivery-close').disabled = state.sending;
    $('wardrobe-send-again').disabled = $('wardrobe-delivery-mail').disabled = state.sending;
    $('wardrobe-clear-all').disabled = !selected.length || state.sending;
  }

  function renderAll() {
    renderHeader();
    renderCatalogMode();
    renderPartTabs();
    renderPreview();
    renderAvatar();
    renderCurrentDetail();
    renderCatalog();
    renderMailList();
  }

  async function syncCharacter() {
    const character = context.getCharacter();
    if (!character) {
      deliveryDialog.close(); deliverySnapshot = lastDelivery = null; deliveryFailed = false;
      ++state.characterToken;
      ++state.token;
      ++state.previewToken;
      state.characterId = '';
      state.character = null;
      state.career = null;
      state.selections.clear();
      state.previewSignature = '';
      renderAll();
      return false;
    }
    if (state.characterId === String(character.character_id)) {
      state.character = character;
      state.career = context.getCareer() || state.career;
      renderHeader();
      renderAvatar();
      return true;
    }
    state.characterId = String(character.character_id);
    if (deliveryDialog.open) deliveryDialog.close();
    deliverySnapshot = lastDelivery = null; deliveryFailed = false;
    const characterToken = ++state.characterToken;
    const characterId = state.characterId;
    const isCurrent = () => characterToken === state.characterToken;
    ++state.token;
    ++state.previewToken;
    clearTimeout(state.searchTimer);
    clearAuraTimers();
    state.character = character;
    state.career = null; // 清空旧 career，下面重新加载新角色的职业信息（否则会沿用上个角色的 job）
    state.selections.clear();
    state.draft = null;
    state.equippedWeapon = null;
    state.previewSignature = '';
    state.previewBounds = null;
    renderer?.fit();
    state.motion = 'town';
    $('wardrobe-motion').value = 'town';
    state.activeSlot = 'hair';
    state.catalogMode = 'item';
    state.offset = 0;
    state.items = [];
    state.sets = [];
    state.total = 0;
    state.batchId = newBatchId();
    try {
      const profiles = await context.api('/api/avatar/base');
      if (!isCurrent()) return false;
      window.DNF110BaseAppearance = profiles;
    } catch(error) { if(isCurrent())context.toast(`基础装扮读取失败：${error.message}`,true); }
    try {
      const saved = await context.api('/api/wardrobe-drafts/' + encodeURIComponent(characterId));
      if (!isCurrent()) return false;
      state.draft = saved.draft || null;
    } catch { if (isCurrent()) state.draft = null; }
    // Show the new character's base appearance immediately, before inventory I/O.
    renderAll();
    if (!state.career) {
      try {
        const career = await context.api(`/api/characters/${encodeURIComponent(characterId)}/career`);
        if (!isCurrent()) return false;
        state.career = career;
      }
      catch (error) { if (isCurrent()) context.toast(`职业信息读取失败：${error.message}`, true); }
    }
    if (!isCurrent()) return false;
    try {
      const inventory = await context.api(`/api/characters/${encodeURIComponent(characterId)}/inventory`);
      if (!isCurrent()) return false;
      const weapon = (Array.isArray(inventory?.items) ? inventory.items : [])
        .find(item => item?.container === 'equipment' && Number(item?.slot) === 12 && Number(item?.item_id) > 0);
      if (weapon && slotByKey.has('weapon')) {
        const detail = await getItemDetail(weapon.item_id);
        if (!isCurrent()) return false;
        state.equippedWeapon = { item: weapon, detail, sent: true };
      }
    } catch {
      if (isCurrent()) state.equippedWeapon = null;
    }
    if (!isCurrent()) return false;
    $('wardrobe-send-status').textContent = hasDraft()
      ? '发现这个角色的搭配草稿，可以点击“载入草稿”。'
      : '每件装扮通过邮件发放，可在游戏邮箱批量领取。';
    renderAll();
    return true;
  }

  async function loadCatalog() {
    if (!await syncCharacter()) return;
    const token = ++state.token;
    const slot = activeSlot();
    $('wardrobe-results').innerHTML = '<div class="wardrobe-loading"><span></span><strong>正在载入时装…</strong></div>';
    $('wardrobe-catalog-status').textContent = `${state.catalogMode === 'set' ? '套装' : slot.label} · 读取中`;
    const params = new URLSearchParams({
      q: $('wardrobe-query').value.trim(),
      job: state.catalogMode === 'set' ? jobTag() : ($('wardrobe-job-filter').checked ? jobTag() : ''),
      limit: String(state.limit),
      offset: String(state.offset),
    });
    if (state.catalogMode === 'item') {
      params.set('kind', 'equipment');
      params.set('tag', slot.tag);
      params.set('rarity', $('wardrobe-rarity').value);
      params.set('expiration', $('wardrobe-permanent-filter').checked ? 'permanent' : 'all');
    }
    try {
      const page = await context.api(`/${state.catalogMode === 'set' ? 'api/avatar-sets' : 'api/items/page'}?${params}`);
      if (token !== state.token) return;
      state.notConfigured = !!(page && page.configured === false);
      if (state.catalogMode === 'set') {
        state.sets = Array.isArray(page.sets) ? page.sets : [];
        state.items = [];
      } else {
        state.items = Array.isArray(page.items) ? page.items : [];
        state.sets = [];
      }
      state.total = Number(page.total || 0);
      renderCatalog();
    } catch (error) {
      if (token !== state.token) return;
      state.items = [];
      state.sets = [];
      state.total = 0;
      $('wardrobe-results').innerHTML = `<div class="wardrobe-empty"><strong>时装读取失败</strong><span>${escapeHtml(error.message)}</span></div>`;
      $('wardrobe-catalog-status').textContent = '读取失败';
      context.toast(error.message, true);
    }
  }

  function selectPart(slotKey) {
    if (slotKey === 'set') {
      if (state.catalogMode === 'set') return;
      state.catalogMode = 'set';
      state.offset = 0;
      renderAll();
      loadCatalog();
      return;
    }
    if (!slotByKey.has(slotKey)) return;
    state.catalogMode = 'item';
    state.activeSlot = slotKey;
    state.offset = 0;
    // 光环不分职业：进光环页强制取消"只看本职业"，其他页恢复勾选
    const jobFilter = $('wardrobe-job-filter');
    if (slotKey === 'aurora') {
      state.jobFilterBeforeAura = jobFilter.checked;
      jobFilter.checked = false;
    } else if (typeof state.jobFilterBeforeAura === 'boolean') {
      jobFilter.checked = state.jobFilterBeforeAura;
    }
    renderAll();
    loadCatalog();
  }

  function selectItem(item) {
    const slot = activeSlot();
    const current = state.selections.get(slot.key);
    // 再点一次当前已穿戴的装扮 → 脱下该部位
    if (current?.item && Number(current.item.item_id) === Number(item.item_id)) {
      removeSlot(slot.key);
      return;
    }
    const selection = { item, sent: false, previewLoading: true, previewError: '' };
    state.selections.set(slot.key, selection);
    state.previewSignature = '';
    invalidateBatch(`已试穿“${item.name}”，搭配已更新。`);
    renderAll();
    hydrateSelection(slot.key, selection);
  }

  function selectSet(set) {
    const rows = (Array.isArray(set?.items) ? set.items : [])
      .filter(row => slotByKey.has(row?.slot) && Number(row?.item?.item_id || 0) > 0);
    if (!rows.length) return;
    // ★ 2026-10-19：整套试穿时保留已穿戴的武器装扮与光环，其余部位全部脱下后再穿套装；
    // 套装若自带武器/光环则覆盖保留项。
    const keep = new Map();
    for (const slotKey of ['weapon', 'aurora']) {
      const selection = state.selections.get(slotKey);
      if (selection?.item) keep.set(slotKey, selection);
    }
    state.selections.clear();
    for (const [slotKey, selection] of keep) state.selections.set(slotKey, selection);
    for (const row of rows) {
      state.selections.set(row.slot, { item: row.item, detail: row.detail, sent: false, previewLoading: !row.detail, previewError: '' });
    }
    state.activeSlot = rows[0].slot;
    state.previewSignature = '';
    invalidateBatch(`已整套试穿“${set.package?.name || '时装套装'}”的 ${rows.length} 件装扮${keep.size ? `，保留已穿戴的武器装扮与光环（${[...keep.keys()].map(k => slotByKey.get(k)?.label).join('、')}）` : ''}，可保存为本地草稿。`);
    renderAll();
    for (const row of rows) if (!row.detail) hydrateSelection(row.slot, state.selections.get(row.slot));
  }

  function removeSlot(slotKey) {
    if (!state.selections.delete(slotKey)) return;
    state.previewSignature = '';
    invalidateBatch(`${slotByKey.get(slotKey)?.label || '时装'}已脱下，搭配已更新。`);
    renderAll();
  }

  function clearAll(ask = true) {
    if (!state.selections.size) return;
    if (ask && !window.confirm('清空当前时装搭配？')) return;
    state.selections.clear();
    state.previewSignature = '';
    invalidateBatch('当前搭配已清空。');
    renderAll();
  }

  async function saveDraft() {
    if (!state.characterId || !state.selections.size) return;
    const payload = {
      version: 1,
      characterId: state.characterId,
      savedAt: new Date().toISOString(),
      items: slots.flatMap(slot => {
        const item = state.selections.get(slot.key)?.item;
        return item ? [{ slot: slot.key, item }] : [];
      }),
    };
    try {
      await context.api('/api/wardrobe-drafts/' + encodeURIComponent(payload.characterId), payload);
      if (state.characterId === payload.characterId) { state.draft = payload; renderHeader(); }
      context.toast(`已保存 ${payload.items.length} 件时装草稿。`);
    } catch (error) {
      context.toast(`草稿保存失败：${error.message}`, true);
    }
  }

  function loadDraft() {
    if (!state.characterId) return;
    try {
      const payload = state.draft;
      if (!payload || payload.version !== 1 || String(payload.characterId) !== state.characterId || !Array.isArray(payload.items)) {
        throw new Error('没有找到适用于当前角色的草稿。');
      }
      const next = new Map();
      for (const row of payload.items) {
        if (!slotByKey.has(row?.slot) || Number(row?.item?.item_id || 0) <= 0) continue;
        next.set(row.slot, { item: row.item, sent: false, previewLoading: true, previewError: '' });
      }
      if (!next.size) throw new Error('草稿中没有有效时装。');
      state.selections = next;
      state.previewSignature = '';
      invalidateBatch(`已载入 ${next.size} 件时装草稿。`);
      renderAll();
      next.forEach((selection, slotKey) => hydrateSelection(slotKey, selection));
      context.toast(`已载入 ${next.size} 件时装。`);
    } catch (error) {
      context.toast(error.message, true);
    }
  }

  async function exportShareCode() {
    const rows = [];
    for (const slot of slots) {
      const selection = state.selections.get(slot.key);
      if (!selection?.item) continue;
      const v = avatarVariation(selection);
      rows.push({ slot: slot.key, item_id: Number(selection.item.item_id), variation: Number(v?.variation ?? 0), palette: Number(v?.palette ?? 0) });
    }
    if (!rows.length) { context.toast('当前搭配为空，无法生成分享码', true); return; }
    try {
      const data = await context.api('/api/wardrobe/share/encode', { selections: rows });
      if (!data?.code) throw new Error('服务端未返回分享码');
      const input = $('wardrobe-share-input');
      input.value = data.code;
      input.focus(); input.select();
      context.toast(`分享码已生成（${data.code.length} 字符），可直接复制发给对方。`);
    } catch (error) { context.toast(`分享码生成失败：${error.message}`, true); }
  }

  async function importShareCode(code) {
    if (!state.characterId) throw new Error('请先选择角色');
    const data = await context.api('/api/wardrobe/share/decode', { code: String(code || '').trim() });
    const next = new Map();
    for (const row of (data?.selections || [])) {
      if (!slotByKey.has(row?.slot) || !row?.item || Number(row?.item?.item_id || 0) <= 0) continue;
      next.set(row.slot, { item: row.item, detail: row.detail || null, sent: false, previewLoading: !row.detail, previewError: '' });
    }
    if (!next.size) throw new Error('分享码中没有可用装扮（索引可能未更新）');
    state.selections = next;
    state.previewSignature = '';
    invalidateBatch(`已导入 ${next.size} 件装扮的分享搭配。`);
    renderAll();
    next.forEach((sel, slotKey) => hydrateSelection(slotKey, sel));
    context.toast(`已导入 ${next.size} 件装扮。`);
  }

  function mailRows() {
    const selected = slots
      .map(slot => ({ slot, selection: state.selections.get(slot.key) }))
      .filter(row => row.selection?.item);
    return selected.map(({ slot, selection }, index) => ({
      slot: `avatar-${slot.key}`,
      mail: {
        item_id: Number(selection.item.item_id),
        count: 1,
        title: `时装搭配 ${index + 1}/${selected.length} ${slot.label}`,
        body: `${state.character.name} 的时装搭配。批次 ${state.batchId.slice(0, 8)}，请在邮箱领取后手动穿戴。`,
        expire_days: 0,
        reinforce: 0,
        amplify_type: 0,
        equipment_quality: 'default',
        forging: 0,
        emblem_item_ids: [],
        enchant_bead_item_id: 0,
      },
    }));
  }

  function reviewWardrobe() {
    if (state.sending || !state.character) return;
    const selected = slots.map(slot => ({ slot, selection:state.selections.get(slot.key) })).filter(row => row.selection?.item);
    if (!selected.length) return;
    const recipient = { id:Number(state.character.character_id), name:state.character.name };
    deliverySnapshot = { recipient, requestId:state.batchId, selected };
    const sent = selected.every(row => row.selection.sent);
    $('wardrobe-delivery-title').textContent = sent ? '邮件已发送' : '确认发送搭配';
    $('wardrobe-delivery-recipient').textContent = `收件角色：「${recipient.name}」 · ${selected.length} 件时装`;
    $('wardrobe-delivery-items').innerHTML = selected.map(({ slot,selection }) =>
      `<div class="wardrobe-delivery-item">${iconMarkup(selection.item,slot.mark)}<div><strong>${escapeHtml(slot.label)} · ${escapeHtml(selection.item.name)}</strong><small>数量 × 1</small></div></div>`).join('');
    bindIcons($('wardrobe-delivery-items'));
    $('wardrobe-send').hidden = sent;
    $('wardrobe-send-again').hidden = !sent;
    $('wardrobe-delivery-mail').hidden = !sent;
    $('wardrobe-send-status').classList.remove('err');
    $('wardrobe-send-status').textContent = sent ? '搭配已发送，请在游戏邮箱领取后穿戴。' : '确认后将发送以上装扮。试穿本身不会改变角色装备。';
    renderMailList();
    if (!deliveryDialog.open) deliveryDialog.showModal();
  }

  async function sendWardrobe() {
    if (state.sending || !state.character || !deliverySnapshot || !deliveryDialog.open) return;
    const { recipient, requestId, selected } = deliverySnapshot;
    const characterId = state.character.character_id;
    if (Number(characterId) !== recipient.id || state.batchId !== requestId) { deliveryDialog.close(); return; }
    if (!selected.length || selected.every(row => row.selection.sent)) return;
    state.sending = true; renderMailList();
    $('wardrobe-send-status').classList.remove('err');
    $('wardrobe-send-status').textContent = '正在发送，请稍候…';
    try {
      await context.api(`/api/characters/${characterId}/avatar-mail`, {
        requestId, itemIds: selected.map(row => Number(row.selection.item.item_id))
      });
      if (state.character?.character_id === characterId && state.batchId === requestId) {
        selected.forEach(({slot,selection}) => { if(state.selections.get(slot.key) === selection) selection.sent = true; });
        lastDelivery = { recipient, count:selected.length, requestId };
        deliveryFailed = false;
        $('wardrobe-delivery-title').textContent = '邮件已发送';
        $('wardrobe-send-status').textContent = `已向「${recipient.name}」发送 ${selected.length} 件时装，请在游戏邮箱领取后穿戴。`;
        $('wardrobe-send').hidden = true;
        $('wardrobe-send-again').hidden = $('wardrobe-delivery-mail').hidden = false;
      }
      await context.afterMailDelivery(recipient, '时装搭配', selected.length);
    } catch(error) {
      deliveryFailed = true;
      $('wardrobe-send-status').classList.add('err');
      $('wardrobe-send-status').textContent = `暂未确认发送结果：${error.message}。搭配已保留，可安全重试，或先查看邮件核对。`;
      $('wardrobe-delivery-mail').hidden = false;
    }
    finally { state.sending = false; renderMailList(); }
  }

  $('wardrobe-part-tabs').addEventListener('click', event => { const button = event.target.closest('[data-wardrobe-part]'); if(button) selectPart(button.dataset.wardrobePart); });
  $('wardrobe-preview-slots').addEventListener('click', event => {
    const button = event.target.closest('[data-wardrobe-part]');
    if (button) selectPart(button.dataset.wardrobePart);
  });
  $('wardrobe-results').addEventListener('click', event => {
    const setButton = event.target.closest('[data-wardrobe-set]');
    if (setButton) {
      const set = state.sets.find(candidate => String(candidate?.package?.item_id) === setButton.dataset.wardrobeSet);
      if (set) selectSet(set);
      return;
    }
    const button = event.target.closest('[data-wardrobe-item]');
    if (!button) return;
    const item = state.items.find(candidate => String(candidate.item_id) === button.dataset.wardrobeItem);
    if (item) selectItem(item);
  });
  $('wardrobe-mail-list').addEventListener('click', event => {
    const remove = event.target.closest('[data-wardrobe-remove]');
    if (remove) {
      removeSlot(remove.dataset.wardrobeRemove);
      return;
    }
    const row = event.target.closest('[data-wardrobe-summary-slot]');
    if (row) selectPart(row.dataset.wardrobeSummarySlot);
  });
  $('wardrobe-search').addEventListener('submit', event => {
    event.preventDefault();
    state.offset = 0;
    loadCatalog();
  });
  $('wardrobe-query').addEventListener('input', () => {
    window.clearTimeout(state.searchTimer);
    state.searchTimer = window.setTimeout(() => {
      state.offset = 0;
      loadCatalog();
    }, 260);
  });
  ['wardrobe-rarity', 'wardrobe-job-filter', 'wardrobe-permanent-filter'].forEach(id => {
    $(id).addEventListener('change', () => {
      state.offset = 0;
      loadCatalog();
    });
  });
  $('wardrobe-filter-reset').addEventListener('click', () => {
    window.clearTimeout(state.searchTimer);
    $('wardrobe-query').value = '';
    $('wardrobe-rarity').value = '-1';
    $('wardrobe-job-filter').checked = true;
    $('wardrobe-permanent-filter').checked = true;
    state.offset = 0;
    loadCatalog();
    $('wardrobe-query').focus();
  });
  $('wardrobe-prev').addEventListener('click', () => {
    state.offset = Math.max(0, state.offset - state.limit);
    loadCatalog();
  });
  $('wardrobe-next').addEventListener('click', () => {
    if (state.offset + state.limit >= state.total) return;
    state.offset += state.limit;
    loadCatalog();
  });
  $('wardrobe-clear-slot').addEventListener('click', () => removeSlot(state.activeSlot));
  $('wardrobe-clear-all').addEventListener('click', () => clearAll(true));
  $('wardrobe-reset').addEventListener('click', () => clearAll(true));
  $('wardrobe-save-draft').addEventListener('click', saveDraft);
  $('wardrobe-load-draft').addEventListener('click', loadDraft);
  $('wardrobe-export-share').addEventListener('click', exportShareCode);
  $('wardrobe-import-share').addEventListener('click', () => {
    const input = $('wardrobe-share-input');
    const code = input.value.trim();
    if (!code) { context.toast('请先在输入框中粘贴分享码', true); input.focus(); return; }
    importShareCode(code).catch(error => context.toast(`分享码导入失败：${error.message}`, true));
  });
  $('wardrobe-share-input').addEventListener('keydown', event => {
    if (event.key === 'Enter' && event.target.value.trim()) {
      importShareCode(event.target.value.trim()).catch(error => context.toast(`分享码导入失败：${error.message}`, true));
    }
  });
  $('wardrobe-share-copy').addEventListener('click', async () => {
    const input = $('wardrobe-share-input');
    const code = input.value.trim();
    if (!code) { context.toast('分享码为空，请先生成或粘贴分享码', true); return; }
    try {
      await navigator.clipboard.writeText(code);
      context.toast('分享码已复制');
    } catch {
      input.focus(); input.select(); input.setSelectionRange(0, input.value.length);
      document.execCommand('copy');
      context.toast('分享码已复制');
    }
  });
  $('wardrobe-send').addEventListener('click', sendWardrobe);
  $('wardrobe-motion').addEventListener('change', event => {
    if (!['town','dungeon'].includes(event.target.value)) return;
    state.motion = event.target.value;
    state.previewSignature = '';
    renderAvatar();
  });
  $('wardrobe-xbrz').addEventListener('change', event => {
    state.xbrz = event.target.checked;
    preview().setSmooth(state.xbrz);
  });
  $('wardrobe-avatar-zoom-out').addEventListener('click', () => {
    const current = preview();
    current.setZoom(Math.round((current.zoom - .1) * 100) / 100);
  });
  $('wardrobe-avatar-zoom-in').addEventListener('click', () => {
    const current = preview();
    current.setZoom(Math.round((current.zoom + .1) * 100) / 100);
  });
  document.querySelector('[data-tool-tab="wardrobe"]')?.addEventListener('click', async () => {
    if (await syncCharacter()) loadCatalog();
  });
  document.addEventListener('dnf110:character-selected', () => {
    if (!document.querySelector('[data-panel="wardrobe"]').hidden) {
      syncCharacter(); // 角色切换时重新加载 career/job，否则 jobTag() 还是旧职业 → 武器 variation 匹配不上
      loadCatalog();
    }
  });

  renderAll();
})();
