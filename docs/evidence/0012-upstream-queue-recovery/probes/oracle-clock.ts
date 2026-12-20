export const start = Date.parse('2026-12-19T00:00:00Z')

// The marker runs after the currently queued microtasks, including promise chains
// that enqueue more microtasks as they settle. It is not a wall-clock wait.
export function quiesce() {
  const { promise, resolve } = Promise.withResolvers<void>()
  setImmediate(resolve)
  return promise
}

export function clock() {
  let elapsed = 0
  let nextTimer = 0
  let nextUuid = 0
  let random = 0.5
  const timers = new Map<number, { at: number, run: () => void }>()
  return {
    now: () => elapsed,
    wallNow: () => start + elapsed,
    random: () => random,
    useRandom: (value: number) => { random = value },
    uuid: () => `00000000-0000-4000-8000-${String(++nextUuid).padStart(12, '0')}` as const,
    setTimeout: ((fn: (...args: unknown[]) => void, ms = 0, ...args: unknown[]) => {
      const id = ++nextTimer
      timers.set(id, { at: elapsed + Math.max(0, ms), run: () => fn(...args) })
      return id
    }) as unknown as typeof globalThis.setTimeout,
    clearTimeout: ((id: number) => { timers.delete(id) }) as unknown as typeof globalThis.clearTimeout,
    reset() { timers.clear(); elapsed = 0; nextUuid = 0 },
    async advance(ms: number) {
      const end = elapsed + ms
      while (true) {
        const next = [...timers].filter(([, timer]) => timer.at <= end)
          .sort(([a, x], [b, y]) => x.at - y.at || a - b)[0]
        if (!next) break
        const [id, timer] = next
        timers.delete(id)
        elapsed = timer.at
        timer.run()
        await quiesce()
      }
      elapsed = end
      await quiesce()
    },
  }
}
