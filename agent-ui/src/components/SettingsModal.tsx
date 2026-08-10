import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { useTheme } from '../theme/ThemeProvider'
import type { ThemeMeta } from '../theme/themes'
import { TEXT_SIZES, applyTextSize, readTextSize } from '../settings/textSize'
import type { TextSizeId } from '../settings/textSize'
import { DESIGNS, applyDesign, readDesign } from '../settings/design'
import type { DesignId } from '../settings/design'

type CategoryId = 'appearance'

type Category = { id: CategoryId; label: string; description: string }

const CATEGORIES: Category[] = [
  { id: 'appearance', label: 'Appearance', description: 'Theme, text size & design' },
]

function CheckIcon() {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="var(--accent)" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
      <path d="m5 12 5 5 9-11" />
    </svg>
  )
}

function CloseIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" aria-hidden>
      <path d="M6 6l12 12M18 6 6 18" />
    </svg>
  )
}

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

function PaletteIcon() {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <circle cx="13.5" cy="6.5" r=".8" fill="currentColor" />
      <circle cx="17.5" cy="10.5" r=".8" fill="currentColor" />
      <circle cx="8.5" cy="7.5" r=".8" fill="currentColor" />
      <circle cx="6.5" cy="12.5" r=".8" fill="currentColor" />
      <path d="M12 2a10 10 0 0 0 0 20 2.5 2.5 0 0 0 2.5-2.5c0-.6-.2-1.1-.6-1.5-.4-.4-.6-.9-.6-1.5A2.5 2.5 0 0 1 15.8 14H18a4 4 0 0 0 4-4 8 8 0 0 0-10-8Z" />
    </svg>
  )
}

function TypeIcon() {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <path d="M4 7V5h16v2M9 19h6M12 5v14" />
    </svg>
  )
}

function LayoutIcon() {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <rect x="3" y="3" width="18" height="18" rx="2" />
      <path d="M3 9h18M9 21V9" />
    </svg>
  )
}

function SectionHeader({ icon, title, hint }: { icon: ReactNode; title: string; hint: string }) {
  return (
    <div className="flex items-start gap-2.5">
      <span aria-hidden className="mt-0.5" style={{ color: 'var(--accent)' }}>
        {icon}
      </span>
      <div>
        <h3 className="text-sm font-semibold">{title}</h3>
        <p className="text-xs" style={{ color: 'var(--text-muted)' }}>
          {hint}
        </p>
      </div>
    </div>
  )
}

function ThemeSection() {
  const { theme, setTheme, themes } = useTheme()
  const light = themes.filter((item) => item.mode === 'light')
  const dark = themes.filter((item) => item.mode === 'dark')

  const renderGroup = (label: string, group: ThemeMeta[]) => (
    <div className="space-y-1.5">
      <p className="text-[10px] font-semibold tracking-[0.16em] uppercase" style={{ color: 'var(--text-subtle)' }}>
        {label}
      </p>
      {group.map((item) => (
        <button
          key={item.id}
          type="button"
          data-active={theme === item.id}
          className="theme-option flex w-full items-center gap-3 px-2.5 py-2.5 text-left"
          onClick={() => setTheme(item.id)}
        >
          <Swatch meta={item} />
          <span className="min-w-0 flex-1">
            <span className="block text-sm font-semibold">{item.label}</span>
            <span className="block text-xs" style={{ color: 'var(--text-muted)' }}>
              {item.description}
            </span>
          </span>
          {theme === item.id ? <CheckIcon /> : null}
        </button>
      ))}
    </div>
  )

  return (
    <section className="space-y-3">
      <SectionHeader icon={<PaletteIcon />} title="Theme" hint="Pick a color scheme. Applies instantly and is remembered on this device." />
      {renderGroup('Light', light)}
      {renderGroup('Dark', dark)}
    </section>
  )
}

function TextSizeSection() {
  const [size, setSize] = useState<TextSizeId>(() => readTextSize())

  return (
    <section className="space-y-3">
      <SectionHeader icon={<TypeIcon />} title="Text size" hint="Scale the interface up or down. Applies instantly and is remembered on this device." />
      <div className="space-y-1.5">
        {TEXT_SIZES.map((item) => (
          <button
            key={item.id}
            type="button"
            data-active={size === item.id}
            className="theme-option flex w-full items-center gap-3 px-2.5 py-2.5 text-left"
            onClick={() => {
              applyTextSize(item.id)
              setSize(item.id)
            }}
          >
            <span
              aria-hidden
              className="flex h-7 w-7 shrink-0 items-center justify-center rounded-lg font-semibold"
              style={{ background: 'var(--surface-2)', border: '1px solid var(--border)', fontSize: `${item.rootPx - 4}px` }}
            >
              A
            </span>
            <span className="min-w-0 flex-1">
              <span className="block text-sm font-semibold">{item.label}</span>
              <span className="block text-xs" style={{ color: 'var(--text-muted)' }}>
                {item.description}
              </span>
            </span>
            {size === item.id ? <CheckIcon /> : null}
          </button>
        ))}
      </div>
    </section>
  )
}

