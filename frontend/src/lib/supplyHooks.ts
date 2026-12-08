import { useQuery } from '@tanstack/react-query'
import { supply } from './supply'

/* Cached supply look-ups shared by the screens. */

export function useWarehouses() {
  return useQuery({ queryKey: ['supply', 'warehouses'], queryFn: supply.warehouses, staleTime: 60_000 }).data ?? []
}

export function useItems(activeOnly = true) {
  return useQuery({ queryKey: ['supply', 'items', activeOnly], queryFn: () => supply.items(activeOnly), staleTime: 60_000 }).data ?? []
}

/** Employees custody may be given to: everyone for whoever keeps a warehouse (the HR list is the caller's own unit). */
export function useSupplyEmployees(enabled = true) {
  return useQuery({ queryKey: ['supply', 'employees'], queryFn: supply.employees, staleTime: 60_000, enabled }).data ?? []
}
