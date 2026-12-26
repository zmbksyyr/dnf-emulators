if (!sessionStorage.getItem('gmPlayerAccountId')) location.replace('/gm/ui/login.html');
// 默认用新版（1.0.6 界面），旧版加 ?old 打开。
else if (!/[?&]old/.test(location.search)) location.replace('/gm/ui/v2/index.html');
// crypto.randomUUID 只在 HTTPS/localhost 存在，公网 HTTP 下补一个（getRandomValues 不受限）。
if (window.crypto && !crypto.randomUUID) {
  crypto.randomUUID = () => '10000000-1000-4000-8000-100000000000'.replace(/[018]/g, c =>
    (c ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> c / 4).toString(16));
}
