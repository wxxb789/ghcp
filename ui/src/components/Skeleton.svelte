<script lang='ts'>
  const { lines = 1, readout = false }: { lines?: number, readout?: boolean } = $props()
  const widths = ['w80', 'w60', 'w40']
</script>

{#if readout}
  <span class='skel skel-readout' aria-hidden='true'></span>
{:else}
  {#each { length: lines }, index (index)}<span class='skel {widths[index % 3]}' aria-hidden='true'></span>{/each}
{/if}
