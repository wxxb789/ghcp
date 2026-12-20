globalThis.fetch = (async () => { throw new Error('no fetch') }) as any
const { parseRetryAfterMs } = await import('file:///Q:/repos/ghc-proxy/src/clients/upstream-queue-recovery.ts')
const now = Date.parse('2026-12-19T00:00:00Z')
const cases = ['Sat, 19 Dec 2026 00:00:10 GMT', 'Mon, 19 Dec 2026 00:00:10 GMT', 'Sat, 31 Feb 2027 00:00:10 GMT', 'Sat, 19 Dec 2026 24:00:10 GMT', 'Sat, 19 Dec 2026 23:59:60 GMT', ' 7 ', '7 ', '07', '1.', '.5', '0.0001']
const out: Record<string, unknown> = {}
for (const v of cases) { const h = new Headers(); h.set('retry-after', v); out[JSON.stringify(v)] = parseRetryAfterMs(h, now) ?? null }
console.log(JSON.stringify(out)); process.exit(0)
