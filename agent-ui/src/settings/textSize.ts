export type TextSizeId = 'small' | 'medium' | 'large'

export type TextSizeMeta = {
  id: TextSizeId
  label: string
  description: string
  /** Root font-size applied to <html>; the rem-based UI scales proportionally. */
  rootPx: number
}

export const TEXT_SIZES: TextSizeMeta[] = [
  { id: 'small', label: 'Small', description: 'Compact · more on screen', rootPx: 15 },
  { id: 'medium', label: 'Medium', description: 'Default balance', rootPx: 16 },
  { id: 'large', label: 'Large', description: 'Roomier · easier to read', rootPx: 18 },
]

export const DEFAULT_TEXT_SIZE: TextSizeId = 'medium'
export const TEXT_SIZE_STORAGE_KEY = 'durable-agent.textSize'

export function isTextSizeId(value: unknown): value is TextSizeId {
  return typeof value === 'string' && TEXT_SIZES.some((size) => size.id === value)
}

export function readTextSize(): TextSizeId {
  if (typeof window === 'undefined') {
    return DEFAULT_TEXT_SIZE
  }
  const stored = window.localStorage.getItem(TEXT_SIZE_STORAGE_KEY)
  return isTextSizeId(stored) ? stored : DEFAULT_TEXT_SIZE
}

export function applyTextSize(id: TextSizeId): void {
  if (typeof document === 'undefined') {
    return
  }
  const meta = TEXT_SIZES.find((size) => size.id === id) ?? TEXT_SIZES[1]
  document.documentElement.style.fontSize = `${meta.rootPx}px`
  window.localStorage.setItem(TEXT_SIZE_STORAGE_KEY, meta.id)
}

/** Apply the persisted text size at startup so the choice survives reloads. */
export function initTextSize(): void {
  applyTextSize(readTextSize())
}
