import { tick } from 'svelte'
import { announce, app } from './store.svelte.ts'

export const VIEWS = ['overview', 'requests', 'accounts', 'models', 'behavior'] as const
export type View = typeof VIEWS[number]

export const VIEW_LABEL: Record<View, string> = {
  overview: 'Overview',
  requests: 'Requests',
  accounts: 'Accounts',
  models: 'Models',
  behavior: 'Behavior',
}
export type Params = Record<string, string>

type ParamPatch = Record<string, string | undefined>

const REQUEST_STATE_RE = /^(?:active|completed|failed|aborted|errors)$/
const MODEL_GROUP_RE = /^(?:0|1)$/
const MODEL_SORT_RE = /^(?:asc|desc)$/
const HASH_PREFIX_RE = /^#\/?/

/** Accepted params per view; anything else (including `state=all`) is dropped from the URL. */
const PARAM_RULES: Record<View, Record<string, (value: string) => boolean>> = {
  overview: { section: value => value === 'quota' },
  requests: { id: value => value.length > 0, state: value => REQUEST_STATE_RE.test(value), q: value => value.length > 0 },
  accounts: {},
  models: {
    target: value => value.length > 0,
    q: value => value.length > 0,
    group: value => MODEL_GROUP_RE.test(value),
    sort: value => MODEL_SORT_RE.test(value),
  },
  behavior: {},
}

const isView = (value: string): value is View => (VIEWS as readonly string[]).includes(value)

function cleanParams(view: View, params: ParamPatch): Params {
  const rules = PARAM_RULES[view]
  const clean: Params = {}
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && Object.hasOwn(rules, key) && rules[key]!(value))
      clean[key] = value
  }
  return clean
}

export function buildHash(view: View, params: ParamPatch = {}): string {
  const query = new URLSearchParams(cleanParams(view, params)).toString()
  return `#/${view}${query ? `?${query}` : ''}`
}

/** An empty hash is Overview; an unknown view is represented by `null`. */
export function parseHash(hash: string): { view: View | null, params: Params } {
  const [path = '', query = ''] = hash.replace(HASH_PREFIX_RE, '').split('?')
  const view = path || 'overview'
  if (!isView(view))
    return { view: null, params: {} }
  return { view, params: cleanParams(view, Object.fromEntries(new URLSearchParams(query))) }
}

export const router = $state<{ view: View, params: Params }>({ view: 'overview', params: {} })

function readLocation(): void {
  const { view, params } = parseHash(location.hash)
  if (!view)
    history.replaceState(null, '', '#/overview')
  router.view = view ?? 'overview'
  router.params = params
}

/** Pushes a history entry; the `hashchange` listener updates the router. */
export function navigate(view: View, params?: ParamPatch): void {
  location.hash = buildHash(view, params)
}

/** Merges params without a history entry. `undefined` removes a param. */
export function replaceParams(patch: ParamPatch): void {
  const params = cleanParams(router.view, { ...router.params, ...patch })
  history.replaceState(null, '', buildHash(router.view, params))
  router.params = params
}

export async function focusHeading(id: string): Promise<void> {
  await tick()
  document.getElementById(id)?.focus({ preventScroll: id === 'view-h1' })
}

/** Section links jump once, then drop the param so the same link can jump again. */
async function focusSection(section: string): Promise<void> {
  await focusHeading(`${section}-h`)
  if (router.params.section === section)
    replaceParams({ section: undefined })
}

/** A link to the current hash fires no hashchange, so focus its heading directly. */
export function revisit(hash: string): boolean {
  if (hash !== location.hash)
    return false
  const section = parseHash(hash).params.section
  void (section ? focusSection(section) : focusHeading('view-h1'))
  return true
}

function setTitle(view: View): void {
  document.title = `${VIEW_LABEL[view]} · ghcp`
}

/** Initial parsing sets the title without moving focus or triggering a reload. */
export function startRouter(onViewEnter: (view: View) => void): () => void {
  readLocation()
  setTitle(router.view)
  const onHashChange = () => {
    const previous = router.view
    readLocation()
    const section = router.params.section
    if (router.view !== previous) {
      app.ui.issuesOpen = false
      setTitle(router.view)
      document.documentElement.scrollTop = 0
      announce(VIEW_LABEL[router.view])
      void (section ? focusSection(section) : focusHeading('view-h1'))
      onViewEnter(router.view)
    }
    else if (section) {
      void focusSection(section)
    }
  }
  addEventListener('hashchange', onHashChange)
  return () => removeEventListener('hashchange', onHashChange)
}
