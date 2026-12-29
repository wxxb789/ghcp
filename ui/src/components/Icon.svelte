<script lang='ts' module>
  export type IconName = 'mark' | 'overview' | 'requests' | 'accounts' | 'models' | 'behavior' | 'refresh' | 'copy' | 'check' | 'x' | 'triangle' | 'menu' | 'keyboard'
</script>

<script lang='ts'>
  const { name, class: className }: { name: IconName, class?: string } = $props()
</script>

<svg class={['icon', className]} aria-hidden='true'><use href='#i-{name}' /></svg>
