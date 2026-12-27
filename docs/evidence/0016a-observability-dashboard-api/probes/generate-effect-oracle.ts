import { fixtures, oracle, proxyCommit } from './oracle-run'

/**
 * Imports ghc-proxy's `src/observability/effects.ts` at the pinned commit and writes the 35
 * effect definitions in order plus the model-tag and strategy mapping rows.
 */
const run = oracle(import.meta.url)
const effects = await import(run.ghcProxy('src/observability/effects.ts'))

const definitions = Object.entries(effects.PROXY_EFFECT_DEFINITIONS).map(([id, definition]) => ({
  id,
  category: (definition as { category: string }).category,
  label: (definition as { label: string }).label,
}))

const tags = ['AUTO_CORRECT', 'CONFIG_REWRITE', 'COMPACT', 'MODEL_RESOLVE', 'OVERLOAD_FALLBACK', 'UNKNOWN'] as const
const modelTransforms = tags.map(tag => ({
  tag,
  effect: effects.effectForModelTransform(tag) ?? null,
}))

const strategyPairs = [
  ['anthropic-messages', 'native-messages'],
  ['anthropic-messages', 'responses-api'],
  ['anthropic-messages', 'chat-completions'],
  ['responses', 'responses-passthrough'],
  ['responses', 'responses-chat-completions'],
  ['openai-chat', 'chat-completions'],
  ['responses', 'chat-completions'],
] as const
const strategies = strategyPairs.map(([protocol, strategy]) => ({
  protocol,
  strategy,
  effect: effects.effectForStrategy(protocol, strategy) ?? null,
}))

run.json(`${fixtures}/effect-catalog.oracle.json`, {
  ghcProxyCommit: proxyCommit,
  definitions,
  modelTransforms,
  strategies,
})
run.finish()
