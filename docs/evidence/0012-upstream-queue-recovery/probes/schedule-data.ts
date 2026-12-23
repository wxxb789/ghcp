export type Outcome = { status: number, retryAfter?: string, date?: string }
  | { error: 'refused' | 'dns' | 'reset' | 'timeout' | 'hang' }
export type RetryClass = 'None' | 'Capacity' | 'EffectFree'
export type Dispatch = { op: 'dispatch', id: string, model?: string, retryClass: RetryClass, outcomes: Outcome[], fallbackAttempt?: boolean, stream?: true }
export type Step = Dispatch | { op: 'release', id: string } | { op: 'abort', id: string, expectGrant?: string } | { op: 'advance', ms: number } | { op: 'snapshot' }
export type Options = {
  concurrency: number, maxQueueDepth: number, maxRetries: number, recoveryBudgetMs: number,
  baseDelayMs: number, maxDelayMs: number, random: number, seed?: number,
}

const ok = { status: 200 }
export const successBody = '{"ok":true}'
export const errorBody = (status: number) => JSON.stringify({ error: { message: `upstream ${status}`, type: 'fixture_error' } })
export const requestBody = (id: string) => JSON.stringify({ input: id })
const cap = (status: number, retryAfter?: string) => ({ status, retryAfter })
const failure = (error: Extract<Outcome, {error: string}>['error']): Outcome => ({ error })
const x = 'gpt-4.1'
const y = 'gpt-4.1-mini'
const models = [x, y, 'claude-opus-5.5']
const d = (id: string, outcomes = [ok] as Outcome[], model: string | null = x, retryClass: RetryClass = 'Capacity', fallbackAttempt?: boolean): Dispatch =>
  ({ op: 'dispatch', id, model: model ?? undefined, retryClass, outcomes, fallbackAttempt })
const a = (ms: number): Step => ({ op: 'advance', ms })
const r = (id: string): Step => ({ op: 'release', id })
const b = (id: string): Step => ({ op: 'abort', id })
const s: Step = { op: 'snapshot' }

type Schedule = { name: string, steps: Step[], options: Options }
const defaults: Options = { concurrency: 1, maxQueueDepth: 1000, maxRetries: 1, recoveryBudgetMs: 60000, baseDelayMs: 2000, maxDelayMs: 60000, random: 0.5 }
const schedule = (name: string, steps: Step[], options: Partial<Options> = {}): Schedule => ({ name, steps: [...steps, s], options: { ...defaults, ...options } })
const one = (name: string, outcomes: Outcome[], options: Partial<Options> = {}, kind: RetryClass = 'Capacity') =>
  schedule(name, [d('call', outcomes, x, kind), s, a(1000), a(1000), a(1000), r('call')], options)

