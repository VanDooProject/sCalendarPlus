export interface Device {
  browser: string | null
  os: string | null
  mobile: boolean
}

// Order matters: Edge, Opera and Samsung Internet also call themselves Chrome, Chrome also Safari.
const browsers: [RegExp, string][] = [
  [/Edg(?:e|A|iOS)?\//, 'Edge'],
  [/OPR\/|Opera/, 'Opera'],
  [/SamsungBrowser\//, 'Samsung Internet'],
  [/Firefox\/|FxiOS\//, 'Firefox'],
  [/Chrome\/|CriOS\//, 'Chrome'],
  [/Version\/.*Safari\//, 'Safari'],
]
const systems: [RegExp, string][] = [
  [/iPhone|iPod/, 'iPhone'],
  [/iPad/, 'iPad'],
  [/Android/, 'Android'],
  [/Windows/, 'Windows'],
  [/Mac OS X|Macintosh/, 'macOS'],
  [/CrOS/, 'ChromeOS'],
  [/Linux/, 'Linux'],
]

/** Browser and system names for a `User-Agent` header, only good enough to recognize one's own devices. */
export function describeUserAgent(userAgent: string | null | undefined): Device {
  const find = (list: [RegExp, string][]) =>
    list.find(([pattern]) => pattern.test(userAgent ?? ''))?.[1] ?? null
  return {
    browser: find(browsers),
    os: find(systems),
    mobile: /iPhone|iPod|iPad|Android|Mobile/.test(userAgent ?? ''),
  }
}
