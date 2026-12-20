// p9: what --idle-timeout closes on Bun 1.4.5: (a) a connection that sends nothing, (b) a keep-alive connection idle after a response, (c) a pending non-disabled route.
const { createServer } = await import('file:///Q:/repos/ghc-proxy/src/server.ts')
const { listenRuntimeServer } = await import('file:///Q:/repos/ghc-proxy/src/lib/server-runtime.ts')
const { authStore, modelCache } = await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default
consola.level = -999
authStore.copilotToken = 'probe-dummy'; authStore.copilotTokenExpiresAt = Date.now() + 3600_000
modelCache.cacheModels({ object: 'list', data: [] })
const realFetch = globalThis.fetch
globalThis.fetch = (async (input: any, init: any) => { const u = new URL(new Request(input, init).url); if (u.hostname !== '127.0.0.1') return new Promise((_, rej) => init?.signal?.addEventListener('abort', () => rej(init.signal.reason))); return realFetch(input, init) }) as any
const app = createServer({ logRequests: false, idleTimeout: 2 })
const listener = await listenRuntimeServer(app, { port: 0, hostname: '127.0.0.1' })
function sock(payload: string | null) {
  return new Promise<{ closedAfterMs: number, bytes: number }>((resolve) => {
    const t0 = performance.now(); let bytes = 0; let done = false
    const finish = () => { if (!done) { done = true; resolve({ closedAfterMs: Math.round(performance.now() - t0), bytes }) } }
    setTimeout(() => { finish() }, 12000)
    Bun.connect({ hostname: '127.0.0.1', port: listener.port, socket: {
      open(s) { if (payload) s.write(payload) },
      data(_s, d) { bytes += d.length },
      close() { finish() }, error() { finish() }, end() { finish() },
    } })
  })
}
const out: any = {}
const [silent, keepAlive, pendingEmbeddings] = await Promise.all([
  sock(null),
  sock('GET /health HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n'),
  sock('POST /v1/embeddings HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\nContent-Length: 31\r\n\r\n{"model":"gpt-4.1","input":"x"}'),
])
out.silentConnection = silent; out.keepAliveAfterResponse = keepAlive; out.pendingEmbeddings = pendingEmbeddings
out.note = 'closedAfterMs 12000 = still open at probe deadline'
console.log(JSON.stringify(out, null, 1))
await listener.close(true)
process.exit(0)
