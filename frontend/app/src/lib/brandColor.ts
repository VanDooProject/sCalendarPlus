/** Brand palettes are made from a hue; how a customer's `#rrggbb` becomes one (packages/ui tokens.css). */
export interface Palette {
  /** OKLCH hue, 0–360. */
  hue: number
  /** Share of the palette's usual chroma, 0–1: black, white and gray brands get a gray palette. */
  chroma: number
}

/** From this OKLCH chroma on a color counts as fully colorful. */
const colorful = 0.1

export const isHexColor = (value: string) => /^#[0-9a-f]{6}$/i.test(value)

export function paletteOf(hex: string): Palette | null {
  if (!isHexColor(hex)) return null
  const [r, g, b] = [1, 3, 5].map((start) => {
    const value = parseInt(hex.slice(start, start + 2), 16) / 255
    return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4
  }) as [number, number, number]
  const l = Math.cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b)
  const m = Math.cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b)
  const s = Math.cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b)
  const a = 1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s
  const c = 0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s
  const chroma = Math.min(1, Math.hypot(a, c) / colorful)
  const round = (value: number, digits: number) => Number(value.toFixed(digits))
  return {
    hue: round(((Math.atan2(c, a) * 180) / Math.PI + 360) % 360, 1),
    chroma: round(chroma < 0.02 ? 0 : chroma, 2),
  }
}
