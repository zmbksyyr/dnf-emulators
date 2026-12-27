(function (global) {
  'use strict';
  // URLs are stable within a page; setup changes and index rebuilds reload it.
  // Retain compressed blobs across outfits, with limits on both bytes and entries.
  class SpriteBlobCache {
    constructor(maxBytes = 32 * 1024 * 1024, maxEntries = 1024) {
      this.maxBytes = maxBytes; this.maxEntries = maxEntries;
      this.entries = new Map(); this.bytes = 0;
    }
    get(url) {
      const blob = this.entries.get(url);
      if (blob) { this.entries.delete(url); this.entries.set(url, blob); }
      return blob;
    }
    set(url, blob) {
      if (blob.size > this.maxBytes) return;
      const previous = this.entries.get(url);
      if (previous) { this.bytes -= previous.size; this.entries.delete(url); }
      this.entries.set(url, blob); this.bytes += blob.size;
      while (this.bytes > this.maxBytes || this.entries.size > this.maxEntries) {
        const oldest = this.entries.keys().next().value;
        this.bytes -= this.entries.get(oldest).size; this.entries.delete(oldest);
      }
    }
    clear() { this.entries.clear(); this.bytes = 0; }
  }
  function frameAt(delays, elapsed) {
    const total = delays.reduce((sum, delay) => sum + delay, 0);
    if (!(total > 0)) return 0;
    let time = ((elapsed % total) + total) % total;
    for (let index = 0; index < delays.length; index++) {
      if (time < delays[index]) return index;
      time -= delays[index];
    }
    return 0;
  }
  function unionBounds(bounds, next) {
    if (!next) return bounds;
    return bounds ? { left: Math.min(bounds.left, next.left), top: Math.min(bounds.top, next.top),
      right: Math.max(bounds.right, next.right), bottom: Math.max(bounds.bottom, next.bottom) } : { ...next };
  }
  function alphaBounds(pixels, width, height) {
    let left = width, top = height, right = 0, bottom = 0;
    for (let y = 0; y < height; y++) for (let x = 0; x < width; x++)
      if (pixels[(y * width + x) * 4 + 3] > 0) {
        left = Math.min(left, x); top = Math.min(top, y);
        right = Math.max(right, x + 1); bottom = Math.max(bottom, y + 1);
      }
    return right > left ? { left: left - width / 2, top: top - height / 2,
      right: right - width / 2, bottom: bottom - height / 2 } : null;
  }
  function fittedScale(width, height, spriteWidth, spriteHeight, zoom = 1) {
    const fit = Math.max(.05, Math.min(width / spriteWidth, height / spriteHeight));
    return fit >= 1 ? Math.max(1, Math.floor(fit * zoom)) : fit * zoom;
  }
  const math = { frameAt, unionBounds, alphaBounds, fittedScale, SpriteBlobCache };
  if (typeof module !== 'undefined' && module.exports) module.exports = math;
  if (!global.document) return;

  class StudioRenderer {
    constructor(root, status) {
      this.root = root; this.status = status;
      this.canvas = document.createElement('canvas');
      this.canvas.setAttribute('aria-label', '角色动态预览');
      root.replaceChildren(this.canvas);
      this.context = this.canvas.getContext('2d');
      this.generation = 0; this.controller = new AbortController();
      this.imageBlobs = new SpriteBlobCache();
      this.frames = []; this.smoothed = []; this.sequence = []; this.delays = [1000];
      this.zoom = 1; this.elapsed = 0; this.pan = { x: 0, y: 0 };
      this.playing = !matchMedia('(prefers-reduced-motion: reduce)').matches;
      this.smooth = false; this.hostVisible = true; this.dirty = true;
      this.lastTime = performance.now(); this.lastFrame = -1; this.lastDpr = 0;
      this.resize = new ResizeObserver(() => { this.dirty = true; });
      this.resize.observe(root);
      this.visibility = () => { this.lastTime = performance.now(); this.dirty = true; };
      document.addEventListener('visibilitychange', this.visibility);
      this.hostMessage = event => {
        if (event.data?.type !== 'host-visibility') return;
        this.hostVisible = event.data.visible === true; this.visibility();
      };
      global.chrome?.webview?.addEventListener('message', this.hostMessage);
      let drag = null;
      this.canvas.addEventListener('pointerdown', event => {
        if (event.button !== 0) return;
        drag = { x: event.clientX, y: event.clientY, px: this.pan.x, py: this.pan.y };
        this.canvas.setPointerCapture(event.pointerId);
      });
      this.canvas.addEventListener('pointermove', event => {
        if (!drag) return;
        this.pan = { x: drag.px + event.clientX - drag.x, y: drag.py + event.clientY - drag.y };
        this.dirty = true;
      });
      const endDrag = () => { drag = null; };
      this.canvas.addEventListener('pointerup', endDrag);
      this.canvas.addEventListener('pointercancel', endDrag);
      this.canvas.addEventListener('wheel', event => {
        event.preventDefault(); this.setZoom(this.zoom * (event.deltaY < 0 ? 1.15 : 1 / 1.15));
      }, { passive: false });
      const tick = now => {
        if (!root.isConnected) { this.dispose(); return; }
        const visible = this.hostVisible && !document.hidden && !root.closest('[data-panel]')?.hidden;
        if (visible && this.playing) this.elapsed += Math.max(0, now - this.lastTime);
        this.lastTime = now;
        const frame = frameAt(this.delays, this.elapsed);
        if (visible && (this.dirty || frame !== this.lastFrame || this.lastDpr !== devicePixelRatio)) this.draw(frame);
        this.raf = requestAnimationFrame(tick);
      };
      this.raf = requestAnimationFrame(tick);
      root.studioPreview = this;
    }

    setZoom(zoom) { this.zoom = Math.max(.25, Math.min(6, zoom)); this.dirty = true; }
    fit() { this.zoom = 1; this.pan = { x: 0, y: 0 }; this.dirty = true; }
    setPlaying(value) { this.playing = value; this.lastTime = performance.now(); }
    setSmooth(value) {
      this.smooth = value;
      if (value && this.frames.length && !this.smoothed.length) this.upscale();
      this.dirty = true;
    }
    stopWorker() { this.worker?.terminate(); this.worker = null; this.upscaling = null; }
    release(frames) { for (const frame of frames) frame?.close(); }
    clear() {
      this.generation++; this.controller.abort(); this.controller = new AbortController();
      this.stopWorker(); this.release(this.frames); this.release(this.smoothed);
      this.frames = []; this.smoothed = []; this.sequence = [];
      this.elapsed = 0; this.root.dataset.ready = 'false'; this.dirty = true;
    }
    async load(spec) {
      const generation = ++this.generation;
      this.controller.abort(); this.controller = new AbortController();
      const signal = this.controller.signal;
      this.stopWorker();
      this.root.dataset.ready = 'false'; this.status.textContent = '正在准备预览…';
      const unique = [...new Set(spec.frames)], fullFrames = [], cropped = [];
      const blobs = new Map();
      let bounds = null, totalPixels = 0;
      try {
        if (!spec.layers.length || !unique.length || unique.length > 256 || spec.layers.length > 96)
          throw new Error('Unsupported preview shape');
        const bitmap = async url => {
          if (!blobs.has(url)) {
            const cached = this.imageBlobs.get(url);
            blobs.set(url, cached ? Promise.resolve(cached) : fetch(url, { signal }).then(async response => {
              if (!response.ok) throw new Error('Preview image HTTP ' + response.status);
              return response.blob();
            }));
          }
          const blob = await blobs.get(url), image = await createImageBitmap(blob);
          if (signal.aborted) { image.close(); throw new DOMException('Cancelled', 'AbortError'); }
          if (image.width > 1024 || image.height > 1024) { image.close(); throw new Error('Preview image too large'); }
          this.imageBlobs.set(url, blob);
          return image;
        };
        for (const frame of unique) {
          const layers = [];
          try {
            for (let start = 0; start < spec.layers.length; start += 8) {
              const batch = await Promise.allSettled(spec.layers.slice(start, start + 8).map(layer => bitmap(spec.url(layer, frame))));
              for (const result of batch) if (result.status === 'fulfilled') layers.push(result.value);
            }
            // 单层素材缺失/失败时跳过该层，避免整段预览失败；全部层都失败才放弃该帧
            if (!layers.length) continue;
            if (signal.aborted || generation !== this.generation) throw new DOMException('Cancelled', 'AbortError');
            const width = Math.max(...layers.map(image => image.width)), height = Math.max(...layers.map(image => image.height));
            totalPixels += width * height;
            if (totalPixels > 192 * 1024 * 1024) throw new Error('Preview exceeds decoded memory budget');
            const surface = new OffscreenCanvas(width, height), drawing = surface.getContext('2d', { willReadFrequently: true });
            drawing.imageSmoothingEnabled = false;
            for (const image of layers) drawing.drawImage(image, (width - image.width) / 2, (height - image.height) / 2);
            bounds = unionBounds(bounds, alphaBounds(drawing.getImageData(0, 0, width, height).data, width, height));
            fullFrames.push(await createImageBitmap(surface));
          } finally { this.release(layers); }
        }
        if (!bounds) throw new Error('Preview has no visible pixels');
        bounds = { left: Math.floor(bounds.left) - 6, top: Math.floor(bounds.top) - 6,
          right: Math.ceil(bounds.right) + 6, bottom: Math.ceil(bounds.bottom) + 6 };
        const width = bounds.right - bounds.left, height = bounds.bottom - bounds.top;
        for (const frame of fullFrames) {
          const surface = new OffscreenCanvas(width, height);
          surface.getContext('2d').drawImage(frame, -bounds.left - frame.width / 2, -bounds.top - frame.height / 2);
          cropped.push(await createImageBitmap(surface));
        }
        if (signal.aborted || generation !== this.generation) throw new DOMException('Cancelled', 'AbortError');
        this.release(this.frames); this.release(this.smoothed);
        this.frames = cropped.splice(0); this.smoothed = [];
        this.sequence = spec.frames.map(frame => unique.indexOf(frame));
        this.delays = spec.frames.map((_, index) => Math.max(1, Number(spec.delays[index]) || 100));
        this.bounds = bounds; this.elapsed = 0; this.lastTime = performance.now();
        this.root.dataset.ready = 'true'; this.root.dataset.frameCount = String(this.sequence.length);
        this.root.dataset.identity = String(spec.identity || '');
        this.root.dataset.layerCount = String(spec.layers.length);
        this.status.textContent = '预览已就绪'; this.dirty = true;
        if (this.smooth) this.upscale();
      } catch (error) {
        if (generation === this.generation && error.name !== 'AbortError') {
          console.warn('Wardrobe preview', error);
          this.status.textContent = '部分素材暂不可用，请换一件装扮或重试。';
        }
      } finally { this.release(fullFrames); this.release(cropped); blobs.clear(); }
    }

    async upscale() {
      if (this.root.dataset.ready !== 'true' || this.upscaling === this.generation || this.worker || !this.frames.length || this.smoothed.length) return;
      const generation = this.generation, copies = [];
      this.upscaling = generation;
      try {
        for (const frame of this.frames) copies.push(await createImageBitmap(frame));
        if (generation !== this.generation) { this.release(copies); return; }
        const worker = this.worker = new Worker('js/studio-upscale-worker.js', { type: 'module' });
        this.status.textContent = '正在准备平滑预览…';
        const fail = error => {
          if (generation !== this.generation) return;
          console.warn('Wardrobe upscale', error);
          this.stopWorker(); this.status.textContent = '平滑预览暂不可用，原画仍可使用。'; this.dirty = true;
        };
        worker.onerror = fail;
        worker.onmessage = async ({ data }) => {
          if (generation !== this.generation) return;
          if (data.error) { fail(data.error); return; }
          worker.terminate();
          if (this.worker === worker) this.worker = null;
          const decoded = [];
          try {
            if (!Array.isArray(data.pixels) || data.pixels.length !== this.frames.length ||
                data.width !== this.frames[0].width * 3 || data.height !== this.frames[0].height * 3)
              throw new Error('Invalid upscale response');
            for (const buffer of data.pixels) {
              const pixels = new Uint8ClampedArray(buffer);
              if (pixels.length !== data.width * data.height * 4) throw new Error('Invalid upscale buffer');
              decoded.push(await createImageBitmap(new ImageData(pixels, data.width, data.height)));
            }
            if (generation !== this.generation) { this.release(decoded); return; }
            this.release(this.smoothed); this.smoothed = decoded;
            this.upscaling = null; this.status.textContent = '预览已就绪'; this.dirty = true;
          } catch (error) { this.release(decoded); fail(error); }
        };
        worker.postMessage({ frames: copies, factor: 3 }, copies);
      } catch (error) {
        this.release(copies); console.warn(error);
        if (generation === this.generation) { this.upscaling = null; this.status.textContent = '原画预览已就绪'; }
      }
    }

    draw(frameIndex) {
      const box = this.root.getBoundingClientRect(), dpr = Math.max(1, devicePixelRatio || 1);
      const width = Math.max(1, Math.round(box.width * dpr)), height = Math.max(1, Math.round(box.height * dpr));
      if (width !== this.canvas.width || height !== this.canvas.height) { this.canvas.width = width; this.canvas.height = height; }
      const drawing = this.context; drawing.clearRect(0, 0, width, height);
      const original = this.frames[this.sequence[frameIndex]];
      if (original) {
        const smooth = this.smooth && this.smoothed.length === this.frames.length;
        const image = smooth ? this.smoothed[this.sequence[frameIndex]] : original;
        const scale = fittedScale(width - 36 * dpr, height - 40 * dpr, original.width, original.height, this.zoom);
        const dw = original.width * scale, dh = original.height * scale;
        drawing.imageSmoothingEnabled = smooth; drawing.imageSmoothingQuality = 'high';
        drawing.drawImage(image, Math.round((width - dw) / 2 + this.pan.x * dpr),
          Math.round((height - dh) / 2 + this.pan.y * dpr), Math.round(dw), Math.round(dh));
        this.root.dataset.pixelScale = String(scale);
      }
      this.lastFrame = frameIndex; this.lastDpr = dpr; this.dirty = false;
    }
    dispose() {
      cancelAnimationFrame(this.raf); this.clear(); this.imageBlobs.clear(); this.resize.disconnect();
      document.removeEventListener('visibilitychange', this.visibility);
      global.chrome?.webview?.removeEventListener('message', this.hostMessage);
    }
  }
  global.DNF110Studio = { StudioRenderer, ...math };
})(typeof window === 'undefined' ? globalThis : window);
