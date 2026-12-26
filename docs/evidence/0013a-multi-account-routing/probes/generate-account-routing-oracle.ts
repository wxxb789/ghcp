import { oracle, fixtures, proxyCommit } from './oracle-run'

/**
 * Drives ghc-proxy's `src/lib/account-routing.ts` at the pinned commit and writes the 19-row
 * selection oracle (17 parity rows plus the two `routing-idna-ascii` delta rows).
 */
const run = oracle(import.meta.url)
const { compileAccountRouting, resolveAccountName } = await import(run.ghcProxy('src/lib/account-routing.ts'))

const config = {
  baseHostname: 'base.localhost',
  defaultAccount: 'default',
  hostnames: { 'default.localhost': 'default', 'a.localhost': 'a', 'b.localhost': 'b' },
}
const compiled = compileAccountRouting(config, ['default', 'a', 'b'])

const inputs: { name: string; input: string; delta?: string }[] = [
  { name: 'base', input: 'base.localhost' },
  { name: '127.0.0.1', input: '127.0.0.1' },
  { name: 'dedicated', input: 'a.localhost' },
  { name: 'uppercase-dedicated', input: 'A.LOCALHOST' },
  { name: 'trailing-dot-dedicated', input: 'a.localhost.' },
  { name: 'uppercase-trailing-dot-base', input: 'BASE.LOCALHOST.' },
  { name: 'localhost-under-non-localhost-base', input: 'localhost' },
  { name: 'unknown', input: 'unknown.localhost' },
  { name: 'ipv4', input: '127.0.0.2' },
  { name: 'ipv4-empty-part', input: '127..1' },
  { name: 'ipv4-leading-empty-part', input: '.1' },
  { name: 'ipv4-short-hex', input: '0x' },
  { name: 'ipv4-five-parts', input: '1.2.3.4.5' },
  { name: 'ipv6', input: '[::1]' },
  { name: 'bad-label', input: 'bad_label.localhost' },
  { name: 'ends-in-number', input: 'host.123' },
  { name: 'bücher.localhost', input: 'bücher.localhost', delta: 'routing-idna-ascii' },
  { name: '%41.localhost', input: '%41.localhost', delta: 'routing-idna-ascii' },
  { name: 'empty', input: '' },
]

const rows = inputs.map(({ name, input, delta }) => {
  const oracleResult = resolveAccountName(compiled, input) ?? null
  const expected = delta === 'routing-idna-ascii' ? null : oracleResult
  if (delta !== undefined && oracleResult !== (delta === 'routing-idna-ascii' && input === '%41.localhost' ? 'a' : null))
    throw new Error(`unexpected reference result for ${name}: ${oracleResult}`)
  return {
    name,
    input,
    expected,
    ...(delta === undefined ? {} : { delta }),
  }
})

const kinds = Object.fromEntries(compiled.kinds)
run.json(`${fixtures}/selection-oracle.json`, {
  ghcProxyCommit: proxyCommit,
  compiled: {
    baseHostname: compiled.baseHostname,
    defaultAccount: compiled.defaultAccount,
    hostnames: Object.fromEntries(compiled.hostnames),
    kinds,
  },
  rows,
})
const selection = run.files.find(file => file.path === `${fixtures}/selection-oracle.json`)
if (!selection) throw new Error('selection oracle was not written')
run.json(`${fixtures}/manifest.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  files: [selection],
})
run.finish()
