<script lang='ts'>
  import type { BehaviorResponse } from '@contract'
  import FaultStrip from '../components/FaultStrip.svelte'
  import Meter from '../components/Meter.svelte'
  import Panel from '../components/Panel.svelte'
  import Skeleton from '../components/Skeleton.svelte'
  import Tag from '../components/Tag.svelte'
  import ViewHeader from '../components/ViewHeader.svelte'
  import { formatNumber } from '../lib/format.ts'
  import { app, faults } from '../lib/store.svelte.ts'
  import type { KvRow } from './behavior/rows.ts'
  import { parameterRows, routingRows } from './behavior/rows.ts'

  // Structured kv values; `Raw JSON` restores the legacy compactJson strings.
  const data = $derived<BehaviorResponse | null>(app.data.behavior)
  const raw = app.ui.behaviorRaw
  const stale = $derived(!!faults.behavior && !!app.loadedAt.behavior)

  const effects = $derived((data?.effects ?? []).toSorted((left, right) =>
    (right.count ?? 0) - (left.count ?? 0) || left.category.localeCompare(right.category) || left.label.localeCompare(right.label)))
  const active = $derived(effects.filter(effect => (effect.count ?? 0) > 0).length)
  const maxCount = $derived(effects[0]?.count ?? 0)
  const shown = $derived(app.ui.hideZeroEffects ? effects.filter(effect => (effect.count ?? 0) > 0) : effects)

  /** `+N` since the first behavior load after page open or restart; empty when 0. */
  function sinceOpen(id: string, count: number | undefined): string {
    const delta = (count ?? 0) - (app.effectsBaseline.counts[id] ?? count ?? 0)
    return delta > 0 ? `+${formatNumber(delta)}` : ''
  }

  /** Rows grouped by their block subhead, preserving the reference order (ungrouped rows first). */
  function groupRows(rows: KvRow[]): Array<{ group: string, rows: KvRow[] }> {
    const groups: Array<{ group: string, rows: KvRow[] }> = []
    for (const row of rows) {
      const group = row.group ?? ''
      const last = groups.at(-1)
      if (last?.group === group)
        last.rows.push(row)
      else
        groups.push({ group, rows: [row] })
    }
    return groups
  }
</script>

