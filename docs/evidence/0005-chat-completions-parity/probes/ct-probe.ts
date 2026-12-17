const root = process.argv[2] ?? 'Q:/repos/ghc-proxy'
const { createServer } = await import(root + '/src/server.ts')
const app = createServer({ logRequests: false })
const h = (app.app ?? app)
const send = async (name, body, ct) => {
  const headers = ct === undefined ? {} : { 'content-type': ct }
  const r = await h.handle(new Request('http://127.0.0.1:4141/chat/completions', { method: 'POST', headers, body }))
  console.log(name, r.status, (await r.text()).slice(0, 500))
}
const valid = '{"model":"m","messages":[{"role":"user","content":"x"}]}'
const invalid = '{"model":"","messages":[{"role":"user","content":"x"}]}'
await send('valid-json', valid, 'application/json')
await send('valid-json-params', valid, 'application/json; charset=utf-8')
await send('valid-upper', valid, 'Application/JSON')
await send('valid-title', valid, 'application/json; charset=UTF-8')
await send('valid-form', valid, 'application/x-www-form-urlencoded')
await send('invalid-upper', invalid, 'Application/JSON')
await send('invalid-form', invalid, 'application/x-www-form-urlencoded')
await send('valid-missing', valid, undefined)
await send('valid-text', valid, 'text/plain')
await send('valid-octet', valid, 'application/octet-stream')
