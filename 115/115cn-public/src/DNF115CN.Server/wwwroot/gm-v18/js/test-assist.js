(() => {
  for (const button of document.querySelectorAll('[data-test-growth]')) {
    button.onclick = () => {
      if (!selected) { message('请先选择角色。', 'error'); return; }
      if (button.dataset.testGrowth === 'level' && selected.level >= Number(button.dataset.value)) {
        message('当前角色已达到目标等级。'); return;
      }
      GmProgression.open(button.dataset.testGrowth, Number(button.dataset.value));
    };
  }
  // 2833 town board energy is account-wide; manage() keeps the request id for a retry of the same click.
  for (const button of document.querySelectorAll('[data-band-energy]')) {
    button.onclick = () => {
      if (!selected) { message('请先选择角色。', 'error'); return; }
      manage('band-energy', { value: Number(button.dataset.bandEnergy) });
    };
  }
  // 2763 season pass exp is account-wide as well.
  for (const button of document.querySelectorAll('[data-pass-exp]')) {
    button.onclick = () => {
      if (!selected) { message('请先选择角色。', 'error'); return; }
      manage('pass-exp', { value: Number(button.dataset.passExp) });
    };
  }
  const paradoxTickets = document.getElementById('paradox-main-ticket-form');
  if (paradoxTickets) {
    paradoxTickets.onsubmit = event => {
      event.preventDefault();
      if (!selected) { message('请先选择角色。', 'error'); return; }
      if (!paradoxTickets.reportValidity()) return;
      const value = Number(document.getElementById('paradox-main-ticket-count').value);
      if (Number.isInteger(value) && value >= 1 && value <= 65535) manage('paradox-main-tickets', { value });
    };
  }
  // 2662 simulator seals and treasure boxes are account-wide too.
  for (const button of document.querySelectorAll('[data-egs-seals],[data-egs-box]')) {
    button.onclick = () => {
      if (!selected) { message('请先选择角色。', 'error'); return; }
      if (button.dataset.egsSeals) manage('egs-seals', { value: Number(button.dataset.egsSeals) });
      else manage('egs-box', { value: Number(button.dataset.egsBox) });
    };
  }

  // ---- 快速换房（顺图）：原生 UI = Alt+方向键开关 + 状态文案 ----
  const enabledBox = document.getElementById('quick-room-enabled');
  const statusLine = document.getElementById('quick-room-status');
  if (enabledBox && statusLine) {
    const fmt = (d) => {
      const s = ['未开启。开启后按 Alt + 方向键，即可让当前在线角色快速切换房间。'];
      if (d.serverReady) {
        if (d.enabled) {
          s.length = 0;
          s.push('已开启：已同步原生登录器热键，Alt + 方向键换房（关闭 GM 工具后依然生效，需保持登录器运行）。');
          if (d.lastTime && d.lastMessage) {
            const t = new Date(d.lastTime * 1000);
            const hm = t.toTimeString().slice(0, 5);
            const tag = d.lastOk ? '成功' : '失败';
            s.push(`最近一次（${hm} · ${tag}）：${d.lastMessage}`);
          }
        } else {
          s.push('服务端已就绪，可随时开启。');
        }
      } else {
        s.push('未检测到服务端进程，换房不可用。请先启动服务端。');
      }
      return s.join(' ');
    };
    const renderStatus = (d) => {
      if (d && d.disabled) {
        const card = document.querySelector('.quick-room-card');
        if (card) card.style.display = 'none';
        return;
      }
      if (d) {
        enabledBox.checked = !!d.enabled;
        statusLine.textContent = fmt(d);
      }
    };
    enabledBox.onchange = async () => {
      try {
        const r = await fetch('/api/quick-room/toggle', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ enabled: enabledBox.checked }),
        });
        const d = await r.json();
        if (d.ok && d.status) {
          renderStatus(d.status);
          message(d.message || '操作成功。');
        } else {
          enabledBox.checked = !enabledBox.checked;
          message(d.message || '切换失败。', 'error');
        }
      } catch (e) {
        enabledBox.checked = !enabledBox.checked;
        message('快速换房开关失败：' + e, 'error');
      }
    };
    const pollStatus = async () => {
      try {
        const r = await fetch('/api/quick-room/status');
        renderStatus(await r.json());
      } catch (e) { /* 服务暂不可达，保持现状 */ }
    };
    pollStatus();
    setInterval(pollStatus, 3000);
  }
})();
