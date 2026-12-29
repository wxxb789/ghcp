import { expect, it } from 'vitest'
import { assertPolicySelfTest, checkBuiltUi } from './build-policy.ts'

const theme = '<script src="/dashboard/theme-init.js"></script>'
const app = '<script type="module" crossorigin src="/dashboard/assets/app.js"></script>'
const css = '<link rel="stylesheet" href="/dashboard/assets/app.css">'
const html = (head = `${theme}${app}${css}`, body = '<main id="app"></main>') => ({
  path: 'index.html', text: `<!doctype html><html><head>${head}</head><body>${body}</body></html>`,
})

it('passes the policy self-test and accepts a CSP-compatible built output set', () => {
  assertPolicySelfTest()
  expect(checkBuiltUi([
    html(`<link rel="icon" href="data:,">${theme}${app}${css}`),
    { path: 'theme-init.js', text: 'document.documentElement.dataset.theme = "dark"' },
    { path: 'assets/app.js', text: 'const model = Symbol("style"); render(model)' },
    { path: 'assets/app.css', text: '@import "/dashboard/theme.css"; .shape { mask: url(#mask) }' },
  ])).toEqual([])
})

it('rejects inline scripts, including script content combined with an external src', () => {
  const findings = checkBuiltUi([html(undefined, '<script src="/dashboard/assets/app.js">boot()</script>')])
  expect(findings).toEqual([{ path: 'index.html', reason: 'Inline script is not allowed' }])
  expect(checkBuiltUi([html(undefined, '<script>boot()</script>')])).toEqual(findings)
})

it('rejects inline style elements, style attributes and event handlers in parsed templates', () => {
  const findings = checkBuiltUi([html(undefined, '<template><style>p{}</style><p STYLE="color:red" onClick="boot()"></p></template>')])
  expect(findings).toEqual([
    { path: 'index.html', reason: 'Inline style element is not allowed' },
    { path: 'index.html', reason: 'Inline style attribute is not allowed' },
    { path: 'index.html', reason: 'Inline event handler is not allowed: onclick' },
  ])
})

it('rejects direct, indirect and computed eval or Function calls using the parsed script', () => {
  const path = 'assets/app.js'
  const findings = checkBuiltUi([{ path, text: 'eval(source)\n;(0, eval)(source)\nnew Function(source)\nglobalThis["Fun"+"ction"].call(null, source)' }])
  expect(findings).toEqual([
    { path, reason: '1:1 eval() is not allowed' },
    { path, reason: '2:2 eval() is not allowed' },
    { path, reason: '3:1 new Function() is not allowed' },
    { path, reason: '4:1 Function() is not allowed' },
  ])
})

it('rejects document.write and dynamic innerHTML writes without rejecting static safe markup', () => {
  const path = 'assets/app.js'
  const findings = checkBuiltUi([{ path, text: `document['write'](source)
node['inner'+'HTML'] = source
node.innerHTML += '<span>another</span>'
node.innerHTML = '<span>safe</span>'
// document.write() and node.innerHTML = source are not statements here.` }])
  expect(findings).toEqual([
    { path, reason: '1:1 document.write() is not allowed' },
    { path, reason: '2:1 Dynamic innerHTML assignment is not allowed' },
    { path, reason: '3:1 Dynamic innerHTML assignment is not allowed' },
  ])
})

it('rejects inline styles and handlers in otherwise static innerHTML', () => {
  const path = 'assets/app.js'
  expect(checkBuiltUi([{ path, text: `element.innerHTML = '<p style="color:red" onclick="boot()">x</p>'` }])).toEqual([
    { path, reason: '1:1 Inline style attribute is not allowed' },
    { path, reason: '1:1 Inline event handler is not allowed: onclick' },
  ])
})

it('rejects external scripts and stylesheet links, including protocol-relative paths', () => {
  const findings = checkBuiltUi([html(`${theme}
    <script type="module" src="https://example.invalid/app.js"></script>
    <link rel="StyleSheet" href="//example.invalid/app.css">`)])
  expect(findings).toEqual([
    { path: 'index.html', reason: 'Script must load from /dashboard/: https://example.invalid/app.js' },
    { path: 'index.html', reason: 'Asset link must load from /dashboard/: //example.invalid/app.css' },
  ])
})

it('rejects same-origin scripts and styles that resolve outside the dashboard', () => {
  expect(checkBuiltUi([html(`${theme}<script type="module" src="/dashboard/../app.js"></script>
    <link rel="stylesheet" href="/assets/app.css">`)])).toEqual([
    { path: 'index.html', reason: 'Script must load from /dashboard/: /dashboard/../app.js' },
    { path: 'index.html', reason: 'Asset link must load from /dashboard/: /assets/app.css' },
  ])
})

it('rejects escaped CSS imports and CSS URL tokens pointing at external origins', () => {
  const path = 'assets/app.css'
  const findings = checkBuiltUi([{ path, text: String.raw`@import "\68ttps://example.invalid/style.css";
    .shape { --image: url(//example.invalid/image.png); content: "url(https://quoted.invalid)" }` }])
  expect(findings).toEqual([
    { path, reason: 'CSS @import must load from /dashboard/: https://example.invalid/style.css' },
    { path, reason: 'External CSS url() is not allowed: //example.invalid/image.png' },
  ])
})

it.each([['the module', `${app}${theme}${css}`], ['CSS', `${css}${theme}${app}`]])('requires theme-init before %s', (_asset, head) => {
  expect(checkBuiltUi([html(head)])).toEqual([
    { path: 'index.html', reason: 'theme-init.js must precede the module script and stylesheets' },
  ])
})

it.each(['async', 'defer', 'type="module"'])('rejects theme-init with %s', (attribute) => {
  const head = `<script ${attribute} src="/dashboard/theme-init.js"></script>${app}${css}`
  expect(checkBuiltUi([html(head)])).toEqual([
    { path: 'index.html', reason: 'theme-init.js must be a single synchronous script in <head>' },
  ])
})

it('rejects theme-init in the body even if it occurs before the module', () => {
  expect(checkBuiltUi([html('', `${theme}${app}`)])).toEqual([
    { path: 'index.html', reason: 'theme-init.js must be a single synchronous script in <head>' },
  ])
})