{#snippet staleTag()}
  {#if stale}<Tag value='stale' tone='warn' />{/if}
{/snippet}

{#snippet kvPanel(title: string, key: 'routing' | 'params', rows: (source: BehaviorResponse, raw: boolean) => KvRow[])}
  <Panel {title} meta={staleTag}>
    {#snippet actions()}
      <button type='button' class='btn ghost sm raw-toggle' aria-pressed={raw[key]} aria-label='Raw JSON for {title}' onclick={() => raw[key] = !raw[key]}>Raw JSON</button>
    {/snippet}
    {#if data}
      <!-- One <dl> per block; a group subhead replaces the label prefix its rows repeated. -->
      {#each groupRows(rows(data, raw[key])) as block (block.group)}
        {#if block.group}<h3 class='placard kv-subhead'>{block.group}</h3>{/if}
        <dl class='kv'>
          {#each block.rows as row (row.label)}
            <div class='kv-row'>
              <dt>{#if row.srPrefix}<span class='sr-only'>{row.srPrefix}</span><span class='short'>{row.label}</span>{:else}{row.label}{/if}{#if row.srSuffix}<span class='sr-only'>{row.srSuffix}</span>{/if}</dt>
              <dd class={{ mono: row.mono && !row.muted && row.value.length > 0 }}>
                {#if !row.value.length}
                  <span class='muted'>none</span>
                {:else if typeof row.value === 'string'}
                  <span class={{ muted: row.muted }}>{row.value}</span>
                {:else if row.chain}
                  <span class='chain'>{#each row.value as strategy, index (index)}{#if index}<span class='then' aria-hidden='true'>→</span> <span class='sr-only'>then</span>{/if} <Tag value={strategy} kind='mono' />{/each}</span>
                {:else}
                  {#each row.value as line, index (index)}<span class={['line', row.muted && 'muted']}>{line}</span>{/each}
                  {#if row.list}<span class={['line', row.muted && 'muted']}><span class='muted'>{row.list.key}</span> {#if row.list.items.length}<span class='mono'>{row.list.items.join(', ')}</span>{:else}<span class='muted'>none</span>{/if}</span>{/if}
                {/if}
              </dd>
            </div>
          {/each}
        </dl>
      {/each}
    {:else}
      <div aria-busy='true'><span class='sr-only'>Loading Behavior…</span><Skeleton lines={6} /></div>
    {/if}
  </Panel>
{/snippet}

<ViewHeader title='Behavior'>
  {#snippet meta()}Current process configuration{/snippet}
</ViewHeader>
<FaultStrip scope='behavior' />

<div class='behavior-grid'>
  {@render kvPanel('Model routing', 'routing', routingRows)}
  {@render kvPanel('Parameters and context', 'params', parameterRows)}
</div>

<Panel title='Effects since startup' id='effects' flush>
  {#snippet meta()}
    {@render staleTag()}
    {#if data}<span>{formatNumber(active)} of {formatNumber(effects.length)} active</span>{/if}
  {/snippet}
  {#snippet actions()}
    <label class='check'><input type='checkbox' checked={app.ui.hideZeroEffects} onchange={event => app.ui.hideZeroEffects = event.currentTarget.checked} /> Hide zero</label>
  {/snippet}
  <div class='table-scroll' aria-busy={data ? undefined : 'true'}>
    {#if !data}<span class='sr-only'>Loading Behavior…</span>{/if}
    <table class='table effects'>
      <thead><tr><th scope='col' class='c-category'>Category</th><th scope='col' class='c-effect'>Effect</th><th scope='col' class='num c-count'>Count</th><th scope='col' class='num c-since'>Since open</th></tr></thead>
      <tbody>
        {#if data}
          {#each shown as effect (effect.id)}
            {@const count = effect.count ?? 0}
            {@const delta = sinceOpen(effect.id, effect.count)}
            <tr data-effect={effect.id} class={{ zero: !count }}>
              <td class='category'>{effect.category}</td>
              <td>{effect.label}<span class='sub mono'><span class='category-inline'>{`${effect.category} · `}</span>{effect.id}</span></td>
              <td class='num'>
                <span class='count'>
                  {#if count}<Meter value={count / (maxCount || 1) * 100} label='{effect.label} relative to the highest count' class='meter-64' />{/if}
                  <span class='value'>{formatNumber(count)}{#if delta}<span class='since-inline'> ({delta})</span>{/if}</span>
                </span>
              </td>
              <td class='num since'>{delta}</td>
            </tr>
          {/each}
        {:else}
          {#each { length: 8 }, index (index)}
            <tr><td colspan='4'><Skeleton /></td></tr>
          {/each}
        {/if}
      </tbody>
    </table>
  </div>
</Panel>

<style>
  .behavior-grid {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: var(--s-4);
  }
  .chain {
    display: inline-flex;
    flex-wrap: wrap;
    align-items: center;
    gap: var(--s-1);
  }
  .then {
    color: var(--text-3);
  }
  .btn.raw-toggle[aria-pressed='true'] {
    background: var(--bg-2);
    border-color: var(--line-control);
    color: var(--text-1);
  }
  .kv-subhead {
    margin-top: var(--s-2);
    padding-top: var(--s-2);
    border-top: 1px solid var(--line);
  }
  .short::first-letter {
    text-transform: uppercase;
  }
  /* Fixed columns so a capped Effect column keeps Count near its label. */
  .effects .c-category { width: 180px; }
  .effects .c-effect { width: 524px; }
  .effects .c-count { width: 200px; }
  .effects .c-since { width: 96px; }
  .effects .count {
    display: inline-flex;
    align-items: center;
    justify-content: flex-end;
    gap: var(--s-2);
    font-variant-numeric: tabular-nums;
  }
  .effects .zero {
    color: var(--text-3);
  }
  .category-inline,
  .since-inline {
    display: none;
  }
  .category-inline {
    font-family: var(--font-sans);
  }
  .since {
    color: var(--text-2);
  }
  @media (max-width: 1100px) {
    .behavior-grid {
      grid-template-columns: minmax(0, 1fr);
    }
  }
  /* Two-line cards: label and count, then muted `Category · id` (no per-cell labels). */
  @media (max-width: 560px) {
    .table.effects tbody tr {
      grid-template-columns: minmax(0, 1fr) auto;
      column-gap: var(--s-3);
    }
    .table.effects td.num {
      text-align: right;
    }
    .effects :global(.meter),
    .effects .category,
    .effects .since {
      display: none;
    }
    .category-inline,
    .since-inline {
      display: inline;
    }
  }
</style>
