(function () {
  'use strict';

  var DATA = window.SKILL_DATA || { meta: {}, jobs: [], skills: [] };
  var JOBS = DATA.jobs || [];
  var SKILLS = (DATA.skills || []).map(function (row) {
    return { job: row[0], id: row[1], name: row[2], level: row[3], type: row[4], file: row[5] };
  });
  var TYPE_NAME = { 0: '被动', 1: '主动', 2: 'vp1', 3: 'vp2', 4: '默认' };

  var state = {
    types: { attack: true, range: false },
    mode: 'range',
    rows: [{ start: '15', end: '15', attack: '5', range: '15' }],
    activeOnly: false,
    jobFilter: 'all',
    typeFilter: 'active',
    query: '',
    selected: [],
    defAttack: '15',
    defRange: '15'
  };

  var $ = function (id) { return document.getElementById(id); };

  /* ---------- 数据头部 ---------- */
  var meta = DATA.meta || {};
  if (meta.sha256) {
    $('pkgPill').innerHTML = '包已核对 · ' + meta.bytes.toLocaleString('en-US') +
      ' B · SHA256 <code>' + meta.sha256.slice(0, 12) + '…</code>';
  }
  $('dataPill').textContent = (meta.skillCount || SKILLS.length) + ' 个技能 · ' +
    (meta.optionSampleCount || 2385) + ' 份词条样本';
  $('footMeta').textContent = (meta.pvf || 'Script.pvf') + ' · ' + meta.sha256 +
    ' · 技能表生成于 ' + (meta.generated || '—');

  /* ---------- 工具函数 ---------- */
  function esc(s) {
    return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  }

  function num(v) {
    return typeof v === 'string' ? v.trim() : String(v);
  }

  function isNum(v) {
    return /^-?\d+(\.\d+)?$/.test(num(v));
  }

  function jobOf(i) { return JOBS[i] || { label: '?', token: '?' }; }

  function toast(msg) {
    var el = $('toast');
    el.textContent = msg;
    el.classList.add('show');
    clearTimeout(el._t);
    el._t = setTimeout(function () { el.classList.remove('show'); }, 1600);
  }

  /* ---------- 预览高亮 ---------- */
  function highlight(text) {
    return text.split('\n').map(function (line) {
      var e = esc(line)
        .replace(/`([^`]*)`/g, '<span class="q">`$1`</span>')
        .replace(/(^|[\t ])(-?\d+(?:\.\d+)?)(?=[\t ]|$)/g, '$1<span class="num">$2</span>');
      if (/^\s*\[[^\]]+\]\s*$/.test(line)) {
        e = '<span class="tag">' + e + '</span>';
      }
      return e;
    }).join('\n');
  }

  /* ---------- 生成 ---------- */
  function buildRangeSection() {
    if (state.mode === 'range') {
      return state.rows.map(function (r) {
        return '[skill data up]\n' +
          '`[all]`\n' +
          '`[level range]`\n' +
          num(r.start) + '\t' + num(r.end) + '\t`[all]`\n' +
          '`[skill scale data]`\n' +
          '0\t`%`\n' +
          num(r.range) + '\t\n' +
          '[/skill data up]';
      }).join('\n\n');
    }
    return state.selected.map(function (s) {
      return '[skill data up]\n' +
        '`[' + jobOf(s.job).token + ']`\n' +
        s.id + '\t`[all]`\n' +
        '`[skill scale data]`\n' +
        '0\t`%`\n' +
        num(s.range) + '\t\n' +
        '[/skill data up]';
    }).join('\n\n');
  }

  function buildAttackSection() {
    if (state.mode === 'range') {
      var cells = [];
      state.rows.forEach(function (r) {
        cells.push(num(r.start), num(r.end), num(r.attack));
      });
      var line = cells.join('\t') + '\t';
      if (state.activeOnly) {
        line = num(state.rows[0].start) + '\t' + num(state.rows[0].end) + '\t' +
          num(state.rows[0].attack) + '\t`active`';
      }
      return '[combat info]\n\n[skill attack data rate]\n' + line +
        '\n[/skill attack data rate]\n\n[/combat info]';
    }
    var list = state.selected;
    var lines = ['`' + jobOf(list[0].job).token + '`'];
    list.forEach(function (s, i) {
      var l = s.id + '\t' + num(s.attack) + '\t';
      if (i < list.length - 1) l += '`' + jobOf(list[i + 1].job).token + '`';
      lines.push(l);
    });
    return '[combat info]\n\n[skill index attack data rate]\n' + lines.join('\n') +
      '\n[/skill index attack data rate]\n\n[/combat info]';
  }

  function validate() {
    var errs = [];
    if (!state.types.attack && !state.types.range) errs.push('至少选择一种词条类型。');
    if (state.mode === 'range') {
      if (!state.rows.length) errs.push('至少添加一段等级区间。');
      state.rows.forEach(function (r, i) {
        ['start', 'end'].forEach(function (k) {
          if (!isNum(r[k])) errs.push('第 ' + (i + 1) + ' 段：' + (k === 'start' ? '起始' : '结束') + '等级不是数字。');
        });
        if (isNum(r.start) && isNum(r.end) && Number(r.start) > Number(r.end)) {
          errs.push('第 ' + (i + 1) + ' 段：起始等级大于结束等级。');
        }
        if (state.types.attack && !isNum(r.attack)) errs.push('第 ' + (i + 1) + ' 段：攻击力数值不是数字。');
        if (state.types.range && !isNum(r.range)) errs.push('第 ' + (i + 1) + ' 段：范围数值不是数字。');
      });
      if (state.activeOnly && state.types.attack && state.rows.length > 1) {
        errs.push('「仅主动技能」只在单段攻击力时验证过；多段请取消该勾选。');
      }
    } else {
      if (!state.selected.length) errs.push('至少选择一个技能。');
      state.selected.forEach(function (s) {
        if (state.types.attack && !isNum(s.attack)) errs.push('技能 ' + s.id + '：攻击力数值不是数字。');
        if (state.types.range && !isNum(s.range)) errs.push('技能 ' + s.id + '：范围数值不是数字。');
      });
    }
    return errs;
  }

  function renderPreview() {
    var errs = validate();
    var box = $('errorBox');
    if (errs.length) {
      box.classList.add('show');
      box.innerHTML = errs.slice(0, 4).map(esc).join('<br>');
      $('preview').textContent = '// 参数不完整，先修正左侧输入';
      $('copyBtn').disabled = true;
      return '';
    }
    box.classList.remove('show');
    $('copyBtn').disabled = false;

    var parts = [];
    if (state.types.range) parts.push(buildRangeSection());
    if (state.types.attack) parts.push(buildAttackSection());
    var text = parts.join('\n\n');
    $('preview').innerHTML = highlight(text);
    return text;
  }

  /* ---------- 等级区间表 ---------- */
  function renderSegs() {
    var showAttack = state.types.attack;
    var showRange = state.types.range;
    document.querySelectorAll('.colAttack').forEach(function (el) { el.hidden = !showAttack; });
    document.querySelectorAll('.colRange').forEach(function (el) { el.hidden = !showRange; });

    var body = $('segBody');
    body.innerHTML = state.rows.map(function (r, i) {
      return '<tr>' +
        '<td><input type="number" data-i="' + i + '" data-k="start" value="' + esc(r.start) + '" min="1" max="150"></td>' +
        '<td><input type="number" data-i="' + i + '" data-k="end" value="' + esc(r.end) + '" min="1" max="150"></td>' +
        '<td class="colAttack"' + (showAttack ? '' : ' hidden') + '><input type="text" data-i="' + i + '" data-k="attack" value="' + esc(r.attack) + '"></td>' +
        '<td class="colRange"' + (showRange ? '' : ' hidden') + '><input type="text" data-i="' + i + '" data-k="range" value="' + esc(r.range) + '"></td>' +
        '<td><button type="button" class="icon-btn" data-del="' + i + '" title="删除该段">×</button></td>' +
        '</tr>';
    }).join('');

    $('activeOnlyWrap').style.display = (showAttack && state.mode === 'range') ? '' : 'none';
  }

  /* ---------- 技能选择 ---------- */
  function skillMatches(s) {
    if (state.jobFilter !== 'all' && s.job !== Number(state.jobFilter)) return false;
    if (state.typeFilter === 'active' && s.type !== 1) return false;
    if (state.typeFilter === 'passive' && s.type !== 0) return false;
    if (state.query) {
      var q = state.query.toLowerCase();
      return s.name.toLowerCase().indexOf(q) >= 0 || String(s.id) === q;
    }
    return true;
  }

  function isSelected(s) {
    return state.selected.some(function (x) { return x.job === s.job && x.id === s.id; });
  }

  function renderSkillList() {
    var all = SKILLS.filter(skillMatches);
    var limit = 150;
    var shown = all.slice(0, limit);
    var list = $('skillList');
    if (!shown.length) {
      list.innerHTML = '<div class="empty">没有匹配的技能</div>';
    } else {
      list.innerHTML = shown.map(function (s, idx) {
        var on = isSelected(s);
        return '<div class="skill-item' + (on ? ' on' : '') + '" data-idx="' + SKILLS.indexOf(s) + '">' +
          '<input type="checkbox"' + (on ? ' checked' : '') + ' tabindex="-1">' +
          '<div class="nm">' + esc(s.name) + '<small>#' + s.id + '</small></div>' +
          '<div class="meta">' + esc(jobOf(s.job).label) + ' · Lv.' + (s.level >= 0 ? s.level : '—') + ' · ' + TYPE_NAME[s.type] + '</div>' +
          '</div>';
      }).join('');
    }
    $('skillListHint').textContent = '共 ' + all.length + ' 条' +
      (all.length > limit ? '，当前显示前 ' + limit + ' 条，继续输入可缩小范围' : '') + '。';
  }

  function renderSelected() {
    var showAttack = state.types.attack;
    var showRange = state.types.range;
    var body = $('selectedBody');
    if (!state.selected.length) {
      body.innerHTML = '<tr><td colspan="6" class="empty">尚未选择技能</td></tr>';
      return;
    }
    body.innerHTML = state.selected.map(function (s, i) {
      return '<tr>' +
        '<td>' + esc(jobOf(s.job).label) + '</td>' +
        '<td>' + esc(s.name) + ' <small style="color:#6b7280">#' + s.id + '</small></td>' +
        '<td>' + s.id + '</td>' +
        '<td class="colAttack"' + (showAttack ? '' : ' hidden') + '><input type="text" data-si="' + i + '" data-sk="attack" value="' + esc(s.attack) + '"></td>' +
        '<td class="colRange"' + (showRange ? '' : ' hidden') + '><input type="text" data-si="' + i + '" data-sk="range" value="' + esc(s.range) + '"></td>' +
        '<td><button type="button" class="icon-btn" data-rm="' + i + '" title="移除">×</button></td>' +
        '</tr>';
    }).join('');
  }

  function refresh() {
    renderSegs();
    renderSkillList();
    renderSelected();
    $('defaultsPanel').style.display = state.mode === 'skill' ? '' : 'none';
    $('rangePane').hidden = state.mode !== 'range';
    $('skillPane').hidden = state.mode !== 'skill';
    $('modeRange').classList.toggle('on', state.mode === 'range');
    $('modeSkill').classList.toggle('on', state.mode === 'skill');
    $('modeRange').setAttribute('aria-selected', state.mode === 'range');
    $('modeSkill').setAttribute('aria-selected', state.mode === 'skill');
    $('typeAttackBox').classList.toggle('on', state.types.attack);
    $('typeRangeBox').classList.toggle('on', state.types.range);
    renderPreview();
  }

  /* ---------- 事件 ---------- */
  $('typeAttack').addEventListener('change', function (e) {
    state.types.attack = e.target.checked;
    refresh();
  });
  $('typeRange').addEventListener('change', function (e) {
    state.types.range = e.target.checked;
    refresh();
  });

  $('modeRange').addEventListener('click', function () { state.mode = 'range'; refresh(); });
  $('modeSkill').addEventListener('click', function () { state.mode = 'skill'; refresh(); });

  $('segBody').addEventListener('input', function (e) {
    var t = e.target;
    if (t.dataset.i === undefined) return;
    state.rows[Number(t.dataset.i)][t.dataset.k] = t.value;
    renderPreview();
  });

  $('segBody').addEventListener('click', function (e) {
    var t = e.target;
    if (t.dataset.del === undefined) return;
    state.rows.splice(Number(t.dataset.del), 1);
    if (!state.rows.length) state.rows.push({ start: '1', end: '100', attack: '15', range: '15' });
    refresh();
  });

  $('addSeg').addEventListener('click', function () {
    var last = state.rows[state.rows.length - 1];
    var start = last && isNum(last.end) ? String(Number(last.end) + 5) : '1';
    state.rows.push({ start: start, end: start, attack: last ? last.attack : '15', range: last ? last.range : '15' });
    refresh();
  });

  $('activeOnly').addEventListener('change', function (e) {
    state.activeOnly = e.target.checked;
    renderPreview();
  });

  $('jobFilter').addEventListener('change', function (e) {
    state.jobFilter = e.target.value;
    renderSkillList();
  });
  $('typeFilter').addEventListener('change', function (e) {
    state.typeFilter = e.target.value;
    renderSkillList();
  });
  $('skillSearch').addEventListener('input', function (e) {
    state.query = e.target.value.trim();
    renderSkillList();
  });

  $('skillList').addEventListener('click', function (e) {
    var item = e.target.closest('.skill-item');
    if (!item) return;
    var s = SKILLS[Number(item.dataset.idx)];
    var at = state.selected.findIndex(function (x) { return x.job === s.job && x.id === s.id; });
    if (at >= 0) {
      state.selected.splice(at, 1);
    } else {
      state.selected.push({
        job: s.job, id: s.id, name: s.name,
        attack: isNum(state.defAttack) ? state.defAttack : '15',
        range: isNum(state.defRange) ? state.defRange : '15'
      });
    }
    renderSkillList();
    renderSelected();
    renderPreview();
  });

  $('selectedBody').addEventListener('input', function (e) {
    var t = e.target;
    if (t.dataset.si === undefined) return;
    state.selected[Number(t.dataset.si)][t.dataset.sk] = t.value;
    renderPreview();
  });

  $('selectedBody').addEventListener('click', function (e) {
    var t = e.target;
    if (t.dataset.rm === undefined) return;
    state.selected.splice(Number(t.dataset.rm), 1);
    renderSkillList();
    renderSelected();
    renderPreview();
  });

  $('defAttack').addEventListener('input', function (e) { state.defAttack = e.target.value.trim(); });
  $('defRange').addEventListener('input', function (e) { state.defRange = e.target.value.trim(); });

  $('copyBtn').addEventListener('click', function () {
    var errs = validate();
    if (errs.length) { toast('参数不完整'); return; }
    var parts = [];
    if (state.types.range) parts.push(buildRangeSection());
    if (state.types.attack) parts.push(buildAttackSection());
    var text = parts.join('\n\n');
    function done() { toast('已复制 ' + text.length + ' 字符'); }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(done, fallback);
    } else {
      fallback();
    }
    function fallback() {
      var ta = document.createElement('textarea');
      ta.value = text;
      ta.style.position = 'fixed';
      ta.style.opacity = '0';
      document.body.appendChild(ta);
      ta.select();
      try { document.execCommand('copy'); done(); } catch (err) { toast('复制失败，请手动选中'); }
      document.body.removeChild(ta);
    }
  });

  /* ---------- 初始化 ---------- */
  JOBS.forEach(function (j, i) {
    var opt = document.createElement('option');
    opt.value = String(i);
    opt.textContent = j.label + (j.tokenVerified ? '' : '（token 未验证）');
    $('jobFilter').appendChild(opt);
  });

  refresh();
})();
