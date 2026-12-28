import { fireEvent, render, screen } from '@testing-library/svelte'
import userEvent from '@testing-library/user-event'
import { createRawSnippet, tick } from 'svelte'
import { afterEach, expect, it, vi } from 'vitest'
import { app, clearFault, raiseFault } from '../lib/store.svelte.ts'
import CodeBlock from './CodeBlock.svelte'
import EmptyState from './EmptyState.svelte'
import FaultStrip from './FaultStrip.svelte'
import Kv from './Kv.svelte'
import Meter from './Meter.svelte'
import Panel from './Panel.svelte'
import Segmented from './Segmented.svelte'
import Sparkline from './Sparkline.svelte'
import Tag from './Tag.svelte'
import ViewHeader from './ViewHeader.svelte'

afterEach(() => {
  clearFault('overview')
  app.loadedAt.overview = null
})

it('shows readable status text and distinguishes warning, unknown and not applicable tones', async () => {
  const { rerender } = render(Tag, { value: 'stale', domain: 'health' })
  expect(screen.getByText('stale')).toHaveClass('tone-warn')

  await rerender({ value: 'new_status' })
  expect(screen.getByText('new status').querySelector('.lamp')).toHaveClass('lamp-hollow')

  await rerender({ value: 'not_applicable' })
  expect(screen.getByText('not applicable').querySelector('.lamp')).toBeNull()
})

it('names the quota meter and clamps its displayed and announced value', () => {
  render(Meter, { value: 123, label: 'Premium quota remaining' })
  const meter = screen.getByRole('meter', { name: 'Premium quota remaining' })
  expect(meter).toHaveAttribute('aria-valuemin', '0')
  expect(meter).toHaveAttribute('aria-valuemax', '100')
  expect(meter).toHaveAttribute('aria-valuenow', '100')
  expect(meter.querySelector('rect')).toHaveAttribute('width', '100')
})

it('provides focus targets for the view title and an identified panel', () => {
  render(ViewHeader, { title: 'Overview' })
  const children = createRawSnippet(() => ({ render: () => '<p>Quota details</p>' }))
  render(Panel, { title: 'Quota', id: 'quota', children })

  const title = screen.getByRole('heading', { level: 1, name: 'Overview' })
  expect(title).toHaveAttribute('id', 'view-h1')
  title.focus()
  expect(title).toHaveFocus()

  const region = screen.getByRole('region', { name: 'Quota' })
  expect(region).toContainElement(screen.getByText('Quota details'))
  const heading = screen.getByRole('heading', { level: 2, name: 'Quota' })
  expect(heading).toHaveAttribute('id', 'quota-h')
  heading.focus()
  expect(heading).toHaveFocus()
})

it('shows a retry and the last data timestamp only while a refresh fault exists', async () => {
  render(FaultStrip, { scope: 'overview' })
  expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument()

  app.loadedAt.overview = new Date(2026, 10, 5, 3, 50, 30)
  raiseFault('overview', new Error('Disconnected.'))
  await tick()
  expect(screen.getByRole('button', { name: 'Retry' })).toBeEnabled()
  expect(screen.getByText(/Couldn't load Overview/)).toHaveTextContent("Couldn't load Overview: Disconnected. · showing data from 03:50:30")

  clearFault('overview')
  await tick()
  expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument()
})

it('distinguishes an empty state and missing value from a reported zero', async () => {
  render(EmptyState, { title: 'Quota not available', hint: 'Retry after signing in.' })
  expect(screen.getByText('Quota not available')).toBeVisible()
  expect(screen.getByText('Retry after signing in.')).toBeVisible()

  const { rerender } = render(Kv, { label: 'Pending', value: null })
  expect(screen.getByText('none')).toBeInTheDocument()
  expect(screen.getByText('—')).toHaveAttribute('aria-hidden', 'true')
  await rerender({ value: 0 })
  expect(screen.queryByText('none')).not.toBeInTheDocument()
  expect(screen.getByText('0')).toBeVisible()
})

it('copies a labelled code block, reports the result, and hides the decorative sprite', async () => {
  userEvent.setup()
  const text = '<b>literal text</b>'
  render(CodeBlock, { text, label: 'request payload' })
  expect(screen.getByLabelText('request payload')).toHaveTextContent(text)
  const copy = screen.getByRole('button', { name: 'Copy request payload' })
  expect(copy.querySelector('svg')).toHaveAttribute('aria-hidden', 'true')
  expect(copy.querySelector('use')).toHaveAttribute('href', '#i-copy')

  await fireEvent.click(copy)
  expect(await navigator.clipboard.readText()).toBe(text)
  expect(screen.getByRole('status')).toHaveTextContent('Copied')
  expect(copy.querySelector('use')).toHaveAttribute('href', '#i-check')
})

it('wraps arrow navigation in a segmented control and updates roving focus', async () => {
  const onchange = vi.fn<(value: 'system' | 'dark') => void>()
  const { rerender } = render(Segmented<'system' | 'dark'>, {
    label: 'Theme', options: [{ value: 'system', label: 'System' }, { value: 'dark', label: 'Dark', count: 3 }], value: 'system', onchange,
  })
  const system = screen.getByRole('radio', { name: 'System', checked: true })
  const dark = screen.getByRole('radio', { name: 'Dark 3', checked: false })
  system.focus()
  await fireEvent.keyDown(system, { key: 'ArrowLeft' })
  expect(onchange).toHaveBeenCalledExactlyOnceWith('dark')
  expect(dark).toHaveFocus()

  await rerender({ value: 'dark' })
  expect(dark).toBeChecked()
  expect(dark).toHaveAttribute('tabindex', '0')
  expect(system).toHaveAttribute('tabindex', '-1')
})

it('describes the primary trend across gaps instead of the secondary series', () => {
  render(Sparkline, { runs: [[[0, 2], [36, 5]], [[180, 3]]], second: [[[0, 20]]], label: 'Active', minutes: 2, id: 'active-trend' })
  expect(screen.getByText('Active, last 2 min: low 2, high 5, now 3.')).toHaveAttribute('id', 'active-trend')
})
