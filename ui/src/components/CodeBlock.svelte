<script lang='ts'>
  import type { StatusLine } from './StatusText.svelte'
  import { copyText } from '../lib/clipboard.ts'
  import Icon from './Icon.svelte'
  import StatusText from './StatusText.svelte'

  interface Props {
    text: string
    label: string
    id?: string
    tall?: boolean
  }

  const { text, label, id, tall = false }: Props = $props()
  let status = $state<StatusLine>({ text: '', tone: '' })
  let copied = $state(false)
  let timer: number | undefined

  async function copy() {
    // Clear the live region so repeated copies announce their result.
    status.text = ''
    try {
      await copyText(text)
      status = { text: 'Copied', tone: 'ok' }
      copied = true
      clearTimeout(timer)
      timer = window.setTimeout(() => copied = false, 1500)
    }
    catch {
      status = { text: 'Copy failed', tone: 'error' }
    }
  }

  $effect(() => () => clearTimeout(timer))
</script>

<div class='code'>
  <!-- svelte-ignore a11y_no_noninteractive_tabindex (scrollable code must be keyboard-reachable) -->
  <pre {id} class={{ tall }} tabindex='0' aria-label={label}>{text}</pre>
  <button type='button' class='btn ghost icon-btn code-copy' aria-label='Copy {label}' onclick={copy}><Icon name={copied ? 'check' : 'copy'} /></button>
  <StatusText line={status} />
</div>
