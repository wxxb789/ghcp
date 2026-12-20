// p5: unit-level edges. HOME/USERPROFILE redirected to a temp dir BEFORE ghc-proxy import (config path is computed at load).
process.env.USERPROFILE = 'Q:/.tools/.temp/g12probe/home'; process.env.HOME = 'Q:/.tools/.temp/g12probe/home'
Math.random = () => 0.5
const fs = await import('node:fs')
const realFetch = globalThis.fetch
globalThis.fetch = (async () => { throw new Error('p5: unexpected fetch') }) as any
await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const { RateLimiter } = await import('file:///Q:/repos/ghc-proxy/src/state/rate-limiter.ts')
const { parseIntArg } = await import('file:///Q:/repos/ghc-proxy/src/start.ts')
const { readConfig, getCachedConfig } = await import('file:///Q:/repos/ghc-proxy/src/lib/config.ts')
const { PATHS } = await import('file:///Q:/repos/ghc-proxy/src/lib/paths.ts')
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default
const warns: string[] = []
consola.level = 3
;(consola as any).warn = (m: string) => warns.push(String(m))
;(consola as any).debug = () => {}
const out: any = { configPath: PATHS.CONFIG_PATH.replaceAll('\\', '/') }

// U1 RateLimiter with stubbed Date.now and recorded waits
{
  let now = 1_000_000
  const realNow = Date.now; Date.now = () => now
  const waits: number[] = []
  const rl = new RateLimiter(async (ms: number) => { waits.push(ms) })
  const res: any = {}
  const tryAcq = async (i: number | undefined, w: boolean) => { try { await rl.acquire(i, w); return 'ok' } catch (e: any) { return `${e.status}:${JSON.stringify(e.body)}` } }
  res.undefinedInterval = [await tryAcq(undefined, false), await tryAcq(undefined, true)]
  rl.reset(); warns.length = 0
  res.noWait = [await tryAcq(10, false), await tryAcq(10, false)]; res.noWaitWarn = [...warns]
  now += 9_999; res.noWaitAt9999 = await tryAcq(10, false)
  now += 1; res.noWaitAt10000 = await tryAcq(10, false)
  rl.reset(); warns.length = 0; now = 2_000_000
  res.waitMode = [await tryAcq(10, true), await tryAcq(10, true), await tryAcq(10, true)]; res.waitModeWaits = [...waits]; res.waitWarn = [...warns]
  now += 4_500; waits.length = 0; res.waitModeLater = await tryAcq(10, true); res.waitModeLaterWaits = [...waits]
  rl.reset(); waits.length = 0
  res.zeroInterval = [await tryAcq(0, false), await tryAcq(0, false), await tryAcq(0, false)]
  rl.reset(); now = 3_000_000; warns.length = 0
  await tryAcq(10, false); now += 1; res.ceilMessage = await tryAcq(10, false); res.ceilWarn = [...warns]
  Date.now = realNow
  out.U1 = res
}

// U2 parseIntArg (CLI numeric flags)
{
  warns.length = 0
  const res: any = {}
  for (const [raw, min, max] of [['5', 0, undefined], ['0', 0, undefined], [' 7 ', 0, undefined], ['-1', 0, undefined], ['1.5', 0, undefined], ['abc', 0, undefined], ['', 0, undefined], ['1e3', 0, undefined], ['0', 1, undefined], ['3', 0, 2], ['2', 0, 2], ['121', 1, 120], ['9007199254740993', 0, undefined], ['+5', 0, undefined], ['0x10', 0, undefined]] as const)
    res[`${JSON.stringify(raw)}[${min},${max ?? 'max'}]`] = parseIntArg(raw, 'rate-limit', 'Rate limiting disabled.', min, max) ?? null
  res.warns = [...warns]
  out.U2 = res
}

// U3 overloadFallbacks sanitize via readConfig on a temp config.json
{
  fs.mkdirSync(PATHS.APP_DIR, { recursive: true })
  const cases: Record<string, any> = {
    mixed: { overloadFallbacks: { 'a': 'b', ' c ': ' d ', 'e': 'e', 'f': ' ', '': 'g', 'h': 'i', 'i': 'h', 'j': ' j ' } },
    notObject: { overloadFallbacks: ['a'] },
    nonString: { overloadFallbacks: { a: 1 } },
    queueBad: { upstreamQueueMaxRetries: 3, upstreamQueueConcurrency: 0, upstreamRecoveryBudgetSeconds: 121, upstreamQueueBaseDelaySeconds: -1, upstreamQueueMaxDelaySeconds: 0 },
    queueGood: { upstreamQueueMaxRetries: 2, upstreamQueueConcurrency: 3, upstreamRecoveryBudgetSeconds: 1, upstreamQueueBaseDelaySeconds: 0, upstreamQueueMaxDelaySeconds: 1 },
  }
  const res: any = {}
  for (const [name, cfg] of Object.entries(cases)) {
    warns.length = 0
    fs.writeFileSync(PATHS.CONFIG_PATH, JSON.stringify(cfg))
    let err: any
    try { await readConfig() } catch (e: any) { err = e?.message }
    const c = getCachedConfig()
    res[name] = { overloadFallbacks: c.overloadFallbacks ?? null, queue: { r: c.upstreamQueueMaxRetries ?? null, c: c.upstreamQueueConcurrency ?? null, b: c.upstreamRecoveryBudgetSeconds ?? null, bd: c.upstreamQueueBaseDelaySeconds ?? null, md: c.upstreamQueueMaxDelaySeconds ?? null }, err: err ?? null, warns: [...warns] }
  }
  fs.rmSync(PATHS.CONFIG_PATH)
  out.U3 = res
}
globalThis.fetch = realFetch
console.log(JSON.stringify(out, null, 1))
process.exit(0)
