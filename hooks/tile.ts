/** A thumbnail's place in the chat, in cells, and the points its colors are sampled at. */
export const TILE = { columns: 18, rows: 5 }
export const POINTS = { width: TILE.columns * 2, height: TILE.rows * 2 }

export type Run = { text: string; color: string; background: string }

// Which quarters of a cell are filled: 1 top left, 2 top right, 4 bottom left, 8 bottom right.
const BLOCKS = [
  0, 0x2598, 0x259d, 0x2580, 0x2596, 0x258c, 0x259e, 0x259b,
  0x2597, 0x259a, 0x2590, 0x259c, 0x2584, 0x2599, 0x259f, 0x2588,
]

type Rgb = readonly [number, number, number]
const hex = (color: Rgb) =>
  `#${color.map(v => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0')).join('')}`

/**
 * What the 18 cells of a row spell in bits: 11 for the tile's number, 3 for the row, 4 to check them.
 * helper/Painter.cs reads the same.
 */
export const rowBits = (tile: number, row: number): number => {
  const value = (tile & 0x7ff) | (row << 11)
  return (value | ((Math.imul(value + 1, 0x9e3779b1) >>> 28) << 14)) >>> 0
}

const cached = new Map<string, Run[][]>()
/**
 * What stands in for a thumbnail until the painter covers it: soft patches of color. Text and background
 * share a color, so the characters that spell the tile's number do not show.
 */
export const placeholder = (colors: string, tile: number): Run[][] => {
  const key = `${tile}:${colors.slice(0, 24)}`
  const known = cached.get(key)
  if (known !== undefined) return known
  const rgb = Uint8Array.fromBase64(colors)
  const rows = Array.from({ length: TILE.rows }, (_, y) => {
    const bits = rowBits(tile, y)
    return Array.from({ length: TILE.columns / 3 }, (_, patch) => {
      const sum = [0, 0, 0] as [number, number, number]
      for (let v = y * 2; v < y * 2 + 2; v++) {
        for (let u = patch * 6; u < patch * 6 + 6; u++) {
          for (const c of [0, 1, 2] as const) sum[c] += rgb[(v * POINTS.width + u) * 3 + c] ?? 0
        }
      }
      const color = hex([sum[0] / 12, sum[1] / 12, sum[2] / 12])
      const text = [0, 1, 2].map(i => ((bits >>> (patch * 3 + i)) & 1 ? '\u2588' : '\u2584')).join('')
      return { text, color, background: color }
    })
  })
  if (cached.size > 200) cached.clear()
  cached.set(key, rows)
  return rows
}

/**
 * The thumbnail in block characters, for terminals that cannot draw pictures. A cell can be written two ways
 * that look the same, so it carries the tile's number too.
 */
export const mosaic = (colors: string, tile: number): Run[][] => {
  const rgb = Uint8Array.fromBase64(colors)
  return Array.from({ length: TILE.rows }, (_, y) => {
    const bits = rowBits(tile, y)
    const runs: Run[] = []
    for (let x = 0; x < TILE.columns; x++) {
      const points = [0, 1, 2, 3].map(i => {
        const at = ((y * 2 + (i >> 1)) * POINTS.width + x * 2 + (i & 1)) * 3
        return [rgb[at] ?? 0, rgb[at + 1] ?? 0, rgb[at + 2] ?? 0] as const
      })
      const cell = splitCell(points)
      const one = (bits >>> x) & 1
      // A plain cell that means 0 gets the lower half instead of a space, which could be trimmed.
      const shape = one ? cell.shape : cell.shape === 15 ? 12 : 15 - cell.shape
      const run = {
        text: String.fromCharCode(BLOCKS[shape] ?? 0x2588),
        color: hex(one ? cell.front : cell.back),
        background: hex(one ? cell.back : cell.front),
      }
      const last = runs.at(-1)
      if (last?.color === run.color && last.background === run.background) last.text += run.text
      else runs.push(run)
    }
    return runs
  })
}

/** The two colors and the shape that come closest to a cell's four points. */
const splitCell = (points: readonly Rgb[]) => {
  const average = (shape: number) => {
    const chosen = points.filter((_, i) => shape & (1 << i))
    const mean = (c: 0 | 1 | 2) => chosen.reduce((sum, p) => sum + p[c], 0) / Math.max(1, chosen.length)
    const color: Rgb = [mean(0), mean(1), mean(2)]
    const error = chosen.reduce((sum, p) => sum + (p[0] - color[0]) ** 2 + (p[1] - color[1]) ** 2 + (p[2] - color[2]) ** 2, 0)
    return { color, error }
  }
  const plain = average(15)
  let best = { shape: 15, front: plain.color, back: plain.color, error: plain.error * 0.9 - 40 }
  for (const shape of [1, 3, 5, 7, 9, 11, 13]) {
    const front = average(shape), back = average(15 - shape)
    if (front.error + back.error < best.error) best = { shape, front: front.color, back: back.color, error: front.error + back.error }
  }
  return best
}
