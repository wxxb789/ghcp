// p12: Bun idleTimeout bounds as ghc-proxy passes them (createRuntimeApp + listenRuntimeServer), loopback port 0.
const { createRuntimeApp, listenRuntimeServer } = await import('file:///Q:/repos/ghc-proxy/src/lib/server-runtime.ts')
const out: any = {}
for (const v of [0, 1, 120, 255, 256, 300, undefined]) {
  try {
    const app = createRuntimeApp({ idleTimeout: v as any }).get('/', () => 'ok')
    const l = await listenRuntimeServer(app, { port: 0, hostname: '127.0.0.1' })
    out[String(v)] = 'listening'
    await l.close(true)
  } catch (e: any) { out[String(v)] = `throws ${e?.name}: ${String(e?.message).slice(0, 120)}` }
}
console.log(JSON.stringify(out, null, 1)); process.exit(0)
