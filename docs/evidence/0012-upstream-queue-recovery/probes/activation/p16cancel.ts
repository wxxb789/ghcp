// Review probe: ghc-proxy awaitApproval with real consola prompt fed Escape / Ctrl+C on piped stdin. No network.
globalThis.fetch = (async () => { throw new Error('no fetch') }) as any
const { awaitApproval } = await import('file:///Q:/repos/ghc-proxy/src/guard/approval.ts')
const timer = setTimeout(() => { console.log(JSON.stringify({ result: 'pending at 5000 ms' })); process.exit(0) }, 5000)
try { await awaitApproval(); console.log(JSON.stringify({ result: 'approved' })) }
catch (e: any) { console.log(JSON.stringify({ result: 'rejected', status: e?.status, body: e?.body })) }
clearTimeout(timer); process.exit(0)
