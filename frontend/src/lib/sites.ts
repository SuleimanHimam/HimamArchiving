import { api } from './api'
import type { SiteDto } from './hr'

/* Crossings / work sites and the locations inside them (CORE, api/core/sites; Sites.* permissions). */

export type { SiteDto }

export const SITE_LOCATION_KINDS = ['Office', 'Gate', 'Parking', 'Warehouse', 'Other'] as const
export type SiteLocationKind = (typeof SITE_LOCATION_KINDS)[number]

export interface SiteLocationDto {
  id: number; siteId: number; name: string; nameEn: string | null; code: string; kind: SiteLocationKind
  isActive: boolean; rowVersion: string
}

interface SaveNamed { name: string; nameEn: string | null; code: string; isActive: boolean; rowVersion?: string }
export interface SaveSite extends SaveNamed { latitude: number | null; longitude: number | null; punchRadiusMeters: number | null }
export interface SaveSiteLocation extends SaveNamed { kind: SiteLocationKind }

const d = <T,>(p: Promise<{ data: T }>) => p.then((r) => r.data)

export const sitesApi = {
  list: () => d(api.get<SiteDto[]>('/core/sites')),
  save: (id: number | null, b: SaveSite) =>
    d(id ? api.put<SiteDto>(`/core/sites/${id}`, b) : api.post<SiteDto>('/core/sites', b)),
  remove: (id: number) => api.delete(`/core/sites/${id}`),
  locations: (siteId: number) => d(api.get<SiteLocationDto[]>(`/core/sites/${siteId}/locations`)),
  saveLocation: (siteId: number, id: number | null, b: SaveSiteLocation) =>
    d(id ? api.put<SiteLocationDto>(`/core/sites/locations/${id}`, b) : api.post<SiteLocationDto>(`/core/sites/${siteId}/locations`, b)),
  removeLocation: (id: number) => api.delete(`/core/sites/locations/${id}`),
}
