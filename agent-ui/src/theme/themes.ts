export type ThemeId = 'daylight' | 'meadow' | 'midnight' | 'carbon'
export type ThemeMode = 'light' | 'dark'

export type ThemeMeta = {
  id: ThemeId
  label: string
  mode: ThemeMode
  description: string
  /** Preview swatch: [background, surface, accent]. */
  swatch: [string, string, string]
}

export const THEMES: ThemeMeta[] = [
  {
    id: 'daylight',
    label: 'Daylight',
    mode: 'light',
    description: 'Cool neutral · indigo',
    swatch: ['#f5f6fb', '#ffffff', '#6366f1'],
  },
  {
    id: 'meadow',
    label: 'Meadow',
    mode: 'light',
    description: 'Warm sand · emerald',
    swatch: ['#f7f5f0', '#fffdf9', '#0f9d76'],
  },
  {
    id: 'midnight',
    label: 'Midnight',
    mode: 'dark',
    description: 'Deep navy · indigo',
    swatch: ['#0e1017', '#171a24', '#818cf8'],
  },
  {
    id: 'carbon',
    label: 'Carbon',
    mode: 'dark',
    description: 'Charcoal · teal',
    swatch: ['#0b0c0e', '#151619', '#2dd4bf'],
  },
]

export const DEFAULT_THEME: ThemeId = 'daylight'
export const THEME_STORAGE_KEY = 'durable-agent.theme'

export function isThemeId(value: unknown): value is ThemeId {
  return typeof value === 'string' && THEMES.some((theme) => theme.id === value)
}
