(() => {
  'use strict';
  let hostVisible = true;
  const pollers = new Set();
  const visible = () => hostVisible && !document.hidden;
  function create(work, { interval, maxInterval = 30000 }) {
    let timer, pending = false, stopped = false, requested = false, failures = 0;
    function schedule(delay) {
      clearTimeout(timer);
      if (!stopped && visible()) timer = setTimeout(run, delay);
    }
    async function run() {
      if (stopped || pending || !visible()) return;
      pending = true; requested = false;
      let delay = interval;
      try {
        const next = await work();
        failures = 0;
        if (next === false) stopped = true;
        else if (typeof next === 'number') delay = next;
      } catch {
        delay = Math.min(maxInterval, interval * 2 ** Math.min(++failures, 10));
      } finally {
        pending = false;
        if (requested) stopped = false;
        schedule(requested ? 0 : delay);
      }
    }
    const poller = {
      refresh() {
        stopped = false; failures = 0;
        if (pending) requested = true;
        else schedule(0);
      },
      visibilityChanged() {
        clearTimeout(timer);
        if (!stopped && visible()) {
          if (pending) requested = true;
          else schedule(0);
        }
      }
    };
    pollers.add(poller); schedule(interval);
    return poller;
  }
  document.addEventListener('visibilitychange', () => {
    for (const poller of pollers) poller.visibilityChanged();
  });
  window.chrome?.webview?.addEventListener('message', event => {
    if (event.data?.type !== 'host-visibility') return;
    const next = event.data.visible === true;
    if (hostVisible === next) return;
    hostVisible = next;
    for (const poller of pollers) poller.visibilityChanged();
  });
  window.GmPolling = { create };
})();
