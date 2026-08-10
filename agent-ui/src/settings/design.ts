export type DesignId = 'current' | 'fluent' | 'material' | 'carbon' | 'flat'

export type DesignMeta = {
  id: DesignId
  label: string
  description: string
  /** Marked when the design language is a recognized enterprise standard. */
  enterprise?: boolean
}

export const DESIGNS: DesignMeta[] = [
  { id: 'current', label: 'Current', description: 'Soft elevated surfaces · rounded' },
  { id: 'fluent', label: 'Fluent', description: 'Microsoft design language', enterprise: true },
  { id: 'material', label: 'Material', description: 'Google design language', enterprise: true },
  { id: 'carbon', label: 'Carbon', description: 'IBM design language · sharp corners', enterprise: true },
  { id: 'flat', label: 'Flat', description: 'Minimal · borders, no shadows' },
]

export const DEFAULT_DESIGN: DesignId = 'current'
export const DESIGN_STORAGE_KEY = 'durable-agent.design'

export function isDesignId(value: unknown): value is DesignId {
  return typeof value === 'string' && DESIGNS.some((design) => design.id === value)
}

export function readDesign(): DesignId {
  if (typeof window === 'undefined') {
    return DEFAULT_DESIGN
  }
  const stored = window.localStorage.getItem(DESIGN_STORAGE_KEY)
  return isDesignId(stored) ? stored : DEFAULT_DESIGN
}

export function applyDesign(id: DesignId): void {
  if (typeof document === 'undefined') {
    return
  }
  const meta = DESIGNS.find((design) => design.id === id) ?? DESIGNS[0]
  document.documentElement.setAttribute('data-design', meta.id)
  window.localStorage.setItem(DESIGN_STORAGE_KEY, meta.id)
}

/** Apply the persisted design language at startup so the choice survives reloads. */
export function initDesign(): void {
  applyDesign(readDesign())
}
