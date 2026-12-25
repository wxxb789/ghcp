import { fixtures, oracle } from './oracle-run'

const run = oracle(import.meta.url)

/** The strings `TokenizerTests` pins element for element, including non-BMP and buffer-boundary text. */
export const samples: string[] = [
  'hello',
  '<|endoftext|>',
  'hello <|endoftext|> world',
  'a\u0000b',
  '😀 café',
  '<|endofprompt|>',
  'The quick brown fox jumps over the lazy dog. 1234567890!',
  'HelloWorld helloWorld HELLO WORLD',
  '  leading two',
  'trailing   ',
  'line\r\nbreak\nnext',
  '数字12345 and 中文字符',
  'mixedCASE_With_Punct!!! ok',
  'a/b/c//d',
  '{"k":1}',
  'multiple    spaces    here',
  'tab\there',
  'NL\u00A0nbsp\u2003em',
  'ends with dot.',
  '',
  "'s",
  "'''",
  "don't can't we'll they've I'm",
  '中文'.repeat(120),
  '😀'.repeat(40),
  `${'a'.repeat(300)} ${'中'.repeat(300)}`,
  // Astral letters and digits: a `u`-flag regex classifies them as whole code points, so a per-code-unit
  // scanner would split at the surrogate pair and the ids would diverge.
  'def \u{1D453}(x)',
  'ab\u{1D7CE}\u{1D7CF}9',
  'hello\u{10400}world',
  'a\u{20000}b',
  '\u{1D44E}\'a\n1 \t',
  '1.Z\u{1D44E}/Z\n',
  // cl100k_base's `\s+$` branch: a newline followed by trailing spaces is one piece, not two.
  'x\n  ',
]

const manifestFiles: { path: string, sha256: string }[] = []
const encodings = ['o200k_base', 'cl100k_base'] as const
for (const encoding of encodings) {
  const module = await import(run.module(`gpt-tokenizer/encoding/${encoding}`))
  const rows = samples.map(text => ({
    text,
    ids: module.encode(text, { disallowedSpecial: new Set<string>() }) as number[],
  }))
  run.json(`${fixtures}/tokenizer/${encoding}.oracle.json`, rows)
  manifestFiles.push(...run.files.splice(0, run.files.length))
}

/**
 * U+FEFF, the one text class where the reference cannot be reproduced (delta `count-tokens-bom`): the pinned
 * package keys its rank map by `TextDecoder`-decoded strings, so a token whose bytes start with the BOM decodes
 * to the BOM-less key and the reference splits it into two byte tokens instead of one. `declared` is the
 * shipped `Microsoft.ML.Tokenizers` backend's output, measured through `TokenizerBackend.Backend.EncodeToIds`
 * on the goal's head and guarded by `TokenizerTests.BomDeltaMatchesTheDeclaredDivergence`; `reference` stays
 * generated so a package bump that closes the gap fails the test rather than the delta silently going stale.
 */
const bomCases = [
  // A BOM that begins a piece: the reference splits it into two byte tokens, the shipped backend keeps one.
  { text: '\uFEFF', delta: true, o200k: [5574], cl100k: [3305] },
  { text: '\uFEFFimport os\n', delta: true, o200k: [5574, 561, 1994, 198], cl100k: [3305, 475, 2709, 198] },
  { text: 'a\uFEFFb', delta: true, o200k: [64, 5574, 65], cl100k: [64, 3305, 65] },
  { text: '\uFEFF\uFEFF', delta: true, o200k: [135153], cl100k: [3305, 3305] },
  // A BOM after other bytes stays inside the piece, so the reference's key keeps it and both agree.
  { text: ' \uFEFF', delta: false, o200k: [71280], cl100k: [76880] },
  { text: 'the \uFEFF BOM', delta: false, o200k: [3086, 71280, 167323], cl100k: [1820, 76880, 426, 1937] },
] as const
const bomRows: { encoding: string, text: string, reference: number[], declared: number[], delta: boolean }[] = []
for (const encoding of encodings) {
  // Runtime-resolved: the pinned checkout's package URL is only known after `oracle()` locates it.
  const module = await import(run.module(`gpt-tokenizer/encoding/${encoding}`))
  const key = encoding === 'o200k_base' ? 'o200k' : 'cl100k'
  for (const row of bomCases) {
    const reference = module.encode(row.text, { disallowedSpecial: new Set<string>() }) as number[]
    const declared = [...row[key]]
    const same = reference.length === declared.length && reference.every((id, at) => id === declared[at])
    if (same === row.delta)
      throw new Error(`${encoding} ${JSON.stringify(row.text)}: the declared ids ${same ? 'agree with' : 'differ from'} the reference against the recorded delta`)
    bomRows.push({ encoding, text: row.text, reference, declared, delta: row.delta })
  }
}

run.json(`${fixtures}/tokenizer/bom-delta.json`, bomRows)
manifestFiles.push(...run.files.splice(0, run.files.length))

run.write(`${fixtures}/tokenizer/manifest.json`, `${JSON.stringify({
  gptTokenizer: '3.4.0',
  call: 'encode(text, { disallowedSpecial: new Set() })',
  encodings,
  samples: samples.length,
  bomSamples: bomRows.length,
  bomDeltas: bomRows.filter(staticRow => staticRow.delta).length,
  files: manifestFiles,
}, null, 2)}\n`)

run.finish()
