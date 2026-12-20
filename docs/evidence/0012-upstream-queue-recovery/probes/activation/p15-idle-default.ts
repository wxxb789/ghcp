// p15: keep-alive idle close time with idleTimeout undefined (invalid --idle-timeout path) vs 120 cap check skipped.
const { createRuntimeApp, listenRuntimeServer } = await import('file:///Q:/repos/ghc-proxy/src/lib/server-runtime.ts')
const app = createRuntimeApp({ idleTimeout: undefined }).get('/h', () => 'ok')
const l = await listenRuntimeServer(app, { port: 0, hostname: '127.0.0.1' })
const r = await new Promise<number>((resolve) => { const t0 = performance.now(); let done = false; const fin = () => { if (!done) { done = true; resolve(Math.round(performance.now() - t0)) } }; setTimeout(fin, 30000)
  Bun.connect({ hostname: '127.0.0.1', port: l.port, socket: { open(s) { s.write('GET /h HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n') }, data() {}, close: fin, error: fin, end: fin } }) })
console.log(JSON.stringify({ idleTimeoutUndefinedKeepAliveClosedAfterMs: r, note: '30000 = still open at deadline' }))
await l.close(true); process.exit(0)
