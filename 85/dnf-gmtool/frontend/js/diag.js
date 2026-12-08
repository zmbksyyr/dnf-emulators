/* 白屏诊断：必须在 <head> 最先加载，不依赖 Vue / gmApi / 任何 vendor。
 *
 *   1. 抓 JS 报错 / Promise 未捕获 / 资源加载失败，写进后端诊断日志（EXE 同级 log\白屏诊断.log）；
 *   2. 记录启动面包屑（哪些库加载了、页面何时 ready / load / Vue 挂载）；
 *   3. 8 秒还没渲染出界面主体，就在页面底部显示一个可读的诊断块，把「纯白屏」变成「有字可读」。
 *
 * 直接走 Miniblink 原生桥 window.__nativeInvoke（不经过 gmApi），api.js / app.js 自己炸了也照样能写回后端。
 * 没有桥（浏览器静态预览）时只留在内存里，诊断块照样能显示。
 */
(function () {
  "use strict";

  var crumbs = [];
  var diagSeq = 0;
  var envReported = false;

  function now() {
    var d = new Date();
    function p(n) { return (n < 10 ? "0" : "") + n; }
    return "[" + p(d.getHours()) + ":" + p(d.getMinutes()) + ":" + p(d.getSeconds()) + "]";
  }

  function hasBridge() {
    return typeof window.__nativeInvoke === "function";
  }

  /** 发给后端（回调 id 用 diag_ 前缀，宿主不回传结果）。 */
  function send(name, arg) {
    if (!hasBridge()) return;
    try {
      window.__nativeInvoke("diag_" + (++diagSeq), name, JSON.stringify([arg]));
    } catch (err) { /* ignore */ }
  }

  function reportEnv() {
    if (envReported || !hasBridge()) return;
    envReported = true;
    try {
      var nav = window.navigator || {};
      send("gm_diag_report", JSON.stringify({
        ua: nav.userAgent || "",
        platform: nav.platform || "",
        location: String((window.location && window.location.href) || ""),
        missing: ["gmApi", "Vue", "GmUI", "gmUtil", "gmItem"].filter(function (k) { return typeof window[k] === "undefined"; }),
      }));
    } catch (err) { /* ignore */ }
  }

  function pushCrumbs(lines) {
    if (!lines) return;
    var arr = [].concat(lines);
    for (var i = 0; i < arr.length; i += 1) {
      var line = now() + " " + arr[i];
      crumbs.push(line);
      send("gm_diag_log", line);
    }
    if (crumbs.length > 200) crumbs.splice(0, crumbs.length - 200);
  }

  function stage(name) {
    return name + (typeof window[name] !== "undefined" ? " ok" : " 缺失");
  }

  window.addEventListener("error", function (ev) {
    var t = ev && ev.target;
    if (t && t !== window && (t.tagName === "SCRIPT" || t.tagName === "LINK" || t.tagName === "IMG")) {
      pushCrumbs("[ERROR] 资源加载失败: " + t.tagName + " " + (t.src || t.href || "").split("?")[0]);
      return;
    }
    pushCrumbs("[ERROR] " + (ev.message || "未知错误") +
      (ev.filename ? " @ " + String(ev.filename).split("/").pop() + ":" + ev.lineno : "") +
      (ev.error && ev.error.stack ? "\n" + String(ev.error.stack).slice(0, 1200) : ""));
  }, true);

  window.addEventListener("unhandledrejection", function (ev) {
    var reason = ev && ev.reason;
    var msg = reason && reason.message ? reason.message : String(reason);
    pushCrumbs("[ERROR] 未捕获的 Promise: " + msg.slice(0, 500));
  });

  var showDiagTimer = setTimeout(function () {
    try {
      var app = document.getElementById("app");
      var rendered = app && app.children && app.children.length > 0 &&
        app.textContent && app.textContent.replace(/\s/g, "").length > 0;
      if (rendered) return;
      var block = document.createElement("div");
      block.id = "gm-diag-block";
      block.style.cssText = "position:fixed;left:0;bottom:0;right:0;z-index:99999;background:#1f2233;color:#eee;font:12px/1.6 Consolas,Menlo,monospace;padding:10px 14px;white-space:pre-wrap;max-height:40vh;overflow:auto;";
      block.textContent = "页面 8 秒仍未渲染。诊断日志已写入 EXE 同级的 log\\白屏诊断.log，请把该文件发给开发者。\n\n最近记录：\n" +
        (crumbs.slice(-20).join("\n") || "（暂无）");
      (document.body || document.documentElement).appendChild(block);
    } catch (e) { /* ignore */ }
  }, 8000);

  function bootCrumbs() {
    reportEnv();
    pushCrumbs([
      "diag.js 已加载",
      hasBridge() ? "Miniblink 桥 ok" : "后端通道 缺失（浏览器预览）",
      stage("gmApi"),
      stage("Vue"),
      stage("GmUI"),
      stage("gmUtil"),
      stage("gmItem"),
    ]);
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", function () {
      bootCrumbs();
      pushCrumbs("DOMContentLoaded");
    });
  } else {
    bootCrumbs();
  }

  window.addEventListener("load", function () {
    pushCrumbs("window.load 完成");
  });

  window.__gmDiag = {
    log: pushCrumbs,
    markRendered: function () {
      if (showDiagTimer) clearTimeout(showDiagTimer);
      pushCrumbs("界面已渲染 (Vue mount)");
    },
  };
})();
