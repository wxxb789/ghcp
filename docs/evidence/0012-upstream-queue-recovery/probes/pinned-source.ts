import { relative } from 'node:path'

export const ghcProxy = 'Q:/repos/ghc-proxy'
export const pin = 'a2ace268cae2ffef08ea228d3b350da9bf089b71'

const git = (...args: string[]) => {
  const result = Bun.spawnSync(['git', '-C', ghcProxy, ...args], { stderr: 'pipe' })
  if (result.exitCode !== 0) throw new Error(result.stderr.toString())
  return result.stdout
}

// Keep module resolution (including the reference's installed dependencies) in
// the reference checkout, but load changed source files from the pinned blobs.
const changed = new Set(git('diff', '--name-only', '-z', pin, '--', 'src').toString().split('\0').filter(Boolean))
if (changed.size) {
  // Bun 1.4.5 requires every matching onLoad callback to return a result.
  const names = [...changed].map(name => name.slice('src/'.length).split('/')
    .map(segment => segment.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('[/\\\\]'))
  const filter = new RegExp(`[/\\\\]ghc-proxy[/\\\\]src[/\\\\](?:${names.join('|')})$`)
  Bun.plugin({
    name: 'ghc-proxy-pinned-source',
    setup(builder) {
      builder.onLoad({ filter }, ({ path }) => {
        const name = relative(ghcProxy, path).replaceAll('\\', '/')
        return { contents: git('show', `${pin}:${name}`), loader: 'ts' }
      })
    },
  })
}
