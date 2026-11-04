window.renderStartupProgress = function (report) {
  const $ = id => document.getElementById(id);
  const card = $('startup-progress');
  card.hidden = !report;
  if (!report) return;
  const percent = Math.max(0, Math.min(100, Number(report.percent) || 0));
  const failed = report.state === 'Failed' || report.state === 'Cancelled';
  card.dataset.state = failed ? 'failed' : report.active ? 'running' : 'complete';
  $('startup-stage').textContent = (failed ? '未完成 · ' : '') + report.stage;
  $('startup-percent').textContent = percent + '%';
  $('startup-bar').value = percent;
  $('startup-detail').textContent = report.detail || (failed ? '请查看启动日志' : '操作已完成');
  const seconds = Math.max(0, Number(report.seconds) || 0);
  $('startup-elapsed').textContent = '已用 ' + Math.floor(seconds / 60) + ' 分 ' + seconds % 60 + ' 秒';
};
