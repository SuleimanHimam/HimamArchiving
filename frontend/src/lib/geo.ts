/* The device's own position, for punching in at a site and for setting a site's coordinates where one stands. */

export interface Fix { latitude: number; longitude: number; accuracy: number }

/** Why no position came back: each has its own message (i18n `geo.<reason>`). */
export type FixFailure = 'insecure' | 'unsupported' | 'denied' | 'unavailable' | 'timeout'

export class FixError extends Error {
  readonly reason: FixFailure
  constructor(reason: FixFailure) { super(reason); this.reason = reason }
}

/** Browsers give a position only to a secure page (https, or localhost while developing). */
export function locationBlocked(): FixFailure | null {
  if (typeof window === 'undefined') return 'unsupported'
  if (!window.isSecureContext) return 'insecure'
  if (!('geolocation' in navigator)) return 'unsupported'
  return null
}

/** GeolocationPositionError codes: 1 denied, 2 unavailable, 3 timeout. */
export function failureOf(code: number): FixFailure {
  return code === 1 ? 'denied' : code === 3 ? 'timeout' : 'unavailable'
}

/** A fresh, high-accuracy fix: a cached one could be from somewhere else. */
export function currentFix(timeoutMs = 20_000): Promise<Fix> {
  const blocked = locationBlocked()
  if (blocked) return Promise.reject(new FixError(blocked))
  return new Promise((resolve, reject) => navigator.geolocation.getCurrentPosition(
    (p) => resolve({ latitude: p.coords.latitude, longitude: p.coords.longitude, accuracy: p.coords.accuracy }),
    (e) => reject(new FixError(failureOf(e.code))),
    { enableHighAccuracy: true, timeout: timeoutMs, maximumAge: 0 },
  ))
}
