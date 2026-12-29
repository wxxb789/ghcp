<script lang='ts' module>
  export interface StatusLine { text: string, tone: 'ok' | 'error' | 'busy' | '' }
</script>

<script lang='ts'>
  const { id, line }: { id?: string, line: StatusLine } = $props()
</script>

<p {id} class={['status-line', line.tone && `is-${line.tone}`]} role='status'>{line.text}</p>
