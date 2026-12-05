import { cropRect, croppedFeed } from './videoFeed';

describe('cropRect', () => {
  it('cuts a portrait picture to the 16:9 middle', () => {
    expect(cropRect(720, 1280)).toEqual({ x: 0, y: 438, width: 720, height: 404 });
  });

  it('cuts the sides of a 4:3 picture and keeps a 16:9 one whole', () => {
    expect(cropRect(640, 480)).toEqual({ x: 0, y: 60, width: 640, height: 360 });
    expect(cropRect(1280, 720)).toEqual({ x: 0, y: 0, width: 1280, height: 720 });
    expect(cropRect(1000, 300)).toEqual({ x: 234, y: 0, width: 532, height: 300 });
  });

  it('keeps even positions and sizes, also for odd pictures', () => {
    for (const [width, height] of [
      [641, 481],
      [479, 853],
      [3, 3],
    ] as const) {
      const area = cropRect(width, height);
      for (const value of Object.values(area)) expect(value % 2).toBe(0);
      expect(area.x + area.width).toBeLessThanOrEqual(width);
      expect(area.y + area.height).toBeLessThanOrEqual(height);
    }
  });
});

describe('croppedFeed', () => {
  it('is not offered without the frame APIs (the player then shows the video as it is)', () => {
    expect(croppedFeed({} as Window)).toBeNull();
  });
});
