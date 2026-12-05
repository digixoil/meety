import { canMakePicture, coverRect, croppedFeed, floatingPicture } from './videoFeed';

describe('coverRect', () => {
  it('scales a portrait picture to the width and cuts top and bottom equally', () => {
    const area = coverRect(720, 1280);
    expect(area.x).toBe(0);
    expect(area.width).toBe(960);
    expect(area.height).toBeCloseTo(1706.667, 2);
    expect(area.y).toBeCloseTo(-583.333, 2);
  });

  it('fills the same picture from any size and shape', () => {
    expect(coverRect(320, 180)).toEqual({ x: 0, y: 0, ...floatingPicture });
    expect(coverRect(1280, 720)).toEqual({ x: 0, y: 0, ...floatingPicture });
    expect(coverRect(640, 480)).toEqual({ x: 0, y: -90, width: 960, height: 720 });
    expect(coverRect(1000, 300)).toEqual({ x: -420, y: 0, width: 1800, height: 540 });
    for (const [width, height] of [
      [180, 320],
      [641, 481],
      [3, 3],
    ] as const) {
      const area = coverRect(width, height);
      // Covers the whole target, centred, without changing the picture's shape.
      expect(area.width).toBeGreaterThanOrEqual(floatingPicture.width - 1e-9);
      expect(area.height).toBeGreaterThanOrEqual(floatingPicture.height - 1e-9);
      expect(area.x * 2 + area.width).toBeCloseTo(floatingPicture.width);
      expect(area.y * 2 + area.height).toBeCloseTo(floatingPicture.height);
      expect(area.width / area.height).toBeCloseTo(width / height);
    }
  });

  it('keeps 16:9', () => {
    expect(floatingPicture.width / floatingPicture.height).toBeCloseTo(16 / 9);
  });
});

describe('croppedFeed', () => {
  it('is not offered without the frame APIs (the player then shows the video as it is)', () => {
    expect(croppedFeed({} as Window)).toBeNull();
    expect(canMakePicture({} as Window)).toBe(false);
  });
});
