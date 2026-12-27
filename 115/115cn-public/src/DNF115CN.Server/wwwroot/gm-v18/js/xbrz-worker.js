import { Scaler } from '../vendor/xbrz/lib/main/index.js';

// One worker per preview; termination discards obsolete outfit/job work.
self.onmessage = async ({ data }) => {
  const bitmaps = new Map();
  try {
    const { frames } = data;
    if (!frames.length || frames.length > 64 || frames.some(f => !f.length || f.length > 64)) throw new Error('Invalid frame count');
    const load = url => {
      if (!bitmaps.has(url)) bitmaps.set(url, (async () => {
        const target = new URL(url, self.location.href);
        if (target.origin !== self.location.origin || target.pathname !== '/api/avatar/frame') throw new Error('Invalid frame URL');
        const response = await fetch(target);
        if (!response.ok) throw new Error(`Frame HTTP ${response.status}`);
        const bitmap = await createImageBitmap(await response.blob());
        if (bitmap.width > 1024 || bitmap.height > 1024) { bitmap.close(); throw new Error('Frame too large'); }
        return bitmap;
      })());
      return bitmaps.get(url);
    };
    const decoded = [];
    for (const frame of frames) decoded.push(await Promise.all(frame.map(load)));
    const width = Math.max(...decoded.flat().map(b => b.width));
    const height = Math.max(...decoded.flat().map(b => b.height));
    const source = new OffscreenCanvas(width, height);
    const context = source.getContext('2d', { willReadFrequently: true });
    const scaler = new Scaler(width, height, 3);
    const output = new OffscreenCanvas(width * 3, height * 3);
    const drawing = output.getContext('2d');
    const blobs = [];
    for (const frame of decoded) {
      context.clearRect(0, 0, width, height);
      for (const bitmap of frame) context.drawImage(bitmap, (width-bitmap.width)/2, (height-bitmap.height)/2);
      drawing.putImageData(new ImageData(scaler.scale(context.getImageData(0, 0, width, height).data), width * 3, height * 3), 0, 0);
      blobs.push(await output.convertToBlob({ type: 'image/png' }));
    }
    self.postMessage({ blobs, width, height });
  } catch (error) {
    self.postMessage({ error: String(error.message || error) });
  } finally {
    for (const pending of bitmaps.values()) pending.then(bitmap => bitmap.close(), () => {});
  }
};
