import { gridShape } from './gridShape';

describe('gridShape', () => {
  it.each([
    [1, 16 / 9, { columns: 1, rows: 1 }],
    [2, 16 / 9, { columns: 2, rows: 1 }], // wide window: side by side
    [2, 390 / 844, { columns: 1, rows: 2 }], // phone portrait: stacked
    [3, 16 / 9, { columns: 2, rows: 2 }],
    [4, 16 / 9, { columns: 2, rows: 2 }],
    [5, 16 / 9, { columns: 3, rows: 2 }],
    [6, 390 / 844, { columns: 1, rows: 6 }],
    [10, 16 / 9, { columns: 4, rows: 3 }],
  ])('%i tiles at aspect %f', (count, aspect, expected) => {
    expect(gridShape(count, aspect)).toEqual(expected);
  });

  it('always fits every tile', () => {
    for (let count = 1; count <= 12; count++) {
      for (const aspect of [0.4, 0.75, 1, 1.78, 2.4]) {
        const { columns, rows } = gridShape(count, aspect);
        expect(columns * rows).toBeGreaterThanOrEqual(count);
      }
    }
  });

  it('treats a missing window size as a 16:9 window', () => {
    expect(gridShape(2, Number.NaN)).toEqual({ columns: 2, rows: 1 });
  });
});
