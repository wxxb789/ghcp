import { fixtures, oracle } from './oracle-run'

const run = oracle(import.meta.url)

const { default: consola } = await import(run.module('consola'))
consola.level = -999

const { events } = await import(run.module('fetch-event-stream'))
const { AnthropicStreamTranslator } = await import(run.ghcProxy('src/translator/anthropic/anthropic-stream-transducer.ts'))
const { serializeAnthropicSSE } = await import(run.ghcProxy('src/lib/sse-adapter.ts'))

const chunk = (text: string) =>
  `{"id":"x","model":"fixture-model","choices":[{"index":0,"delta":{"content":${JSON.stringify(text)}},"finish_reason":null,"logprobs":null}]}`

interface SseCase {
  id: string
  upstream: string
  note: string
  /** Cases the contract asserts on the translated tier as well as the passthrough. */
  translated: boolean
}

const cases: SseCase[] = [
  {
    id: 'whole-whitespace-run',
    upstream: `data:  ${chunk('a')}\n\n`,
    note: 'a whole whitespace run after the colon projects as one JSON payload',
    translated: false,
  },
  {
    id: 'nbsp-done',
    // The relocated 0007a pin keeps its original marker line, behind one projected chunk.
    upstream: `data: ${chunk('a')}\n\ndata:\u00A0[DONE]\n\n`,
    note: 'data:<NBSP>[DONE] is the done marker, not a JSON parse failure',
    translated: true,
  },
  {
    id: 'bare-data',
    upstream: 'data\n\n',
    note: 'a bare data line is ignored',
    translated: false,
  },
  {
    id: 'leading-space-data',
    upstream: ` data: ${chunk('a')}\n\n`,
    note: 'a leading-space data line is ignored by both rules',
    translated: false,
  },
  {
    id: 'done-trailing-space',
    upstream: 'data: [DONE] \n\n',
    note: 'data: [DONE] with a trailing space is not the done marker',
    translated: true,
  },
  {
    id: 'retry-only',
    upstream: 'retry: 5\n\n',
    note: 'a data-less retry frame dispatches under fetch-event-stream and is dropped by both tiers',
    translated: true,
  },
  {
    id: 'id-only',
    upstream: 'id: 7\n\n',
    note: 'a data-less id frame behaves the same',
    translated: true,
  },
  {
    id: 'tab-data',
    upstream: `data:\t${chunk('a')}\n\n`,
    note: 'fetch-event-stream strips the tab run, so the passthrough re-emits data: {...}',
    translated: false,
  },
]

const manifestFiles: { path: string, sha256: string }[] = []
for (const spec of cases) {
  const response = new Response(Buffer.from(spec.upstream, 'utf8'))
  const frames: Array<{ event?: string, id?: string, retry?: number, data: string }> = []
  for await (const frame of events(response)) {
    frames.push({
      ...(frame.event === undefined ? {} : { event: frame.event }),
      ...(frame.id === undefined ? {} : { id: frame.id }),
      ...(frame.retry === undefined ? {} : { retry: frame.retry }),
      data: frame.data ?? '',
    })
  }

  // The passthrough's documented re-emission: one `data: <payload>` frame per dispatched data frame,
  // `[DONE]` passed through, and the first payload that is not JSON ends the stream unprojectable.
  let passthrough = ''
  let unprojectable = false
  for (const frame of frames) {
    if (frame.data === '') continue
    if (frame.data === '[DONE]') {
      passthrough += 'data: [DONE]\n\n'
      continue
    }

    try {
      passthrough += `data: ${JSON.stringify(JSON.parse(frame.data))}\n\n`
    }
    catch {
      unprojectable = true
      break
    }
  }

  let translated = ''
  let translatedEvents: Array<{ event: string, data: string }> = []
  let failed = false
  if (spec.translated) {
    const translator = new AnthropicStreamTranslator()
    const emitted: Array<Record<string, unknown>> = []
    for (const frame of frames) {
      if (frame.data === '' || frame.data === '[DONE]') continue
      try {
        emitted.push(...translator.onChunk(JSON.parse(frame.data)))
      }
      catch {
        failed = true
        emitted.push(...translator.onError(new Error('invalid JSON')))
        break
      }
    }

    if (!failed) emitted.push(...translator.onDone())
    translatedEvents = serializeAnthropicSSE(emitted) as Array<{ event: string, data: string }>
    translated = translatedEvents.map(item => `event: ${item.event}\ndata: ${item.data}\n\n`).join('')
  }

  const base = `${fixtures}/sse/${spec.id}`
  run.write(`${base}.upstream.sse`, spec.upstream)
  run.write(`${base}.oracle.sse`, passthrough)
  if (spec.translated) run.write(`${base}.translated.oracle.sse`, translated)
  run.json(`${base}.meta.json`, {
    note: spec.note,
    frames,
    unprojectable,
    translated: spec.translated,
    translatedEvents,
  })
  manifestFiles.push(...run.files.splice(0, run.files.length))
}

run.write(`${fixtures}/sse/manifest.json`, `${JSON.stringify({
  ghcProxyCommit: 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f',
  cases: cases.length,
  files: manifestFiles,
}, null, 2)}\n`)

run.finish()
