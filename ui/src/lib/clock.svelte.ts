// Shared clock runs only while a consumer needs it and the tab is visible.
export const clock = $state({ now: Date.now() })

let demand = 0
let timer: number | undefined

function sync() {
  if (demand && !document.hidden) {
    if (timer === undefined) {
      clock.now = Date.now()
      timer = window.setInterval(() => clock.now = Date.now(), 1000)
    }
  }
  else if (timer !== undefined) {
    window.clearInterval(timer)
    timer = undefined
  }
}

/** Retain the shared clock until the returned Svelte effect cleanup runs. */
export function useClock(): () => void {
  if (++demand === 1)
    document.addEventListener('visibilitychange', sync)
  sync()
  return () => {
    if (--demand === 0)
      document.removeEventListener('visibilitychange', sync)
    sync()
  }
}
