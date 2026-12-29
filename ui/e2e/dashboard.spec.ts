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

/** Chrome logs every fetch failure, including the product's expected 409 "account management unavailable". */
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
