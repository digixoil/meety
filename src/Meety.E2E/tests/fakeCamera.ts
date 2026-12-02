import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { extname } from 'node:path';
import type { Browser } from '@playwright/test';

const mime: Record<string, string> = {
  '.svg': 'image/svg+xml',
  '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg',
  '.png': 'image/png',
  '.webp': 'image/webp',
};

/** Turns a still picture into a one-frame Y4M video (I420, 1280x720) that Chromium plays as its
 * simulated camera (`--use-file-for-fake-video-capture`). A 16:9 or wider picture fills the frame;
 * a narrower one (square, portrait) is shown whole at 60% of the frame height on a plain background
 * in its own edge color. The browser decodes the picture, so no image library or ffmpeg is needed. Returns false
 * when the picture does not exist. */
export async function pictureToY4m(browser: Browser, picture: string, y4m: string): Promise<boolean> {
  if (!existsSync(picture)) return false;
  const type = mime[extname(picture).toLowerCase()];
  if (!type) throw new Error(`unsupported picture type: ${picture} (use .svg, .jpg, .png or .webp)`);
  const dataUrl = `data:${type};base64,${readFileSync(picture).toString('base64')}`;
  const page = await browser.newPage();
  try {
    const i420 = await page.evaluate(async (src) => {
      const width = 1280;
      const height = 720;
      const image = new Image();
      image.src = src;
      await image.decode();
      const canvas = document.createElement('canvas');
      canvas.width = width;
      canvas.height = height;
      const context = canvas.getContext('2d')!;
      const aspect = image.naturalWidth / image.naturalHeight;
      if (aspect >= 16 / 9 - 0.01) {
        // Wide picture: fill the frame, crop the sides.
        const drawWidth = height * aspect;
        context.drawImage(image, (width - drawWidth) / 2, 0, drawWidth, height);
      } else {
        // Narrower picture (square or portrait), usually a tight head shot: shown whole and smaller,
        // centered on a plain background in the picture's own edge color, with soft edges. A face
        // at about 60% of the frame height stays visible even where a tile shows only the middle
        // band of the video (full view stacks videos into wide strips).
        const drawHeight = Math.round(height * 0.6);
        const drawWidth = Math.round(drawHeight * aspect);
        const picture = document.createElement('canvas');
        picture.width = drawWidth;
        picture.height = drawHeight;
        const pictureContext = picture.getContext('2d')!;
        pictureContext.drawImage(image, 0, 0, drawWidth, drawHeight);
        const pixels = pictureContext.getImageData(0, 0, drawWidth, drawHeight).data;
        const border = Math.max(2, Math.round(drawWidth * 0.04));
        let r = 0;
        let g = 0;
        let b = 0;
        let count = 0;
        for (let row = 0; row < drawHeight; row++) {
          for (let col = 0; col < drawWidth; col++) {
            if (row >= border && row < drawHeight - border && col >= border && col < drawWidth - border) continue;
            const index = (row * drawWidth + col) * 4;
            r += pixels[index]!;
            g += pixels[index + 1]!;
            b += pixels[index + 2]!;
            count++;
          }
        }
        context.fillStyle = `rgb(${Math.round(r / count)}, ${Math.round(g / count)}, ${Math.round(b / count)})`;
        context.fillRect(0, 0, width, height);
        const feather = 0.14;
        pictureContext.globalCompositeOperation = 'destination-in';
        for (const [x1, y1] of [[drawWidth, 0], [0, drawHeight]] as const) {
          const mask = pictureContext.createLinearGradient(0, 0, x1, y1);
          mask.addColorStop(0, 'rgba(0,0,0,0)');
          mask.addColorStop(feather, 'rgba(0,0,0,1)');
          mask.addColorStop(1 - feather, 'rgba(0,0,0,1)');
          mask.addColorStop(1, 'rgba(0,0,0,0)');
          pictureContext.fillStyle = mask;
          pictureContext.fillRect(0, 0, drawWidth, drawHeight);
        }
        context.drawImage(picture, Math.round((width - drawWidth) / 2), Math.round((height - drawHeight) / 2));
      }
      const rgba = context.getImageData(0, 0, width, height).data;
      // BT.601 limited range, 2x2 chroma subsampling.
      const y = new Uint8Array(width * height);
      const u = new Uint8Array((width / 2) * (height / 2));
      const v = new Uint8Array((width / 2) * (height / 2));
      for (let i = 0, p = 0; i < y.length; i++, p += 4) {
        y[i] = Math.round(0.257 * rgba[p]! + 0.504 * rgba[p + 1]! + 0.098 * rgba[p + 2]! + 16);
      }
      for (let row = 0; row < height / 2; row++) {
        for (let col = 0; col < width / 2; col++) {
          let r = 0;
          let g = 0;
          let b = 0;
          for (const [dy, dx] of [[0, 0], [0, 1], [1, 0], [1, 1]] as const) {
            const p = ((row * 2 + dy) * width + col * 2 + dx) * 4;
            r += rgba[p]!;
            g += rgba[p + 1]!;
            b += rgba[p + 2]!;
          }
          r /= 4;
          g /= 4;
          b /= 4;
          const index = row * (width / 2) + col;
          u[index] = Math.round(-0.148 * r - 0.291 * g + 0.439 * b + 128);
          v[index] = Math.round(0.439 * r - 0.368 * g - 0.071 * b + 128);
        }
      }
      const all = new Uint8Array(y.length + u.length + v.length);
      all.set(y);
      all.set(u, y.length);
      all.set(v, y.length + u.length);
      let binary = '';
      for (let i = 0; i < all.length; i += 0x8000) binary += String.fromCharCode(...all.subarray(i, i + 0x8000));
      return btoa(binary);
    }, dataUrl);
    // A few frames with faint luma noise, like camera grain: with one still frame the encoder stops
    // refining unchanged areas and flat backgrounds stay blocky.
    const frame = Buffer.from(i420, 'base64');
    const lumaSize = 1280 * 720;
    const parts: Buffer[] = [Buffer.from('YUV4MPEG2 W1280 H720 F30:1 Ip A1:1 C420jpeg\n', 'ascii')];
    let seed = 1;
    for (let n = 0; n < 12; n++) {
      const noisy = Buffer.from(frame);
      for (let i = 0; i < lumaSize; i++) {
        seed = (seed * 1103515245 + 12345) & 0x7fffffff;
        noisy[i] = Math.min(235, Math.max(16, noisy[i]! + ((seed >> 16) % 5) - 2));
      }
      parts.push(Buffer.from('FRAME\n', 'ascii'), noisy);
    }
    writeFileSync(y4m, Buffer.concat(parts));
    return true;
  } finally {
    await page.close();
  }
}

