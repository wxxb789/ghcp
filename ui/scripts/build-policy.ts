import { readdirSync, readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { extname, join, relative, sep } from 'node:path'
// @ts-expect-error jsdom has no declarations in the pinned toolchain; use the DOM interface below.
import { JSDOM } from 'jsdom'
import * as ts from 'typescript'

type CssNode = {
  type: string
  name?: string
  value?: string
  children?: { first?: CssNode }
  prelude?: CssNode | null
}

// Resolve the CSS parser already pinned by jsdom rather than relying on pnpm's hoisting layout.
const require = createRequire(import.meta.url)
const cssTree = createRequire(require.resolve('jsdom'))('css-tree') as {
  parse(source: string, options: { parseCustomProperty: boolean, onParseError: (error: Error) => void }): CssNode
  walk(node: CssNode, visit: (node: CssNode) => void): void
  ident: { decode(value: string): string }
}

const ORIGIN = 'http://dashboard.invalid'
const DASHBOARD = '/dashboard/'
const THEME = `${DASHBOARD}theme-init.js`
const STYLESHEET = 'link[rel~="stylesheet" i]'
const ASSET_LINK = `${STYLESHEET}, link[rel~="modulepreload" i], link[rel~="preload" i]:is([as="script" i], [as="style" i])`

function* elements(root: ParentNode): Generator<Element> {
  for (const element of root.querySelectorAll('*')) {
    yield element
    if (element.localName === 'template' && 'content' in element)
      yield* elements((element as HTMLTemplateElement).content)
  }
}

function sameOriginPath(value: string, base = `${ORIGIN}${DASHBOARD}`): string | undefined {
  // A hard-coded origin or network-path reference is never portable to the served dashboard.
  if (!value || value.startsWith('//') || value.includes('\\') || URL.canParse(value))
    return undefined
  const url = URL.parse(value, base)
  return url?.origin === ORIGIN ? url.pathname : undefined
}

function isDashboardAsset(value: string): boolean {
  return value.startsWith(DASHBOARD) && sameOriginPath(value)?.startsWith(DASHBOARD) === true
}

function markupViolations(root: ParentNode, report: (reason: string) => void): void {
  for (const element of elements(root)) {
    if (element.localName === 'script') {
      const source = element.getAttribute('src')?.trim()
      if (!source || element.textContent?.trim())
        report('Inline script is not allowed')
      if (source && !isDashboardAsset(source))
        report(`Script must load from /dashboard/: ${source}`)
    }
    else if (element.localName === 'style')
      report('Inline style element is not allowed')
    else if (element.matches(ASSET_LINK)) {
      const href = element.getAttribute('href')?.trim() ?? ''
      if (!isDashboardAsset(href))
        report(`Asset link must load from /dashboard/: ${href}`)
    }
    if (element.hasAttribute('style'))
      report('Inline style attribute is not allowed')
    for (const name of element.getAttributeNames()) {
      if (name.toLowerCase().startsWith('on'))
        report(`Inline event handler is not allowed: ${name}`)
    }
  }
}

function checkHtml(text: string, report: (reason: string) => void): void {
  const window: Window & typeof globalThis = new JSDOM(text).window
  try {
    const { document, Node } = window
    markupViolations(document, report)
    const scripts = [...document.scripts]
    const themeScripts = scripts.filter(script => script.getAttribute('src')?.trim() === THEME)
    const [theme] = themeScripts
    const type = theme?.getAttribute('type')?.trim().toLowerCase()
    if (themeScripts.length !== 1 || !theme || !document.head.contains(theme)
      || theme.hasAttribute('async') || theme.hasAttribute('defer') || theme.hasAttribute('nomodule')
      || (type && type !== 'text/javascript' && type !== 'application/javascript')) {
      report('theme-init.js must be a single synchronous script in <head>')
      return
    }
    const modules = scripts.filter(script => script.getAttribute('type')?.trim().toLowerCase() === 'module')
    if (!modules.length || [...modules, ...document.querySelectorAll(STYLESHEET)]
      .some(asset => !(theme.compareDocumentPosition(asset) & Node.DOCUMENT_POSITION_FOLLOWING)))
      report('theme-init.js must precede the module script and stylesheets')
  }
  finally {
    window.close()
  }
}

function checkCss(path: string, text: string, report: (reason: string) => void): void {
  const base = `${ORIGIN}${DASHBOARD}${path}`
  const tree = cssTree.parse(text, {
    parseCustomProperty: true,
    onParseError: error => report(`Cannot check CSS: ${error.message}`),
  })
  cssTree.walk(tree, node => {
    const name = node.name && cssTree.ident.decode(node.name).toLowerCase()
    if (node.type === 'Atrule' && name === 'import') {
      const target = node.prelude?.children?.first?.value
      if (!target || !sameOriginPath(target, base)?.startsWith(DASHBOARD))
        report(`CSS @import must load from /dashboard/: ${target ?? ''}`)
    }
    if (node.type === 'Url' || (node.type === 'Function' && name === 'url')) {
      const value = (node.type === 'Url' ? node.value : node.children?.first?.value)?.trim()
      // Fragments and images embedded as data are allowed by the dashboard CSP.
      if (!value || (!value.toLowerCase().startsWith('data:') && !sameOriginPath(value, base)))
        report(`External CSS url() is not allowed: ${value ?? ''}`)
    }
  })
}

function unwrap(expression: ts.Expression): ts.Expression {
  while (ts.isParenthesizedExpression(expression))
    expression = expression.expression
  return expression
}

function staticString(expression: ts.Expression): string | undefined {
  expression = unwrap(expression)
  if (ts.isStringLiteralLike(expression))
    return expression.text
  if (ts.isBinaryExpression(expression) && expression.operatorToken.kind === ts.SyntaxKind.PlusToken) {
    const left = staticString(expression.left)
    const right = staticString(expression.right)
    return left === undefined || right === undefined ? undefined : left + right
  }
  if (ts.isTemplateExpression(expression)) {
    let value = expression.head.text
    for (const span of expression.templateSpans) {
      const part = staticString(span.expression)
      if (part === undefined)
        return undefined
      value += part + span.literal.text
    }
    return value
  }
  return undefined
}

function memberName(expression: ts.Expression): string | undefined {
  expression = unwrap(expression)
  if (ts.isIdentifier(expression))
    return expression.text
  if (ts.isPropertyAccessExpression(expression))
    return expression.name.text
  if (ts.isElementAccessExpression(expression))
    return staticString(expression.argumentExpression)
  return undefined
}

function callTarget(expression: ts.Expression): ts.Expression {
  expression = unwrap(expression)
  while (ts.isBinaryExpression(expression) && expression.operatorToken.kind === ts.SyntaxKind.CommaToken)
    expression = unwrap(expression.right)
  return expression
}

function checkJavaScript(path: string, text: string, report: (reason: string) => void): void {
  const source = ts.createSourceFile(path, text, ts.ScriptTarget.Latest, false, ts.ScriptKind.JS)
  const at = (node: ts.Node, reason: string) => {
    const { line, character } = source.getLineAndCharacterOfPosition(node.getStart(source))
    report(`${line + 1}:${character + 1} ${reason}`)
  }
  const visit = (node: ts.Node) => {
    if (ts.isCallExpression(node) || ts.isNewExpression(node)) {
      let target = callTarget(node.expression)
      let name = memberName(target)
      if ((name === 'call' || name === 'apply') && (ts.isPropertyAccessExpression(target) || ts.isElementAccessExpression(target))) {
        target = callTarget(target.expression)
        name = memberName(target)
      }
      if (name === 'eval' || name === 'Function')
        at(node, `${ts.isNewExpression(node) ? 'new ' : ''}${name}() is not allowed`)
      if ((name === 'write' || name === 'writeln') && (ts.isPropertyAccessExpression(target) || ts.isElementAccessExpression(target))
        && memberName(target.expression) === 'document')
        at(node, `document.${name}() is not allowed`)
    }
    if (ts.isBinaryExpression(node)) {
      const op = node.operatorToken.kind
      const left = unwrap(node.left)
      if (op >= ts.SyntaxKind.FirstAssignment && op <= ts.SyntaxKind.LastAssignment
        && (ts.isPropertyAccessExpression(left) || ts.isElementAccessExpression(left)) && memberName(left) === 'innerHTML') {
        const template = op === ts.SyntaxKind.EqualsToken ? staticString(node.right) : undefined
        if (template === undefined)
          at(node, 'Dynamic innerHTML assignment is not allowed')
        else if (template.includes('<'))
          markupViolations(JSDOM.fragment(template) as DocumentFragment, reason => at(node, reason))
      }
    }
    ts.forEachChild(node, visit)
  }
  visit(source)
}

export function checkBuiltUi(files: readonly { path: string, text: string }[]): { path: string, reason: string }[] {
  return files.flatMap(({ path, text }) => {
    const reasons = new Set<string>()
    const report = (reason: string) => { reasons.add(reason) }
    switch (extname(path)) {
      case '.html': checkHtml(text, report); break
      case '.css': checkCss(path, text, report); break
      case '.js': checkJavaScript(path, text, report); break
    }
    return [...reasons].map(reason => ({ path, reason }))
  })
}

export function assertPolicySelfTest(): void {
  const theme = `<script src='${THEME}'></script>`
  const module = `<script type='module' src='${DASHBOARD}assets/app.js'></script>`
  const clean = checkBuiltUi([
    { path: 'index.html', text: `<head>${theme}${module}</head><main id='app'></main>` },
    { path: 'assets/app.js', text: 'const element = document.createElement("div"); element.innerHTML = ""' },
    { path: 'assets/app.css', text: '.mask { mask: url(#shape) }' },
  ])
  const findings = checkBuiltUi([
    { path: 'index.html', text: `<head>${module}${theme}<script>alert(1)</script><style>p{}</style></head><p onclick='go()'></p>` },
    { path: 'assets/app.js', text: 'eval(source); new Function(source); document.write(source); element.innerHTML = source' },
    { path: 'assets/app.css', text: '@import "//example.invalid/work.css"; .x { color: url(https://example.invalid/asset) }' },
  ])
  const expected = [
    'Inline script', 'Inline style', 'Inline event handler', 'theme-init.js must precede',
    'eval()', 'new Function()', 'document.write()', 'Dynamic innerHTML', 'CSS @import', 'External CSS url()',
  ]
  const missed = expected.filter(fragment => !findings.some(({ reason }) => reason.includes(fragment)))
  if (clean.length || missed.length)
    throw new Error(`UI policy self-test failed; flagged: ${clean.map(({ path, reason }) => `${path}: ${reason}`).join(', ') || 'none'}; missed: ${missed.join(', ') || 'none'}`)
}

function runCli(argument: string | undefined): void {
  if (argument === '--self-test') {
    assertPolicySelfTest()
    return
  }
  if (!argument)
    throw new Error('Usage: node scripts/build-policy.ts <distDir> | --self-test')
  const files = readdirSync(argument, { recursive: true, withFileTypes: true })
    .filter(entry => entry.isFile() && ['.html', '.css', '.js'].includes(extname(entry.name)))
    .map(entry => {
      const file = join(entry.parentPath, entry.name)
      return { path: relative(argument, file).split(sep).join('/'), text: readFileSync(file, 'utf8') }
    })
    .sort((left, right) => left.path.localeCompare(right.path))
  if (!files.some(file => file.path === 'index.html'))
    throw new Error('index.html: Missing dashboard shell')
  for (const { path, reason } of checkBuiltUi(files)) {
    console.error(`${path}: ${reason}`)
    process.exitCode = 1
  }
}

if (import.meta.main) {
  try {
    runCli(process.argv[2])
  }
  catch (error) {
    console.error(error instanceof Error ? error.message : error)
    process.exitCode = 1
  }
}
