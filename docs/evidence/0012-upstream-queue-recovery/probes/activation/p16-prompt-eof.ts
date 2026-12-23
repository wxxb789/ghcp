// p16: consola confirm prompt (as ghc-proxy awaitApproval calls it) with stdin at EOF (non-TTY).
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default
const t0 = performance.now()
const timer = setTimeout(() => { console.log(JSON.stringify({ result: 'still pending at 5000 ms' })); process.exit(0) }, 5000)
const v = await consola.prompt('Accept incoming request?', { type: 'confirm' })
clearTimeout(timer)
console.log(JSON.stringify({ result: typeof v === 'symbol' ? String(v) : v, ms: Math.round(performance.now() - t0) }))
process.exit(0)
