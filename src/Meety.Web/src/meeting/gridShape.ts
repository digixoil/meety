/** Columns and rows for `count` tiles in a window with the given width/height ratio, chosen so the
 * tiles (16:9 video) come out as large as possible: side by side in a wide window, stacked in a
 * portrait one. Every tile fits; nothing scrolls. */
export function gridShape(
  count: number,
  windowAspect: number,
  tileAspect = 16 / 9,
): { columns: number; rows: number } {
  const tiles = Math.max(1, count);
  const aspect = Number.isFinite(windowAspect) && windowAspect > 0 ? windowAspect : 16 / 9;
  let best = { columns: 1, rows: tiles, size: 0 };
  for (let columns = 1; columns <= tiles; columns++) {
    const rows = Math.ceil(tiles / columns);
    // Window of height 1 and width `aspect`: the largest tile width that fits a cell.
    const tileWidth = Math.min(aspect / columns, (1 / rows) * tileAspect);
    // On equal size prefer more columns: side by side suits wide screens.
    if (tileWidth >= best.size - 1e-9) best = { columns, rows, size: tileWidth };
  }
  return { columns: best.columns, rows: best.rows };
}
