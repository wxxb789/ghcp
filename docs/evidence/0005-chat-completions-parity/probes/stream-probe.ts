// Q7 probe: runStrategy + chat strategy + sseAdapter for chat response modes/frames.
import { events } from 'Q:/repos/ghc-proxy/node_modules/fetch-event-stream/esm/mod.js'
const root = process.argv[2] ?? 'Q:/repos/ghc-proxy'
const { OpenAIChatAdapter } = await import(root + '/src/adapters/openai-chat-adapter.ts')
const { createChatCompletionsStrategy } = await import(root + '/src/routes/chat-completions/strategy.ts')
const { runStrategy } = await import(root + '/src/lib/execution-strategy.ts')
const { sseAdapter } = await import(root + '/src/lib/sse-adapter.ts')

async function collect(gen) {
  const out = []
  for await (const item of gen) {
    out.push(item.toSSE())
  }
  return out
}

async function runCase(name, planPayload, upstream, contentType) {
  const adapter = new OpenAIChatAdapter()
  const plan = adapter.toCapiPlan(planPayload)
  const client = {
    async createChatCompletions(payload) {
      const response = new Response(upstream, { status: 200, headers: contentType ? { 'content-type': contentType } : {} })
      if (payload.stream === true) {
        // CopilotClient.requestStreamable returns events(response) when stream=true.
        // Wrap the fes EventSource (async iterable) into the SSEStreamChunk shape the real client yields.
        async function* chunks() {
          for await (const event of events(response)) {
            yield event
          }
        }
        return chunks()
      }
      return await response.json()
    },
  }
  const signal = new AbortController().signal
  try {
    const strategy = createChatCompletionsStrategy(client, adapter, plan, signal)
    const result = await runStrategy(strategy, { signal, cleanup: () => {} })
    if (result.kind === 'json') {
      console.log(name, 'JSON', JSON.stringify(result.data))
    } else {
      const items = await collect(sseAdapter(result.generator))
      console.log(name, 'SSE', JSON.stringify(items))
    }
  } catch (error) {
    console.log(name, 'THROW', error?.name, JSON.stringify(String(error?.message ?? error)))
  }
}

await runCase('stream-json-body', { model: 'm', messages: [{ role: 'user', content: 'x' }], stream: true }, '{"id":"x","choices":[]}', 'application/json')
await runCase('stream-json-body-noct', { model: 'm', messages: [{ role: 'user', content: 'x' }], stream: true }, '{"id":"x","choices":[]}', null)
await runCase('nonstream-sse-body', { model: 'm', messages: [{ role: 'user', content: 'x' }] }, 'data: {"id":"x","choices":[{"index":0,"delta":{"content":"a"},"finish_reason":null,"logprobs":null}]}\n\n', 'text/event-stream')
await runCase('nonstream-nochoices', { model: 'm', messages: [{ role: 'user', content: 'x' }] }, '{"id":"x"}', 'application/json')
await runCase('stream-unprojectable-nonjson', { model: 'm', messages: [{ role: 'user', content: 'x' }], stream: true }, 'data: {"id":"x","choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":null,"logprobs":null}]}\n\ndata: not-json\n\ndata: {"id":"y","choices":[{"index":0,"delta":{"content":"after"},"finish_reason":null,"logprobs":null}]}\n\ndata: [DONE]\n\n', 'text/event-stream')
await runCase('stream-unprojectable-nochoices', { model: 'm', messages: [{ role: 'user', content: 'x' }], stream: true }, 'data: {"id":"x","choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":null,"logprobs":null}]}\n\ndata: {"id":"y"}\n\ndata: [DONE]\n\n', 'text/event-stream')
await runCase('stream-unprojectable-deltanull', { model: 'm', messages: [{ role: 'user', content: 'x' }], stream: true }, 'data: {"id":"x","choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":null,"logprobs":null}]}\n\ndata: {"id":"y","choices":[{"index":0,"delta":null,"finish_reason":null,"logprobs":null}]}\n\ndata: [DONE]\n\n', 'text/event-stream')
await runCase('stream-delta-primitive', { model: 'm', messages: [{ role: 'user', content: 'x' }], stream: true }, 'data: {"id":"x","choices":[{"index":0,"delta":5,"finish_reason":null,"logprobs":null}]}\n\ndata: {"id":"x","choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":null,"logprobs":null}]}\n\ndata: [DONE]\n\n', 'text/event-stream')
await runCase('stream-multidata', { model: 'm', messages: [{ role: 'user', content: 'x' }], stream: true }, 'data: {"id":"x",\ndata: "choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":null,"logprobs":null}]}\n\ndata: [DONE]\n\n', 'text/event-stream')
await runCase('stream-meta', { model: 'm', messages: [{ role: 'user', content: 'x' }], stream: true }, 'id: 7\nevent: message\n: comment\nretry: 5\ndata: {"id":"x","choices":[{"index":0,"delta":{"role":"developer","content":"ok","reasoning_text":"r","tool_calls":null},"finish_reason":null,"logprobs":null}]}\n\ndata:\n\ndata: [DONE]\n\n', 'text/event-stream')
