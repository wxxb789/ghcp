import type { APIRequestContext, Locator, Page } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { expect, test } from '@playwright/test'

// The theme key and tokens are the product's; the tests seed and read them, never modify app state.
const THEME_KEY = 'ghcp-dashboard-theme'
const BACKGROUND = { dark: 'rgb(10, 12, 15)', light: 'rgb(243, 244, 247)' } as const
const SCREENSHOTS = process.env.GHCP_E2E_SCREENSHOT_DIR ?? ''
const MOCK_URL = process.env.GHCP_E2E_MOCK_URL ?? ''

type Theme = keyof typeof BACKGROUND
type Observed = { state: string, status?: number | null, endpoint: string, method: string, effectiveModel?: string | null, requestedModel?: string | null, selectedStrategy?: string | null, accountName?: string | null, requestId: string, errorSummary?: string | null }

interface Snapshot { active: Observed[], recent: Observed[] }

function theme(): Theme {
  const name = test.info().project.name
  if (name !== 'dark' && name !== 'light')
    throw new Error(`unexpected Playwright project ${name}`)
  return name
}

async function seedTheme(page: Page, value: Theme) {
  await page.addInitScript(([key, stored]) => localStorage.setItem(key, stored as string), [THEME_KEY, value])
}

/** Drives the mock upstream's control endpoint: `null` restores success, a number fails the next chat. */
async function failUpstream(request: APIRequestContext, status: number | null) {
  const response = await request.post(`${MOCK_URL}/__mock/control`, { data: { errorStatus: status } })
  expect(response.status()).toBe(204)
}

/** One non-streaming chat completion through ghcp, so the activity recorder sees real traffic. */
async function chat(request: APIRequestContext, model: string): Promise<number> {
  const response = await request.post('/v1/chat/completions', {
    data: { model, messages: [{ role: 'user', content: 'requests e2e' }], stream: false },
    timeout: 30_000,
  })
  return response.status()
}

async function snapshot(request: APIRequestContext): Promise<Snapshot> {
  const response = await request.get('/dashboard/api/requests')
  expect(response.status()).toBe(200)
  return await response.json() as Snapshot
}

function matchesQuery(row: Observed, query: string): boolean {
  const needle = query.trim().toLowerCase()
  return [row.endpoint, row.method, row.effectiveModel, row.requestedModel, row.selectedStrategy, row.accountName, row.requestId, row.errorSummary, row.status?.toString()]
    .some(field => field?.toLowerCase().includes(needle))
}

function shot(page: Page, name: string): Promise<Buffer> {
  if (!SCREENSHOTS)
    throw new Error('GHCP_E2E_SCREENSHOT_DIR must be set by the ui-e2e harness')
  mkdirSync(SCREENSHOTS, { recursive: true })
  return page.screenshot({ path: join(SCREENSHOTS, name), animations: 'disabled' })
}

/** Chrome logs every fetch failure, including a product call that answered 409/404 during the run. */
function unexpectedConsoleErrors(errors: readonly string[]): string[] {
  return errors.filter(message => !/^Failed to load resource: the server responded with a status of 409 \(Conflict\)/.test(message))
}

test('theme-persisted-no-flash', async ({ page, context }) => {
  const mode = theme()
  const errors: string[] = []
  page.on('pageerror', error => errors.push(error.message))
  page.on('console', message => { if (message.type() === 'error') errors.push(message.text()) })
  await seedTheme(page, mode)

  // Hold the bundle so the first paint happens without it: only theme-init.js may set the theme.
  const { promise: held, resolve: releaseBundle } = Promise.withResolvers<void>()
  await page.route('**/dashboard/assets/app.js', async (route) => {
    await held
    await route.continue()
  })
  await page.goto('/dashboard', { waitUntil: 'commit' })
  await expect(page.locator('html')).toHaveAttribute('data-theme', mode)
  await expect(page.locator('html')).toHaveAttribute('data-theme-pref', mode)
  await expect(page.locator('body')).toHaveCSS('background-color', BACKGROUND[mode])
  // The stored preference painted before the app module ran.
  await expect(page.locator('#app')).toBeEmpty()

  releaseBundle()
  await expect(page.getByRole('heading', { level: 1, name: 'Overview' })).toBeVisible()
  expect(await page.evaluate(key => localStorage.getItem(key), THEME_KEY)).toBe(mode)
  await page.unroute('**/dashboard/assets/app.js')
  await page.close()

  // A fresh document without the init script must paint the same theme from storage.
  const reopened = await context.newPage()
  reopened.on('pageerror', error => errors.push(error.message))
  reopened.on('console', message => { if (message.type() === 'error') errors.push(message.text()) })
  await reopened.goto('/dashboard')
  await expect(reopened.locator('html')).toHaveAttribute('data-theme', mode)
  await expect(reopened.locator('body')).toHaveCSS('background-color', BACKGROUND[mode])

  // The theme control stores the choice and repaints without a reload.
  const other = mode === 'dark' ? 'Light' : 'Dark'
  await reopened.getByRole('radio', { name: other, exact: true }).click()
  await expect(reopened.locator('html')).toHaveAttribute('data-theme', mode === 'dark' ? 'light' : 'dark')
  expect(await reopened.evaluate(key => localStorage.getItem(key), THEME_KEY)).toBe(mode === 'dark' ? 'light' : 'dark')
  await reopened.close()

  expect(unexpectedConsoleErrors(errors)).toEqual([])
})

