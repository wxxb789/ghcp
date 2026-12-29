import { createHash } from 'node:crypto'
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { pathToFileURL } from 'node:url'
import { evidence, json, root } from './parse-count-thresholds'

export const referenceCommit = 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f'
const referenceRoot = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
const startSource = 'src/start.ts'
const shellSource = 'src/cli/shell.ts'
export const sources = [startSource, shellSource]
export const fixtureDirectory = join(root, 'tests', 'Ghcp.CodecTests', 'Fixtures', 'ClaudeCodeLaunchLine')
export const oracleFiles = [
  'tests/Ghcp.CodecTests/Fixtures/ClaudeCodeLaunchLine/launch-oracle.json',
  'tests/Ghcp.CodecTests/Fixtures/ClaudeCodeLaunchLine/shell-detect-cases.json',
  'tests/Ghcp.CodecTests/Fixtures/ClaudeCodeLaunchLine/model-choice-cases.json',
]

const envKeys = [
  'ANTHROPIC_BASE_URL',
  'ANTHROPIC_AUTH_TOKEN',
  'ANTHROPIC_MODEL',
  'ANTHROPIC_DEFAULT_SONNET_MODEL',
  'ANTHROPIC_DEFAULT_HAIKU_MODEL',
  'CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC',
]
const envValues = (serverUrl: string, selectedModel: string, selectedSmallModel: string) => [
  serverUrl,
  'dummy',
  selectedModel,
  selectedModel,
  selectedSmallModel,
  '1',
]
const envMap = (serverUrl: string, selectedModel: string, selectedSmallModel: string) =>
  Object.fromEntries(envKeys.map((key, index) => [key, envValues(serverUrl, selectedModel, selectedSmallModel)[index]]))

// The case list is hand-authored; every expected line comes from the pinned reference's `generateEnvScript`.
const cases = [
  { id: 'BashLineUsesExport', shell: 'Bash' },
  { id: 'ZshLineUsesExport', shell: 'Zsh' },
  { id: 'ShLineUsesExport', shell: 'Sh' },
  { id: 'FishLineUsesSetGxAndAmpersand', shell: 'Fish' },
  { id: 'PowerShellLineUsesEnvAssignments', shell: 'PowerShell' },
  { id: 'CmdLineUsesSetAndSingleAmpersand', shell: 'Cmd' },
  {
    id: 'EnvOrderAndModelPlacementMatchReference', shell: 'Bash',
    serverUrl: 'http://base.localhost:49213', selectedModel: 'primary-x.10', selectedSmallModel: 'small-2.12',
  },
  {
    id: 'PowerShellSingleQuotesAreDoubled', shell: 'PowerShell',
    serverUrl: "http://127.0.0.1:4141/one'two", selectedModel: "it's John's", selectedSmallModel: "small'",
  },
  {
    id: 'CmdDoubleQuotesAreDoubled', shell: 'Cmd',
    serverUrl: 'http://127.0.0.1:4141/one"two', selectedModel: 'main "quoted"', selectedSmallModel: 'small"',
  },
  {
    id: 'RawBash', shell: 'Bash',
    serverUrl: 'http://127.0.0.1:4141/with space?x=1&y=$x', selectedModel: 'raw \'model\' "name"', selectedSmallModel: 'small;$x|&',
  },
  {
    id: 'RawZsh', shell: 'Zsh',
    serverUrl: 'http://127.0.0.1:4141/with space?x=1&y=$x', selectedModel: 'raw \'model\' "name"', selectedSmallModel: 'small;$x|&',
  },
  {
    id: 'RawFish', shell: 'Fish',
    serverUrl: 'http://127.0.0.1:4141/with space?x=1&y=$x', selectedModel: 'raw \'model\' "name"', selectedSmallModel: 'small;$x|&',
  },
  {
    id: 'RawSh', shell: 'Sh',
    serverUrl: 'http://127.0.0.1:4141/with space?x=1&y=$x', selectedModel: 'raw \'model\' "name"', selectedSmallModel: 'small;$x|&',
  },
  { id: 'EmptyBash', shell: 'Bash', commandToRun: '' },
  { id: 'EmptyCmd', shell: 'Cmd', commandToRun: '' },
  { id: 'EmptyFish', shell: 'Fish', commandToRun: '' },
  { id: 'EmptyPowerShell', shell: 'PowerShell', commandToRun: '' },
  { id: 'CustomCommandIsAppendedUnchanged', shell: 'Fish', commandToRun: 'claude --model "my-choice"' },
].map(entry => ({
  serverUrl: 'http://127.0.0.1:4141',
  selectedModel: 'main-model-4.6',
  selectedSmallModel: 'small-model-4.5',
  commandToRun: 'claude',
  ...entry,
}))

