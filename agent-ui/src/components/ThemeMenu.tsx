import { useEffect, useRef, useState } from 'react'
import { useTheme } from '../theme/ThemeProvider'
import type { ThemeMeta } from '../theme/themes'

function Swatch({ meta }: { meta: ThemeMeta }) {
  const [bg, surface, accent] = meta.swatch
  return (
    <span
      aria-hidden
      className="flex h-7 w-7 shrink-0 items-center justify-center overflow-hidden rounded-lg"
      style={{ background: bg, border: '1px solid var(--border)' }}
    >
      <span className="flex h-4 w-4 items-center justify-center rounded-[5px]" style={{ background: surface }}>
        <span className="h-2 w-2 rounded-full" style={{ background: accent }} />
      </span>
    </span>
  )
}

function SunIcon() {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round">
      <circle cx="12" cy="12" r="4" />
      <path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" />
    </svg>
  )
}

function MoonIcon() {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
      <path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8Z" />
    </svg>
  )
}

/** Theme picker with 4 swatches (2 light + 2 dark), grouped by mode. */
export function ThemeMenu() {
  const { theme, meta, setTheme, themes } = useTheme()
  const [open, setOpen] = useState(false)
  const ref = useRef<HTMLDivElement | null>(null)

  useEffect(() => {
    if (!open) {
      return undefined
    }
    const onPointerDown = (event: MouseEvent) => {
      if (ref.current && !ref.current.contains(event.target as Node)) {
        setOpen(false)
      }
    }
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        setOpen(false)
      }
    }
    document.addEventListener('mousedown', onPointerDown)
    document.addEventListener('keydown', onKey)
    return () => {
      document.removeEventListener('mousedown', onPointerDown)
      document.removeEventListener('keydown', onKey)
    }
  }, [open])

  const light = themes.filter((item) => item.mode === 'light')
  const dark = themes.filter((item) => item.mode === 'dark')

  const renderGroup = (label: string, group: ThemeMeta[]) => (
    <div className="space-y-1">
      <p className="px-2 pt-1 text-[10px] font-semibold tracking-[0.16em] uppercase" style={{ color: 'var(--text-subtle)' }}>
        {label}
      </p>
      {group.map((item) => (
        <button
          key={item.id}
          type="button"
          data-active={theme === item.id}
          className="theme-option flex w-full items-center gap-3 px-2 py-2 text-left"
          onClick={() => {
            setTheme(item.id)
            setOpen(false)
          }}
        >
          <Swatch meta={item} />
          <span className="min-w-0 flex-1">
            <span className="block text-sm font-semibold">{item.label}</span>
            <span className="block text-xs" style={{ color: 'var(--text-muted)' }}>
              {item.description}
            </span>
          </span>
          {theme === item.id ? (
            <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="var(--accent)" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
              <path d="m5 12 5 5 9-11" />
            </svg>
          ) : null}
        </button>
      ))}
    </div>
  )

  return (
    <div ref={ref} className="relative">
      <button
        type="button"
        className="btn-soft flex w-full items-center gap-2.5 rounded-xl px-3 py-2 text-sm font-medium"
        onClick={() => setOpen((value) => !value)}
        aria-haspopup="menu"
        aria-expanded={open}
      >
        <span style={{ color: 'var(--accent)' }}>{meta.mode === 'light' ? <SunIcon /> : <MoonIcon />}</span>
        <span className="flex-1 text-left">{meta.label}</span>
        <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" style={{ color: 'var(--text-subtle)' }}>
          <path d="m6 9 6 6 6-6" />
        </svg>
      </button>

      {open ? (
        <div role="menu" className="menu-pop absolute bottom-[calc(100%+8px)] left-0 z-30 w-64 space-y-2 p-2">
          {renderGroup('Light', light)}
          {renderGroup('Dark', dark)}
        </div>
      ) : null}
    </div>
  )
}
