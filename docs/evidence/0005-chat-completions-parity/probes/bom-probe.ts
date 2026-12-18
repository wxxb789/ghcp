const root = process.argv[2] ?? 'Q:/repos/ghc-proxy'
const { createServer } = await import(root + '/src/server.ts')
const { parseOpenAIChatPayload } = await import(root + '/src/ingest/validation/openai-chat.ts')
const { normalizeChatRequestContext } = await import(root + '/src/core/capi/index.ts')
const { OpenAIChatAdapter } = await import(root + '/src/adapters/openai-chat-adapter.ts')

const server = createServer({ logRequests: false })
const app = server.app ?? server
const request = model => new Request('http://127.0.0.1:4141/chat/completions', {
  method: 'POST',
  headers: { 'content-type': 'application/json' },
  body: new TextEncoder().encode('\ufeff' + JSON.stringify({ model, messages: [{ role: 'user', content: 'x' }] })),
})

// The invalid model stops at local validation, so app.handle never dispatches.
const rejected = await app.handle(request(''))
const error = (await rejected.json()).error
console.log('app.handle with BOM:', rejected.status, JSON.stringify(error.details))
if (rejected.status !== 400 || error.details?.[0]?.path?.[0] !== 'model') throw new Error('BOM rejected before model validation')

const valid = request('m')
const payload = parseOpenAIChatPayload(await valid.json())
const requestContext = normalizeChatRequestContext(payload, valid.headers)
const plan = new OpenAIChatAdapter().toCapiPlan(payload, { requestContext })
const shaped = JSON.stringify(plan.payload)
console.log('shaped body:', shaped)
if (shaped.charCodeAt(0) !== 0x7b) throw new Error('shaped body is not BOM-free')