test('overview-live-counts', async ({ page, request }) => {
  const mode = theme()
  await page.goto('/dashboard#/overview')
  const cluster = page.getByRole('group', { name: 'Runtime summary' })
  await expect(page.getByRole('heading', { level: 1, name: 'Overview' })).toBeVisible()
  const tile = (label: string): Locator => cluster.locator('.tile').filter({ has: page.getByText(label, { exact: true }) })
  const readout = (label: string): Locator => tile(label).locator('.readout')
  for (const label of ['Active', 'Completed', 'Failed', 'Queue'])
    await expect(readout(label)).toBeVisible()
  await expect(readout('Queue')).toHaveText(/^\d[\d,]* \/ \d[\d,]*$/)

  const completed = async () => Number((await readout('Completed').innerText()).replaceAll(',', ''))
  const start = await completed()
  expect(await chat(request, 'claude-sonnet-5')).toBeLessThan(400)
  // The live poll runs every 2 s; expect.poll retries without a reload.
  await expect.poll(completed, { message: 'Completed advances after one request' }).toBeGreaterThan(start)

  await page.getByRole('button', { name: 'Live' }).click()
  await expect(page.getByRole('button', { name: 'Paused' })).toBeVisible()
  const held = await completed()
  expect(await chat(request, 'claude-sonnet-5')).toBeLessThan(400)
  await page.waitForTimeout(2500)
  expect(await completed()).toBe(held)
  await expect(page.getByText('Live is paused', { exact: true })).toBeVisible()

  await shot(page, `overview-${mode}.png`)
  await page.getByRole('button', { name: 'Paused' }).click()
  await expect.poll(completed, { message: 'Completed resumes after Live is back on' }).toBeGreaterThan(held)
})

test('requests-filters-detail', async ({ page, request }) => {
  const mode = theme()
  await failUpstream(request, null)
  expect(await chat(request, 'claude-sonnet-5')).toBeLessThan(400)
  await failUpstream(request, 502)
  await chat(request, 'claude-sonnet-5')
  await failUpstream(request, null)
  expect(await chat(request, 'gpt-4.1')).toBeLessThan(400)

  const before = await snapshot(request)
  const all = [...before.active, ...before.recent]
  const failed = all.filter(row => row.state === 'failed')
  const matching = all.filter(row => matchesQuery(row, 'gpt-4.1'))
  expect(failed.length).toBeGreaterThan(0)
  expect(matching.length).toBeGreaterThan(0)
  expect(failed.length).toBeLessThan(all.length)

  await page.goto('/dashboard#/requests')
  await expect(page.getByRole('heading', { level: 1, name: 'Requests' })).toBeVisible()
  await expect(page.locator('#request-count')).toHaveText(/\d+ active \/ \d+ finished/)
  const rows = page.locator('[data-row]')
  await expect(rows).toHaveCount(all.length)
  await shot(page, `requests-${mode}.png`)

  await page.getByRole('radio', { name: /^Failed/ }).click()
  await expect(rows, 'failed filter shows only failed rows').toHaveCount(failed.length)
  await expect(page).toHaveURL(/state=failed/)
  for (const state of await rows.locator('.c-state').allInnerTexts())
    expect(state.trim()).toBe('failed')

  await page.getByRole('radio', { name: /^All/ }).click()
  const search = page.getByRole('searchbox', { name: 'Filter requests' })
  await search.fill('gpt-4.1')
  await expect(rows, 'query narrows rows').toHaveCount(matching.length)
  await expect(page).toHaveURL(/[?&]q=gpt-4\.1/)

  await search.fill('')
  await page.getByRole('radio', { name: /^Failed/ }).click()
  const target = rows.first()
  const requestId = (await target.getAttribute('data-id'))!
  await target.click()
  await expect(page.getByRole('heading', { name: 'Request detail' })).toBeVisible()
  await expect(page.locator('.callout'), 'error summary callout').toBeVisible()
  await expect(page.locator('.callout')).toContainText(/\S/)
  const detail = page.getByRole('complementary', { name: 'Request detail' })
  await expect(detail.getByText('Route', { exact: true })).toBeVisible()
  await expect(detail.getByText('Model', { exact: true })).toBeVisible()
  await expect(page).toHaveURL(new RegExp(`id=${requestId}`))

  // The deep link restores the selection after a reload.
  await page.reload()
  await expect(rows.first()).toHaveAttribute('data-id', requestId)
  await expect(rows.first()).toHaveAttribute('aria-selected', 'true')
  await page.locator('#request-detail-h').focus()
  await page.keyboard.press('Escape')
  await expect(page.locator('[data-row][aria-selected=true]')).toBeFocused()

  await page.getByRole('radio', { name: /^All/ }).click()
  await expect(rows).toHaveCount(all.length)
})

