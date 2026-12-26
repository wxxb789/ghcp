import { oracle, fixtures, proxyCommit } from './oracle-run'

/**
 * Drives ghc-proxy's `src/clients/ghe-domain.ts` at the pinned commit and writes the 18-row
 * `normalizeGheDomain` oracle (16 parity rows plus the two `routing-idna-ascii` delta rows).
 */
const run = oracle(import.meta.url)
const { normalizeGheDomain } = await import(run.ghcProxy('src/clients/ghe-domain.ts'))

interface InputRow {
  name: string
  input: string
  delta?: string
  ghcpError?: string
}

const inputs: InputRow[] = [
  { name: 'company-bare', input: 'company.ghe.com' },
  { name: 'company-https', input: 'https://company.ghe.com' },
  { name: 'company-https-uppercase-trailing-slash', input: 'https://Company.GHE.com/' },
  { name: 'company-padded', input: '  company.ghe.com  ' },
  { name: 'http-scheme', input: 'http://company.ghe.com' },
  { name: 'path-query', input: 'https://company.ghe.com/path?q=1' },
  { name: 'port', input: 'https://company.ghe.com:8443' },
  { name: 'userinfo', input: 'https://user:pass@company.ghe.com' },
  { name: 'ghe-com', input: 'ghe.com' },
  { name: 'github-com', input: 'github.com' },
  { name: 'evil-suffix', input: 'evil.ghe.com.attacker.com' },
  { name: 'trailing-dot', input: 'company.ghe.com.' },
  { name: 'empty', input: '' },
  { name: 'spaces', input: '   ' },
  { name: 'bad-host', input: 'bad host' },
  {
    name: 'bucher-delta',
    input: 'bücher.ghe.com',
    delta: 'routing-idna-ascii',
    ghcpError: 'Invalid GHE domain: bücher.ghe.com',
  },
  {
    name: 'percent-delta',
    input: 'a%41.ghe.com',
    delta: 'routing-idna-ascii',
    ghcpError: 'Invalid GHE domain: a%41.ghe.com',
  },
  { name: 'ipv6-literal', input: '[::1]' },
]

const rows = inputs.map(({ name, input, delta, ghcpError }) => {
  let referenceExpected: string | null = null
  let referenceError: string | null = null
  try {
    referenceExpected = normalizeGheDomain(input)
  }
  catch (error) {
    referenceError = error instanceof Error ? error.message : String(error)
  }

  if (delta === 'routing-idna-ascii') {
    if (referenceExpected === null) throw new Error(`unexpected reference rejection for ${name}: ${referenceError}`)
    return { name, input, expected: null, error: ghcpError, delta }
  }

  if (referenceExpected !== null) return { name, input, expected: referenceExpected }
  if (referenceError === null) throw new Error(`unexpected reference success for ${name}`)
  return { name, input, expected: null, error: referenceError }
})

run.json(`${fixtures}/ghe-oracle.json`, {
  ghcProxyCommit: proxyCommit,
  rows,
})
const generated = run.files.find(file => file.path === `${fixtures}/ghe-oracle.json`)
if (!generated) throw new Error('GHE oracle was not written')
run.json(`${fixtures}/manifest.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  files: [generated],
})
run.finish()