const shellEnvironment: Record<string, { platform: string; variable: string; value?: string }> = {
  Bash: { platform: 'linux', variable: 'SHELL', value: '/bin/bash' },
  Zsh: { platform: 'linux', variable: 'SHELL', value: '/usr/bin/zsh' },
  Sh: { platform: 'linux', variable: 'SHELL', value: '/bin/sh' },
  Fish: { platform: 'linux', variable: 'SHELL', value: '/usr/local/bin/fish' },
  PowerShell: { platform: 'win32', variable: 'PSModulePath', value: 'C:\\Modules' },
  Cmd: { platform: 'win32', variable: 'ComSpec', value: 'C:\\Windows\\System32\\cmd.exe' },
}

const sha256 = (path: string) => createHash('sha256').update(readFileSync(path)).digest('hex')

if (import.meta.main) {
  const startText = readFileSync(join(referenceRoot, startSource), 'utf8')
  let cursor = -1
  for (const key of [...envKeys, "'claude'"]) {
    const index = startText.indexOf(key, cursor + 1)
    if (index < 0 || index < cursor) throw new Error(`Pinned ${startSource} no longer builds the env map in order at ${key}`)
    cursor = index
  }
  if (!startText.includes("ANTHROPIC_AUTH_TOKEN: 'dummy'"))
    throw new Error(`Pinned ${startSource} no longer sets the dummy auth token`)

  const clean = Bun.spawnSync(['git', '-C', referenceRoot, 'status', '--porcelain']).stdout.toString().trim() === ''
    && Bun.spawnSync(['git', '-C', referenceRoot, 'rev-parse', 'HEAD']).stdout.toString().trim() === referenceCommit
  if (!clean) throw new Error(`Reference checkout ${referenceRoot} is not the clean pinned commit ${referenceCommit}`)

  const restored = {
    platform: process.platform,
    env: { ...process.env },
  }
  // Static import cannot work: the module path is the runtime-selected pinned reference checkout.
  const reference = await import(pathToFileURL(join(referenceRoot, shellSource)).href) as {
    generateEnvScript: (env: Record<string, string>, commandToRun?: string) => string
  }

  const launchOracle: Record<string, Record<string, string>> = {}
  try {
    for (const entry of cases) {
      const environment = shellEnvironment[entry.shell]
      Object.defineProperty(process, 'platform', { value: environment.platform, configurable: true })
      for (const key of ['PSModulePath', 'PSExecutionPolicyPreference', 'POWERSHELL_DISTRIBUTION_CHANNEL',
        'CODEX_SHELL', 'npm_config_script_shell', 'SHELL', 'ComSpec']) delete process.env[key]
      process.env[environment.variable] = environment.value!
      const expected = reference.generateEnvScript(
        envMap(entry.serverUrl, entry.selectedModel, entry.selectedSmallModel), entry.commandToRun)
      launchOracle[entry.id] = {
        shell: entry.shell,
        serverUrl: entry.serverUrl,
        selectedModel: entry.selectedModel,
        selectedSmallModel: entry.selectedSmallModel,
        ...(entry.commandToRun === 'claude' ? {} : { commandToRun: entry.commandToRun }),
        expected,
      }
    }
  } finally {
    process.env = restored.env
    Object.defineProperty(process, 'platform', { value: restored.platform, configurable: true })
  }

  const sorted = Object.fromEntries(Object.keys(launchOracle).sort().map(key => [key, launchOracle[key]]))
  const out = resolve(process.argv[2] ?? evidence)
  const outProbes = join(out, 'probes')
  mkdirSync(outProbes, { recursive: true })
  writeFileSync(join(fixtureDirectory, 'launch-oracle.json'), json(sorted))
  writeFileSync(join(outProbes, 'launch-oracle.json'), json(sorted))

  const files = Object.fromEntries(oracleFiles.map(path => [path, {
    sha256: sha256(join(root, path)),
  }]))
  const sources = Object.fromEntries([startSource, shellSource].map(path => [path, {
    sha256: sha256(join(referenceRoot, path)),
  }]))
  const manifest = { commit: referenceCommit, clean: true, files, sources }
  writeFileSync(join(outProbes, 'claude-code-oracle.manifest.json'), json(manifest))

  const fixtureManifest = {
    commit: referenceCommit,
    files: Object.entries(files).map(([path, value]) => ({ path, sha256: value.sha256 })),
  }
  writeFileSync(join(fixtureDirectory, 'manifest.json'), json(fixtureManifest))
  console.log(`Claude Code oracle generated from ${referenceCommit} (${cases.length} cases).`)
}
