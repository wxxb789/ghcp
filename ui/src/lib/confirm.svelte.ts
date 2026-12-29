type ConfirmRequest = {
  title: string
  body: string
  confirmLabel: string
  resolve: (confirmed: boolean) => void
  invoker: HTMLElement | null
}

export const confirmState = $state<{ request: ConfirmRequest | null }>({ request: null })

export function confirm(options: Pick<ConfirmRequest, 'title' | 'body' | 'confirmLabel'>): Promise<boolean> {
  confirmState.request?.resolve(false)
  const { promise, resolve } = Promise.withResolvers<boolean>()
  const active = document.activeElement
  confirmState.request = { ...options, resolve, invoker: active instanceof HTMLElement ? active : null }
  return promise
}
