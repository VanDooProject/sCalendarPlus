import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { describe, expect, it } from 'vitest'
import { catalogue, withOverrides, type LimitKey, type PlanId } from '../index'

/**
 * plans.json is the landing's copy of the plan numbers; the api's are the defaults of `PlansOptions`.
 * This reads the C# source (no .NET needed in the frontend job) so the two cannot drift: a changed
 * default, a new plan limit or a new trial length fails here until plans.json follows.
 */
const optionsFile = fileURLToPath(
  new URL(
    '../../../../../backend/src/SCalendarPlus.Application/Entitlements/EntitlementOptions.cs',
    import.meta.url,
  ),
)
const source = readFileSync(optionsFile, 'utf8')
const plansSource = readFileSync(
  fileURLToPath(
    new URL('../../../../../backend/src/SCalendarPlus.Core/Entitlements/Plans.cs', import.meta.url),
  ),
  'utf8',
)

const camel = (name: string) => name.charAt(0).toLowerCase() + name.slice(1)

/** The default of the one limit that is never unlimited (`PlanLimitValues.DefaultMinIcsSyncMinutes`). */
const defaultMinSyncMinutes = Number(
  /public const int DefaultMinIcsSyncMinutes = (\d+);/.exec(plansSource)?.[1],
)

/** `public int? OwnedCalendars { get; set; }` of `PlanLimitOptions`, in declaration order. */
function limitProperties(): string[] {
  const body = /public sealed class PlanLimitOptions\s*\{([\s\S]*?)\n\}/.exec(source)?.[1]
  if (body === undefined) throw new Error('PlanLimitOptions not found in EntitlementOptions.cs')
  return [...body.matchAll(/public (?:int\??|bool) (\w+) \{ get; set; \}/g)].map((m) =>
    camel(m[1]!),
  )
}

type Defaults = Map<string, number | boolean>

/**
 * `public PlanLimitOptions Free { get; set; } = new() { OwnedCalendars = 3, …, Import = new() { … } };`
 * per plan: its own limits and those of web page imports.
 */
function planDefaults(): Map<string, { limits: Defaults; imports: Defaults }> {
  const plans = new Map<string, { limits: Defaults; imports: Defaults }>()
  const pattern =
    /public PlanLimitOptions (\w+) \{ get; set; \} = new\(\)\s*(?:\{((?:[^{}]|\{[^{}]*\})*)\})?\s*;/g
  const nested = /,?\s*Import = new\(\) \{([^{}]*)\}/
  const parse = (plan: string, initializer: string) => {
    const values: Defaults = new Map()
    for (const assignment of initializer.split(',')) {
      if (assignment.trim() === '') continue
      const match = /^\s*(\w+)\s*=\s*(?:(true|false)|(\d+)(?:\s*\*\s*(\d+))?)\s*$/.exec(assignment)
      if (match === null) throw new Error(`Unexpected initializer of ${plan}: "${assignment}"`)
      const [, name, flag, factor, times] = match
      values.set(
        camel(name!),
        flag === undefined ? Number(factor) * Number(times ?? 1) : flag === 'true',
      )
    }
    return values
  }
  for (const [, plan, initializer = ''] of source.matchAll(pattern)) {
    plans.set(camel(plan!), {
      limits: parse(plan!, initializer.replace(nested, '')),
      imports: parse(plan!, nested.exec(initializer)?.[1] ?? ''),
    })
  }
  return plans
}

describe('plans.json matches the backend defaults (PlansOptions)', () => {
  it('lists exactly the limits the backend has', () => {
    const properties = limitProperties()
    expect(properties.length).toBeGreaterThanOrEqual(5)
    expect([...catalogue.backendLimits].sort()).toEqual([...properties].sort())
  })

  it('has the backend default of every enforced limit (missing = unlimited, or off)', () => {
    expect(defaultMinSyncMinutes).toBeGreaterThan(0)
    const missing = (key: LimitKey) => {
      if (key === 'minIcsSyncMinutes') return defaultMinSyncMinutes
      return typeof catalogue.plans[0]!.limits[key] === 'boolean' ? false : null
    }
    const defaults = planDefaults()
    expect([...defaults.keys()].sort()).toEqual(['free', 'pro', 'selfHost', 'team'])
    for (const plan of catalogue.plans) {
      const backend = defaults.get(plan.id)?.limits
      expect(backend, plan.id).toBeDefined()
      for (const key of catalogue.backendLimits) {
        expect(plan.limits[key], `${plan.id}.${key}`).toBe(backend!.get(key) ?? missing(key))
      }
      for (const key of backend!.keys()) {
        expect(catalogue.backendLimits, `${plan.id}: ${key} is set in C#`).toContain(key)
      }
    }
    // Self-host is unlimited by default and not on the pricing table.
    expect(defaults.get('selfHost')!.limits.size).toBe(0)
    expect(defaults.get('selfHost')!.imports.size).toBe(0)
  })

  it('has the backend defaults of web page imports', () => {
    const hours = { weekly: 168, daily: 24, hourly: 1 }
    const defaults = planDefaults()
    for (const { id, limits } of catalogue.plans) {
      const imports = defaults.get(id)!.imports
      expect(limits.importSources, id).toBe(imports.get('sources') ?? null)
      expect(limits.llmRunsPerMonth, id).toBe(imports.get('llmRunsPerMonth') ?? null)
      expect(hours[limits.importInterval], id).toBe(imports.get('minIntervalHours') ?? 1)
      expect(limits.autoPublish, id).toBe(imports.get('autoPublish') ?? true)
    }
  })

  it('has the backend default trial length', () => {
    const trialDays = /public int TrialDays \{ get; set; \} = (\d+);/.exec(source)?.[1]
    expect(trialDays).toBeDefined()
    expect(catalogue.trialDays).toBe(Number(trialDays))
  })
})

describe('plans.json', () => {
  it('lists free, pro and team with the same limit keys', () => {
    expect(catalogue.plans.map((p) => p.id)).toEqual(['free', 'pro', 'team'])
    const keys = Object.keys(catalogue.plans[0]!.limits).sort()
    for (const plan of catalogue.plans) expect(Object.keys(plan.limits).sort()).toEqual(keys)
  })

  it('has the prices of plans.md (annual = 10 months)', () => {
    const price = (id: PlanId) => catalogue.plans.find((p) => p.id === id)!.price
    expect(catalogue.currency).toBe('EUR')
    expect(price('free')).toMatchObject({ monthly: 0, yearly: 0 })
    expect(price('pro')).toMatchObject({ monthly: 12, yearly: 120, perSeat: false })
    expect(price('team')).toMatchObject({ monthly: 8, yearly: 80, perSeat: true, minSeats: 3 })
  })
})

describe('withOverrides', () => {
  it('replaces single limits', () => {
    const changed = withOverrides(catalogue, { free: { eventsWithOverrides: 50 } })
    expect(changed.plans[0]!.limits.eventsWithOverrides).toBe(50)
    expect(changed.plans[0]!.limits.ownedCalendars).toBe(3)
    expect(catalogue.plans[0]!.limits.eventsWithOverrides).toBe(10)
  })

  it('rejects unknown plans and limits', () => {
    expect(() => withOverrides(catalogue, { gold: {} } as never)).toThrow(/Unknown plan/)
    expect(() =>
      withOverrides(catalogue, {
        free: { seats: 1 } as unknown as Partial<Record<LimitKey, never>>,
      }),
    ).toThrow(/Unknown limit/)
  })
})
