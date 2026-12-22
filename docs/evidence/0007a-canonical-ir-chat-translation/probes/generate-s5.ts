import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { oracle } from './oracle-run'
import { chat, chatTokenPatch, fixtureModel, serverHarness, sseType } from './reference-server'

const run = oracle(import.meta.url)
// Select the reference checkout after entering scratch and installing the fetch stub.
const { createServer } = await import(run.ghcProxy('src/server.ts'))
const exchange = await serverHarness(run, () => createServer({ logRequests: false }))
const input = { ...JSON.parse(readFileSync(join(run.root, 'bench/scenarios/s3/request.json'), 'utf8')), model: fixtureModel, stream: true }
const frame = (value: object) => `data: ${JSON.stringify({ id: 'chatcmpl-s5', model: fixtureModel, ...value })}\n\n`
const delta = (delta: object, finish_reason: string | null = null) => frame({ choices: [{ index: 0, delta, finish_reason }] })
const args = (argumentsText: string) => delta({ tool_calls: [{ index: 0, function: { arguments: argumentsText } }] })
const wire = [
  delta({ reasoning_text: 'Fixture prelude.' }), delta({ content: 'Calling the tool.' }),
  delta({ tool_calls: [{ index: 0, id: 'call-s5', type: 'function', function: { name: 'read', arguments: '{"data":"' } }] }),
  ...Array.from({ length: 194 }, (_, index) => args(String(index % 10))),
  args('"}'), delta({}, 'tool_calls'),
  frame({ choices: [], usage: { prompt_tokens: 3100, completion_tokens: 250, prompt_tokens_details: { cached_tokens: 1000 } } }),
  'data: [DONE]\n\n',
].join('')
const outcome = await exchange(input, { upstream: () => new Response(wire, { headers: { 'content-type': sseType } }) })
const dispatch = outcome.dispatches[0]
if (dispatch?.path !== chat || outcome.status !== 200 || outcome.contentType !== sseType)
  throw new Error(`Unexpected S5 exchange: ${outcome.status} ${dispatch?.path} ${outcome.contentType}`)

const dir = 'bench/scenarios/s5'
const upstream = JSON.parse(dispatch.body)
const { expected, deltas } = chatTokenPatch(upstream)
run.write(`${dir}/request.json`, `${JSON.stringify(input)}\n`)
run.write(`${dir}/response.sse`, wire)
run.write(`${dir}/client.messages.sse`, outcome.body)
run.json(`${dir}/upstream.chat.oracle.json`, upstream)
run.json(`${dir}/upstream.chat.json`, expected)
run.json(`${dir}/upstream.chat.meta.json`, { oracleStatus: outcome.status, expectedStatus: outcome.status, deltas, upstreamCalls: outcome.dispatches.length })
run.finish()