export function designed() {
  const held = Array.from({ length: 10 }, (_, i) => `hold${i}`)
  return [
    schedule('fifo-ten-plus-three', [...held.map(id => d(id)), d('c'), d('a'), d('b'), s, r('hold0'), r('hold1'), r('hold2'), ...held.slice(3).map(r), r('a'), r('b'), r('c')], { concurrency: 10 }),
    schedule('depth-includes-all-waiters', [d('hold'), d('w1'), d('w2'), d('rejected'), s, r('hold'), r('w1'), r('w2')], { maxQueueDepth: 2 }),
    schedule('free-slot-at-full-depth', [d('seed', [cap(529, '5')]), d('x1'), d('x2'), d('rejected'), d('eligible', [ok], y), s, r('eligible'), a(5000), r('x1'), r('x2')], { maxQueueDepth: 2, maxRetries: 0 }),
    schedule('cooled-waiter-skipped', [d('seed', [cap(529, '5')]), d('Y-held', [ok], y), d('X1'), d('Y1', [ok], y), r('Y-held'), r('Y1'), a(4999), s, a(1), r('X1')], { maxRetries: 0 }),
    schedule('account-cooldown-boundary', [d('seed', [cap(429, '3')]), d('other', [ok], y), a(2999), s, a(1), r('other')], { maxRetries: 0 }),
    schedule('request-cooldown-without-effective-model', [d('seed', [cap(529)], null), d('same', [ok], null), d('other', [ok], y), s, r('same'), r('other')], { maxRetries: 0 }),
    schedule('abort-queued', [d('hold'), d('abort'), d('next'), b('abort'), s, r('hold'), r('next')]),
    schedule('abort-active-fetch', [d('hold', [failure('hang')]), d('next'), b('hold'), s, r('next')]),
    schedule('abort-active-exchange', [{ ...d('hold'), stream: true }, d('next'), s,
      { op: 'abort', id: 'hold', expectGrant: 'next' }, s, r('hold'), r('next')]),
    schedule('release-idempotent', [d('hold'), d('next'), d('third'), r('hold'), r('hold'), s, r('next'), r('third')]),
    schedule('cooldown-installed-before-release', [d('seed', [cap(429, '1')]), d('competing', [ok], y), a(999), s, a(1), r('competing')], { maxRetries: 0 }),
    schedule('budget-expiry-while-queued', [d('seed', [cap(529, '1')]), d('holder', [ok], y), d('deadline'), s, a(999), s, a(1), r('holder')], { recoveryBudgetMs: 1000, maxRetries: 0 }),
    schedule('local-account-cooldown-beyond-budget', [d('seed', [cap(429, '30')]), a(1234), d('blocked', [ok], y)], { recoveryBudgetMs: 5000, maxRetries: 0 }),
    schedule('local-model-cooldown-beyond-budget', [d('seed', [cap(529, '30')]), a(1234), d('blocked'), d('eligible', [ok], y), r('eligible')], { recoveryBudgetMs: 5000, maxRetries: 0 }),
    schedule('fallback-target-cooled', [d('seed', [cap(529, '7')]), d('fallback', [ok], x, 'Capacity', true)], { maxRetries: 0 }),
    schedule('server-delay-equal-budget', [d('call', [cap(429, '10'), ok]), s, a(10000), d('other', [ok], y), r('other')], { recoveryBudgetMs: 10000, maxDelayMs: 3000 }),
    one('fractional-server-delay', [cap(429, '0.0001'), ok]),
    one('server-date-overrides-wall', [{ status: 429, retryAfter: 'Fri, 18 Dec 2026 00:00:02 GMT', date: 'Fri, 18 Dec 2026 00:00:00 GMT' }, ok]),
    one('invalid-server-delay-uses-jitter', [cap(529, '.5'), ok]),
    one('retry-limit-zero', [cap(429), ok], { maxRetries: 0 }),
    one('retry-limit-one', [cap(529), cap(529), ok]),
    one('retry-limit-two', [cap(529), cap(529), cap(529)], { maxRetries: 2 }),
    one('zero-jitter-no-virtual-wait', [cap(529), ok], { random: 0 }),
    one('retry-budget-account-fetch-hang', [cap(429), failure('hang')], { recoveryBudgetMs: 2000 }),
    one('retry-budget-model-fetch-hang', [cap(529), failure('hang')], { recoveryBudgetMs: 2000 }),
    one('retry-budget-connection-fetch-hang', [failure('refused'), failure('hang')], { recoveryBudgetMs: 2000 }),
    one('no-retry-capacity-still-installs-cooldown', [cap(429), ok], {}, 'None'),
    one('no-retry-connection', [failure('refused'), ok], {}, 'None'),
    one('connection-reset-no-retry', [failure('reset'), ok]),
    one('connection-timeout-no-retry', [failure('timeout'), ok]),
    one('connection-refused-retry', [failure('refused'), ok]),
    one('connection-dns-retry', [failure('dns'), ok], {}, 'EffectFree'),
    one('connection-and-capacity-share-counter', [failure('refused'), cap(529), ok]),
    one('unauthorized-does-not-charge-then-capacity', [{ status: 401 }, cap(429), ok]),
    one('capacity-then-unauthorized-reenters', [cap(429), { status: 401 }, ok]),
    ...[408, 500, 502, 503, 504].flatMap(status => [
      one(`capacity-does-not-retry-${status}`, [{ status }, ok]),
      one(`effect-free-retries-${status}`, [{ status }, ok], {}, 'EffectFree'),
    ]),
  ]
}

export function randomized(seed: number) {
  let state = seed >>> 0
  function pick(n: number) {
    state ^= state << 13
    state ^= state >>> 17
    state ^= state << 5
    return (state >>> 0) % n
  }
  const count = 4 + pick(9)
  const modelCount = 1 + pick(3)
  const concurrency = 1 + pick(3)
  const maxRetries = pick(3)
  const random = [0.25, 0.5, 0.75][pick(3)]
  const maxQueueDepth = 2 + pick(count)
  const recoveryBudgetMs = 1000 + pick(5) * 1000
  const kinds: RetryClass[] = ['Capacity', 'EffectFree', 'None']
  const failures: Outcome[] = [cap(429), cap(529), cap(429, '1.5'), cap(529, '0'), { status: 502 }, failure('dns'), failure('reset'), failure('timeout'), ok, ok, ok]
  const steps: Step[] = []
  const ids: string[] = []
  for (let i = 0; i < count; i++) {
    const id = `r${String(i).padStart(2, '0')}`
    steps.push(d(id, [failures[pick(failures.length)], failures[pick(failures.length)], ok], models[i < modelCount ? i : pick(modelCount)], kinds[pick(kinds.length)]))
    ids.push(id)
    const selected = ids[pick(ids.length)]
    switch (pick(5)) {
      case 0: steps.push(a(1 + pick(5000))); break
      case 1: steps.push(b(selected)); break
      case 2: steps.push(r(selected)); break
      case 3: steps.push(s); break
    }
  }
  steps.push(...ids.map(r), a(125000))
  return schedule(`random-${String(seed).padStart(3, '0')}`, steps,
    { seed, concurrency, maxRetries, maxQueueDepth, recoveryBudgetMs, random })
}