/** Writes a speech-like WAV (48 kHz mono, a few harmonics with syllable-like loudness changes) for
 * `--use-file-for-fake-audio-capture`: Chromium's default beep is too short to count as speaking. */
export function speechLikeWav(path: string, seconds = 6): void {
  const rate = 48_000;
  const samples = rate * seconds;
  const data = Buffer.alloc(samples * 2);
  for (let i = 0; i < samples; i++) {
    const t = i / rate;
    const pitch = 140 + 25 * Math.sin(2 * Math.PI * 0.7 * t);
    const voice = Math.sin(2 * Math.PI * pitch * t) + 0.5 * Math.sin(4 * Math.PI * pitch * t) + 0.25 * Math.sin(6 * Math.PI * pitch * t);
    const syllables = 0.55 + 0.45 * Math.sin(2 * Math.PI * 3.5 * t);
    data.writeInt16LE(Math.round(9000 * voice * syllables), i * 2);
  }
  const header = Buffer.alloc(44);
  header.write('RIFF', 0, 'ascii');
  header.writeUInt32LE(36 + data.length, 4);
  header.write('WAVEfmt ', 8, 'ascii');
  header.writeUInt32LE(16, 16);
  header.writeUInt16LE(1, 20); // PCM
  header.writeUInt16LE(1, 22); // mono
  header.writeUInt32LE(rate, 24);
  header.writeUInt32LE(rate * 2, 28);
  header.writeUInt16LE(2, 32);
  header.writeUInt16LE(16, 34);
  header.write('data', 36, 'ascii');
  header.writeUInt32LE(data.length, 40);
  writeFileSync(path, Buffer.concat([header, data]));
}