/**
 * The harness seeds `work` (default) and `personal` through `ghcp auth`; each theme device-adds its
 * own two accounts, switches the default between them and removes the non-default one, so neither
 * theme depends on state another theme left behind while the mocked device flow stays loopback-only.
 */
test('accounts-add-default-remove', async ({ page }) => {
  const mode = theme()
  const main = `main-${mode}`
  const doomed = `doomed-${mode}`
  const row = (name: string) => page.locator('tr').filter({ has: page.locator(`#target-${name}`) })
  const add = async (name: string) => {
    await page.locator('#account-name').fill(name)
    await expect(page.locator('#account-hostname')).toHaveValue(`${name}.localhost`)
    await page.getByRole('button', { name: 'Authenticate with GitHub' }).click()
    await expect(row(name), 'device auth completes').toBeVisible({ timeout: 30_000 })
  }

  await page.goto('/dashboard#/accounts')
  await expect(page.getByRole('heading', { level: 1, name: 'Accounts' })).toBeVisible()
  await expect(page.locator('#target-work')).toHaveText('work')
  await expect(page.getByText('default', { exact: true })).toHaveCount(1)
  const defaultRow = page.locator('tr').filter({ has: page.getByText('default', { exact: true }) })
  const previousDefault = (await defaultRow.locator('[id^=target-]').getAttribute('id'))!.replace('target-', '')

  await add(main)
  await add(doomed)
  await shot(page, `accounts-${mode}.png`)

  await row(main).getByRole('button', { name: 'Set default' }).click()
  await expect(page.locator('#accounts-status')).toContainText(`Default account is now ${main}.`)
  await expect(row(main).getByText('default', { exact: true }), 'default switches').toBeVisible()
  if (previousDefault !== main)
    await expect(row(previousDefault).getByText('default', { exact: true })).toHaveCount(0)
  await expect(page.getByText('default', { exact: true })).toHaveCount(1)

  await row(doomed).getByRole('button', { name: 'Remove' }).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog).toContainText(`Remove ${doomed}`)
  await dialog.getByRole('button', { name: 'Remove' }).click()
  await expect(page.locator('#target-' + doomed), 'non-default removed').toHaveCount(0, { timeout: 15_000 })
  await expect(page.locator('#accounts-status')).toContainText(`Removed ${doomed}.`)
})

test('models-target-picker', async ({ page }) => {
  const mode = theme()
  await page.goto('/dashboard#/models')
  await expect(page.getByRole('heading', { level: 1, name: 'Models' })).toBeVisible()
  const rows = page.locator('[data-row]')
  await expect.poll(async () => rows.count(), { message: 'catalog rows load' }).toBeGreaterThan(0)
  const target = page.locator('#model-target')
  await expect(target).toBeVisible()
  await expect(target.locator('option').filter({ hasText: /^work/ })).toHaveCount(1)
  const before = await rows.count()

  await target.selectOption('work')
  await expect(page, 'model picker per target').toHaveURL(/(?:[?&])target=work/)
  await expect(page.getByText('· target work')).toBeVisible()
  await expect.poll(async () => rows.count(), { message: 'work target rows load' }).toBe(before)
  await rows.first().click()
  await expect(rows.first()).toHaveAttribute('aria-selected', 'true')
  await expect(page.locator('#copy-models')).toBeEnabled()
  await shot(page, `models-${mode}.png`)
})

