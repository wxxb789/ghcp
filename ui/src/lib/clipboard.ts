/** Copy through the Clipboard API, or native textarea selection when it is unavailable or denied. */
export async function copyText(text: string): Promise<void> {
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text)
      return
    }
  }
  catch {
    // Try the selection path when the browser denies Clipboard API access.
  }

  const previous = document.activeElement
  const textarea = document.createElement('textarea')
  textarea.value = text
  textarea.readOnly = true
  textarea.className = 'clipboard-selection'
  document.body.append(textarea)
  textarea.select()
  try {
    if (!document.execCommand('copy'))
      throw new Error('Copy failed')
  }
  finally {
    textarea.remove()
    if (previous instanceof HTMLElement)
      previous.focus({ preventScroll: true })
  }
}
