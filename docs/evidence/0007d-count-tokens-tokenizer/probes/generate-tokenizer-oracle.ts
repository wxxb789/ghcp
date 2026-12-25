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
  // U+FEFF: the reference keys its rank map by `TextDecoder`-decoded strings, so the nine o200k and eight cl100k
  // ranks whose bytes begin `EF BB BF` are unreachable there and it splits the BOM into byte-level ranks.
  // `TokenizerBackend` neutralizes exactly those ranks at load, so these are ordinary id-equality rows; the merged
  // shapes (`\uFEFFusing`, `\uFEFFnamespace`, `\uFEFF\n`, `\uFEFF//`, `\uFEFF#`, `\uFEFF출장안마`) are what a
  // BOM-prefixed source file hands the counter.
  '\uFEFF',
  '\uFEFFusing System;',
  '\uFEFFnamespace X',
  '\uFEFFimport os\n',
  '\uFEFF\n',
  '\uFEFF\n\n',
  '\uFEFF//',
  '\uFEFF#',
  '\uFEFF출장안마',
  'a\uFEFFb',
  '\uFEFF\uFEFF',
  ' \uFEFF',
  'the \uFEFF BOM',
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

run.write(`${fixtures}/tokenizer/manifest.json`, `${JSON.stringify({
  gptTokenizer: '3.4.0',
  call: 'encode(text, { disallowedSpecial: new Set() })',
  encodings,
  samples: samples.length,
  files: manifestFiles,
}, null, 2)}\n`)

run.finish()