function DesignPreview({ id }: { id: DesignId }) {
  // Small card sketch whose corners/shadow echo the design language.
  const radius = id === 'fluent' ? 4 : id === 'material' ? 8 : id === 'carbon' ? 2 : id === 'flat' ? 3 : 7
  const shadow =
    id === 'material'
      ? '0 2px 4px rgba(0,0,0,0.28)'
      : id === 'fluent'
        ? '0 2px 5px rgba(0,0,0,0.2)'
        : id === 'carbon'
          ? '0 1px 3px rgba(0,0,0,0.26)'
          : id === 'flat'
            ? 'none'
            : '0 4px 10px -4px rgba(0,0,0,0.35)'
  return (
    <span
      aria-hidden
      className="flex h-7 w-7 shrink-0 items-center justify-center"
      style={{ background: 'var(--surface-2)', border: '1px solid var(--border)', borderRadius: radius }}
    >
      <span
        className="h-3.5 w-3.5"
        style={{ background: 'var(--accent)', borderRadius: Math.max(1, radius - 2), boxShadow: shadow }}
      />
    </span>
  )
}

function DesignSection() {
  const [design, setDesign] = useState<DesignId>(() => readDesign())

  return (
    <section className="space-y-3">
      <SectionHeader icon={<LayoutIcon />} title="Design" hint="Visual style for surfaces — corner rounding and elevation. Applies instantly." />
      <div className="space-y-1.5">
        {DESIGNS.map((item) => (
          <button
            key={item.id}
            type="button"
            data-active={design === item.id}
            className="theme-option flex w-full items-center gap-3 px-2.5 py-2.5 text-left"
            onClick={() => {
              applyDesign(item.id)
              setDesign(item.id)
            }}
          >
            <DesignPreview id={item.id} />
            <span className="min-w-0 flex-1">
              <span className="flex items-center gap-2">
                <span className="text-sm font-semibold">{item.label}</span>
                {item.enterprise ? (
                  <span
                    className="rounded-full px-1.5 py-0.5 text-[9px] font-semibold uppercase tracking-[0.08em]"
                    style={{ background: 'var(--accent-soft)', color: 'var(--accent)' }}
                  >
                    Enterprise
                  </span>
                ) : null}
              </span>
              <span className="block text-xs" style={{ color: 'var(--text-muted)' }}>
                {item.description}
              </span>
            </span>
            {design === item.id ? <CheckIcon /> : null}
          </button>
        ))}
      </div>
      <p className="text-[11px] leading-relaxed" style={{ color: 'var(--text-subtle)' }}>
        Enterprise-standard design systems: <strong>Fluent</strong> (Microsoft), <strong>Material</strong> (Google),
        and <strong>Carbon</strong> (IBM). &ldquo;Current&rdquo; and &ldquo;Flat&rdquo; are lightweight house styles.
      </p>
    </section>
  )
}

function AppearancePanel() {
  return (
    <div className="space-y-7">
      <ThemeSection />
      <div style={{ borderTop: '1px solid var(--border)' }} />
      <TextSizeSection />
      <div style={{ borderTop: '1px solid var(--border)' }} />
      <DesignSection />
    </div>
  )
}

export function SettingsModal({ open, onClose }: { open: boolean; onClose: () => void }) {
  const [active, setActive] = useState<CategoryId>('appearance')

  useEffect(() => {
    if (!open) {
      return undefined
    }
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        onClose()
      }
    }
    document.addEventListener('keydown', onKey)
    return () => document.removeEventListener('keydown', onKey)
  }, [open, onClose])

  if (!open) {
    return null
  }

  return (
    <div
      className="fixed inset-0 z-40 flex items-center justify-center p-4"
      role="dialog"
      aria-modal="true"
      aria-label="Settings"
    >
      <button
        type="button"
        aria-label="Close settings"
        className="absolute inset-0 bg-black/45 backdrop-blur-sm"
        onClick={onClose}
      />

      <div className="panel relative z-10 flex h-[520px] max-h-[90vh] w-full max-w-3xl overflow-hidden rounded-2xl">
        <aside
          className="flex w-52 shrink-0 flex-col p-3"
          style={{ background: 'var(--surface)', borderRight: '1px solid var(--border)' }}
        >
          <p className="mb-2 px-2 pt-1 text-[10px] font-semibold tracking-[0.18em] uppercase" style={{ color: 'var(--text-subtle)' }}>
            Settings
          </p>
          <nav className="space-y-1">
            {CATEGORIES.map((category) => (
              <button
                key={category.id}
                type="button"
                data-active={active === category.id}
                className="theme-option flex w-full items-center gap-2.5 px-2.5 py-2 text-left"
                onClick={() => setActive(category.id)}
              >
                <span aria-hidden style={{ color: 'var(--accent)' }}>
                  <PaletteIcon />
                </span>
                <span className="min-w-0 flex-1">
                  <span className="block text-sm font-semibold">{category.label}</span>
                  <span className="block text-[11px]" style={{ color: 'var(--text-muted)' }}>
                    {category.description}
                  </span>
                </span>
              </button>
            ))}
          </nav>
        </aside>

        <div className="flex min-w-0 flex-1 flex-col" style={{ background: 'var(--bg)' }}>
          <header
            className="flex items-center justify-between px-5 py-3.5"
            style={{ borderBottom: '1px solid var(--border)', background: 'var(--surface)' }}
          >
            <h2 className="text-base font-semibold">
              {CATEGORIES.find((category) => category.id === active)?.label ?? 'Settings'}
            </h2>
            <button type="button" className="icon-btn h-8 w-8" onClick={onClose} aria-label="Close settings" title="Close">
              <CloseIcon />
            </button>
          </header>

          <div className="scroll-area min-h-0 flex-1 overflow-y-auto p-5">
            {active === 'appearance' ? <AppearancePanel /> : null}
          </div>
        </div>
      </div>
    </div>
  )
}
