<script lang='ts'>
  import type { ToneKind } from '../lib/tone.ts'

  const { tone }: { tone: ToneKind | null } = $props()
</script>

{#if tone && tone !== 'none'}<span class='lamp lamp-{tone}'></span>{/if}