test('behavior-effect-counters', async ({ page, request }) => {
  const mode = theme()
  expect(await chat(request, 'claude-sonnet-5')).toBeLessThan(400)
  await page.goto('/dashboard#/behavior')
  await expect(page.getByRole('heading', { level: 1, name: 'Behavior' })).toBeVisible()
  const effect = page.locator('[data-effect="strategy.chat_completions"] .value')
  await expect(effect).toBeVisible()
  const count = async () => Number((await effect.innerText()).replace(/[^\d].*$/s, '').replaceAll(',', ''))
  const before = await count()
  expect(before, 'behavior counters increase').toBeGreaterThan(0)
  await shot(page, `behavior-${mode}.png`)

  expect(await chat(request, 'claude-sonnet-5')).toBeLessThan(400)
  await page.reload()
  await expect.poll(count, { message: 'behavior counters increase' }).toBeGreaterThan(before)
})

/**
 * The ui-e2e binary is published with the test-only M365 seam (`-p:GhcpE2eSeams=true`): the fake
 * broker lists two accounts, its `winrt` backend always fails silent acquisition so the chain serves
 * `msal`, and a fake catalog answers the gateway so registration never leaves loopback.
 */
test('accounts-m365-panel', async ({ page }) => {
  const mode = theme()
  let probes = 0
  let states = 0
  page.on('request', (request) => {
    const url = new URL(request.url())
    if (request.method() === 'POST' && url.pathname === '/dashboard/api/m365/probe')
      probes += 1
    if (request.method() === 'GET' && url.pathname === '/dashboard/api/m365')
      states += 1
  })

  // A fresh document: the once-per-page probe and the first-visit state must start from scratch.
  // A hash-only `goto` would stay in the previous case's SPA document and a separate `reload()`
  // would probe twice, so the distinct query forces exactly one full load.
  await page.goto('/dashboard?case=m365#/accounts')
  await expect(page.getByRole('heading', { level: 2, name: 'M365 Copilot target' })).toBeVisible()
  await expect(page.locator('#m365-status')).toHaveText('Not added.')
  await expect(page.locator('#m365-register'), 'm365 register offered').toBeVisible({ timeout: 20_000 })
  expect(probes, 'm365 auto-probe once').toBe(1)

  // Live polls the accounts scope; neither the panel state nor the broker probe is a poller scope.
  // The state GET is refreshed with each accounts reload (reference parity), the probe never is.
  await page.waitForTimeout(2500)
  expect(probes, 'm365 no probe on Live poll').toBe(1)
  expect(states, 'm365 state re-read with accounts').toBeGreaterThanOrEqual(2)

  await page.locator('#m365-custom-endpoint').fill('https://example.test/api/v1/llmapi')
  await page.locator('#m365-custom-endpoint-save').click()
  await expect(page.locator('#m365-endpoint-status'), 'm365 custom endpoint rejected').toContainText('Invalid M365 endpoint payload')

  await page.locator('#m365-sign-in-upn').fill('signed-in@contoso.com')
  await page.locator('#m365-sign-in').click()
  await expect(page.locator('#m365-readiness'), 'm365 sign-in completes').toContainText('Signed in as signed-in@contoso.com', { timeout: 20_000 })
  expect(probes, 'm365 sign-in re-probes the broker').toBe(2)
  await page.waitForTimeout(2500)
  expect(probes, 'm365 no probe after sign-in tick').toBe(2)

  await page.locator('#m365-register').click()
  await expect(page.locator('#m365-active'), 'm365 target registered').toBeVisible({ timeout: 20_000 })
  await expect(page.locator('#m365-backend'), 'm365 backend shown without reload').toContainText('msal')
  await expect(page.locator('#m365-install')).toContainText('installed')
  await expect(page.locator('#target-m365')).toHaveText('m365')

  await page.locator('#m365-endpoint').selectOption('https://df.loki.delve.office.com/api/v1/llmapi')
  await page.locator('#m365-endpoint-save').click()
  await expect(page.locator('#m365-endpoint-status')).toContainText('Saved upstream endpoint: https://df.loki.delve.office.com/api/v1/llmapi')
  await shot(page, `accounts-m365-${mode}.png`)

  await page.getByRole('button', { name: 'Remove M365 target' }).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog).toContainText('Remove m365')
  await dialog.getByRole('button', { name: 'Remove' }).click()
  await expect(page.locator('#target-m365'), 'm365 target removed').toHaveCount(0, { timeout: 15_000 })
  await expect(page.locator('#m365-status')).toHaveText('Not added.')
})
