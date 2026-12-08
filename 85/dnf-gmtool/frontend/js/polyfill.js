/** Miniblink (Blink 60) Web API polyfills loaded before Vue / app scripts. */
(function () {
  if (typeof Object.fromEntries !== "function") {
    Object.fromEntries = function (entries) {
      var res = {};
      if (!entries) return res;
      for (var i = 0; i < entries.length; i++) {
        var pair = entries[i];
        if (pair && pair.length >= 2) res[pair[0]] = pair[1];
      }
      return res;
    };
  }

  if (typeof String.prototype.replaceAll !== "function") {
    String.prototype.replaceAll = function (search, replacement) {
      return this.split(search).join(replacement);
    };
  }

  if (typeof Element !== "undefined") {
    if (!Element.prototype.setPointerCapture) {
      Element.prototype.setPointerCapture = function () {};
    }
    if (!Element.prototype.releasePointerCapture) {
      Element.prototype.releasePointerCapture = function () {};
    }
    if (!Element.prototype.hasPointerCapture) {
      Element.prototype.hasPointerCapture = function () { return false; };
    }
  }

  if (typeof Event !== "undefined" && !Event.prototype.composedPath) {
    Event.prototype.composedPath = function () {
      if (this.path && this.path.length) return Array.prototype.slice.call(this.path);
      var path = [];
      var el = this.target;
      while (el) {
        path.push(el);
        if (el === window) break;
        if (el === document) {
          path.push(window);
          break;
        }
        el = el.parentNode;
      }
      if (path.indexOf(window) < 0) path.push(window);
      return path;
    };
  }

  if (typeof window.ResizeObserver !== "function") {
    var roInstances = [];
    var roRaf = 0;
    var roTimer = null;
    var roListening = false;
    var roLastFlush = 0;
    var raf = window.requestAnimationFrame || function (fn) { return window.setTimeout(fn, 16); };

    function roIsInDoc(el) {
      return !!(el && document.body && document.body.contains(el));
    }

    function roFlush() {
      roRaf = 0;
      if (document.hidden || !roInstances.length) return;
      roLastFlush = Date.now();

      // Phase 1: batch all DOM geometry reads BEFORE invoking any callbacks (no layout thrashing)
      var pending = [];
      for (var i = roInstances.length - 1; i >= 0; i--) {
        var inst = roInstances[i];
        var targets = inst._targets;
        if (!targets.length || typeof inst._callback !== "function") continue;
        var entries = null;
        for (var j = targets.length - 1; j >= 0; j--) {
          var el = targets[j];
          if (!roIsInDoc(el)) {
            targets.splice(j, 1);
            inst._rects.splice(j, 1);
            continue;
          }
          var w = el.offsetWidth || 0;
          var h = el.offsetHeight || 0;
          var prev = inst._rects[j];
          if (w === 0 && h === 0 && prev && prev.w === 0 && prev.h === 0) {
            continue;
          }
          if (!prev || prev.w !== w || prev.h !== h) {
            inst._rects[j] = { w: w, h: h };
            if (!entries) entries = [];
            entries.push({
              target: el,
              contentRect: { width: w, height: h, top: 0, left: 0, right: w, bottom: h }
            });
          }
        }
        if (entries && entries.length) {
          pending.push({ inst: inst, entries: entries });
        }
        if (!targets.length) {
          inst.disconnect();
        }
      }

      // Phase 2: notify callbacks after all reads complete
      for (var k = 0; k < pending.length; k++) {
        try {
          pending[k].inst._callback(pending[k].entries, pending[k].inst);
        } catch (e) {}
      }
    }

    var roClickTimer = 0;

    function roSchedule() {
      if (!roInstances.length || roRaf) return;
      roRaf = raf(roFlush);
    }

    function roScheduleClick() {
      if (!roInstances.length || roClickTimer) return;
      roClickTimer = window.setTimeout(function () {
        roClickTimer = 0;
        roSchedule();
      }, 60);
    }

    function roOnTimer() {
      if (document.hidden || !roInstances.length) return;
      if (Date.now() - roLastFlush < 1200) return;
      roSchedule();
    }

    function roStartGlobal() {
      if (roListening) return;
      roListening = true;
      window.addEventListener("resize", roSchedule);
      document.addEventListener("click", roScheduleClick, true);
      roTimer = window.setInterval(roOnTimer, 1500);
    }

    function roStopGlobal() {
      if (!roListening) return;
      roListening = false;
      window.removeEventListener("resize", roSchedule);
      document.removeEventListener("click", roScheduleClick, true);
      if (roClickTimer) {
        window.clearTimeout(roClickTimer);
        roClickTimer = 0;
      }
      if (roTimer !== null) {
        window.clearInterval(roTimer);
        roTimer = null;
      }
    }

    window.ResizeObserver = function (callback) {
      this._callback = callback;
      this._targets = [];
      this._rects = [];
    };
    window.ResizeObserver.prototype.observe = function (el) {
      if (!el || this._targets.indexOf(el) >= 0) return;
      this._targets.push(el);
      this._rects.push({ w: -1, h: -1 });
      if (roInstances.indexOf(this) < 0) {
        roInstances.push(this);
        roStartGlobal();
      }
      roSchedule();
    };
    window.ResizeObserver.prototype.unobserve = function (el) {
      var idx = this._targets.indexOf(el);
      if (idx >= 0) {
        this._targets.splice(idx, 1);
        this._rects.splice(idx, 1);
      }
      if (this._targets.length === 0) this.disconnect();
    };
    window.ResizeObserver.prototype.disconnect = function () {
      this._targets = [];
      this._rects = [];
      var idx = roInstances.indexOf(this);
      if (idx >= 0) roInstances.splice(idx, 1);
      if (!roInstances.length) roStopGlobal();
    };
    window.ResizeObserver.prototype._check = roSchedule;
    /** 布局变了但不是点击 / 窗口缩放触发的（拖分隔条、收起日志）：调这个让观察者马上重算。 */
    window.__roKick = roSchedule;
  }
})();
