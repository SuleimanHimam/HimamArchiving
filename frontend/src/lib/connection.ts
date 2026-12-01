/* Whether the server is reachable, as the last API call saw it.

   Set by the axios interceptor (lib/api.ts): no response at all, or a gateway answering for a
   server that is down (502/503/504), marks the connection lost; any answer from the server itself
   marks it back. The banner in AppLayout reads it, so a dropped server is announced where the user
   is, instead of the page quietly rendering without its data. */

type Listener = () => void

let lost = false
const listeners = new Set<Listener>()

export const connection = {
  isLost: () => lost,
  subscribe(listener: Listener) {
    listeners.add(listener)
    return () => { listeners.delete(listener) }
  },
  set(next: boolean) {
    if (lost === next) return
    lost = next
    listeners.forEach((l) => l())
  },
}

/** Statuses a gateway (IIS/ARR, nginx, the WAF) returns when the application behind it is down. */
export const GATEWAY_DOWN = new Set([502, 503, 504])
