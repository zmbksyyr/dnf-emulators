import { Scaler } from '../vendor/xbrz/lib/main/index.js';
self.onmessage = async ({ data }) => {
  const output = [];
  try {
    const { frames, factor } = data;
    if (!frames.length || frames.length > 256 || factor !== 3) throw new Error('Invalid upscale request');
    const width = frames[0].width, height = frames[0].height;
    if (width * height * factor * factor * frames.length > 48 * 1024 * 1024) throw new Error('Upscale memory budget');
    const source = new OffscreenCanvas(width, height);
    const input = source.getContext('2d', { willReadFrequently: true });
    const scaler = new Scaler(width, height, factor);
    for (const frame of frames) {
      if (frame.width !== width || frame.height !== height) throw new Error('Inconsistent animation bounds');
      input.clearRect(0, 0, width, height); input.drawImage(frame, 0, 0);
      const pixels = input.getImageData(0, 0, width, height).data;
      // Own the bytes independently of WASM and this worker's GPU context.
      // Transferred GPU ImageBitmaps can become transparent when WebView2 terminates the producer.
      output.push(scaler.scale(pixels).slice().buffer);
    }
    self.postMessage({ pixels: output, width: width * factor, height: height * factor }, output);
  } catch (error) {
    self.postMessage({ error: String(error.message || error) });
  } finally { data.frames?.forEach(frame => frame.close()); }
};
