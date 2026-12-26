(() => {
  const checkbox = document.getElementById('quick-room-enabled');
  const status = document.getElementById('quick-room-status');
  let connected = false;
  window.chrome?.webview?.addEventListener('message', ({ data }) => {
    if (data?.type === 'quick-room-state') {
      connected = true; checkbox.disabled = false; checkbox.checked = data.enabled === true;
      status.textContent = checkbox.checked ? '快捷键已开启，仅在游戏窗口中生效。' : '快捷键已关闭。';
    } else if (data?.type === 'quick-room-result' && typeof data.message === 'string') {
      status.textContent = data.message;
    }
  });
  checkbox.onchange = () => {
    if (!connected) { checkbox.checked = false; return; }
    window.chrome.webview.postMessage({ type: 'quick-room-toggle', enabled: checkbox.checked });
  };
  window.chrome?.webview?.postMessage({ type: 'quick-room-ready' });
  for (const button of document.querySelectorAll('[data-test-growth]')) {
    button.onclick = () => {
      if (!selected) { message('请先选择角色。', 'error'); return; }
      if (button.dataset.testGrowth === 'level' && selected.level >= Number(button.dataset.value)) {
        message('当前角色已达到目标等级。'); return;
      }
      GmProgression.open(button.dataset.testGrowth, button.dataset.value === undefined ? null : Number(button.dataset.value));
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
  paradoxTickets.onsubmit = event => {
    event.preventDefault();
    if (!selected) { message('请先选择角色。', 'error'); return; }
    if (!paradoxTickets.reportValidity()) return;
    const value = Number(document.getElementById('paradox-main-ticket-count').value);
    if (Number.isInteger(value) && value >= 1 && value <= 65535) manage('paradox-main-tickets', { value });
  };
  // 2662 simulator seals and treasure boxes are account-wide too.
  for (const button of document.querySelectorAll('[data-egs-seals],[data-egs-box]')) {
    button.onclick = () => {
      if (!selected) { message('请先选择角色。', 'error'); return; }
      if (button.dataset.egsSeals) manage('egs-seals', { value: Number(button.dataset.egsSeals) });
      else manage('egs-box', { value: Number(button.dataset.egsBox) });
    };
  }
})();
