import { useCallback, useEffect, useRef, useState, type CSSProperties, type PointerEvent, type ReactNode } from 'react'
import type { MessageStatus } from '../types'

export const fmtDate = (s?: string | null) => (s ? new Date(s).toLocaleString() : '—')
export const fmtDay = (s?: string | null) => (s ? new Date(s).toLocaleDateString() : '—')

/** Loads data and exposes reload; errors are surfaced as a string. */
export function useLoad<T>(loader: () => Promise<T>, deps: unknown[] = []) {
  const [data, setData] = useState<T | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const reload = useCallback(() => {
    setLoading(true)
    loader()
      .then((d) => {
        setData(d)
        setError(null)
      })
      .catch((e: Error) => setError(e.message))
      .finally(() => setLoading(false))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, deps)
  useEffect(reload, [reload])
  return { data, error, loading, reload, setData }
}

/** Wraps an async action with busy and error state. */
export function useAction() {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const run = useCallback(async <T,>(fn: () => Promise<T>): Promise<T | undefined> => {
    setBusy(true)
    setError(null)
    try {
      return await fn()
    } catch (e) {
      setError((e as Error).message)
      return undefined
    } finally {
      setBusy(false)
    }
  }, [])
  return { busy, error, setError, run }
}

export function ErrorBanner({ error }: { error?: string | null }) {
  if (!error) return null
  return (
    <div className="alert alert-error" role="alert">
      {error}
    </div>
  )
}

export function Notice({ children, kind = 'info' }: { children: ReactNode; kind?: 'info' | 'success' | 'warn' }) {
  return <div className={`alert alert-${kind}`}>{children}</div>
}

export function PageHeader({ title, subtitle, actions }: { title: string; subtitle?: ReactNode; actions?: ReactNode }) {
  return (
    <div className="page-header">
      <div>
        <h1>{title}</h1>
        {subtitle && <p className="muted">{subtitle}</p>}
      </div>
      {actions && <div className="actions">{actions}</div>}
    </div>
  )
}

interface Box {
  left: number
  top: number
  width: number
  height: number
}
const MIN_WIDTH = 320
const MIN_HEIGHT = 240

/** Keeps the window at a usable size and fully on the screen. */
function fitBox(b: Box): Box {
  const width = Math.min(Math.max(b.width, MIN_WIDTH), window.innerWidth)
  const height = Math.min(Math.max(b.height, MIN_HEIGHT), window.innerHeight)
  return {
    width,
    height,
    left: Math.min(Math.max(b.left, 0), window.innerWidth - width),
    top: Math.min(Math.max(b.top, 0), window.innerHeight - height),
  }
}

/** Moves and resizes a dialog by dragging. The position is null until the first drag, while the dialog is still centred by the page. */
function useWindowBox(enabled: boolean) {
  const ref = useRef<HTMLDivElement>(null)
  const drag = useRef<{ x: number; y: number; box: Box; mode: 'move' | 'resize' } | null>(null)
  const [box, setBox] = useState<Box | null>(null)
  const [maximized, setMaximized] = useState(false)

  useEffect(() => {
    if (!enabled) return
    const onResize = () => setBox((b) => b && fitBox(b))
    window.addEventListener('resize', onResize)
    return () => window.removeEventListener('resize', onResize)
  }, [enabled])

  const handlers = (mode: 'move' | 'resize') => ({
    onPointerDown: (e: PointerEvent<HTMLElement>) => {
      if (e.button !== 0 || maximized || !ref.current || (mode === 'move' && (e.target as HTMLElement).closest('button'))) return
      const { left, top, width, height } = ref.current.getBoundingClientRect()
      drag.current = { x: e.clientX, y: e.clientY, box: { left, top, width, height }, mode }
      e.currentTarget.setPointerCapture?.(e.pointerId)
      e.preventDefault()
    },
    onPointerMove: (e: PointerEvent<HTMLElement>) => {
      const d = drag.current
      if (!d) return
      const dx = e.clientX - d.x
      const dy = e.clientY - d.y
      setBox(
        fitBox(
          d.mode === 'move'
            ? { ...d.box, left: d.box.left + dx, top: d.box.top + dy }
            : // The top left corner stays where it is, so the window cannot grow past the edge of the screen.
              { ...d.box, width: Math.min(d.box.width + dx, window.innerWidth - d.box.left), height: Math.min(d.box.height + dy, window.innerHeight - d.box.top) },
        ),
      )
    },
    onPointerUp: () => (drag.current = null),
    onPointerCancel: () => (drag.current = null),
    onLostPointerCapture: () => (drag.current = null),
  })

  const style: CSSProperties | undefined = !enabled
    ? undefined
    : maximized
      ? { position: 'fixed', inset: 8, width: 'auto', height: 'auto', maxWidth: 'none', maxHeight: 'none' }
      : box
        ? { position: 'fixed', ...box, maxWidth: 'none', maxHeight: 'none' }
        : undefined
  return { ref, style, maximized, toggleMaximized: () => setMaximized((m) => !m), handlers }
}

/** With "movable", the dialog can be dragged by its title, resized from its corner and maximized. */
export function Modal({ title, onClose, children, wide, movable = false }: { title: string; onClose: () => void; children: ReactNode; wide?: boolean; movable?: boolean }) {
  const win = useWindowBox(movable)
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose()
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onClose])
  return (
    <div className="modal-backdrop" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div
        ref={win.ref}
        style={win.style}
        className={`modal ${wide ? 'modal-wide' : ''} ${movable ? 'modal-movable' : ''} ${win.maximized ? 'maximized' : ''}`}
        role="dialog"
        aria-modal="true"
        aria-label={title}
      >
        <div className="modal-head" title={movable && !win.maximized ? 'Drag to move' : undefined} {...(movable ? win.handlers('move') : {})}>
          <h2>{title}</h2>
          <div className="modal-buttons">
            {movable && (
              <button className="btn-icon" onClick={win.toggleMaximized} aria-label={win.maximized ? 'Restore size' : 'Maximize'} title={win.maximized ? 'Restore size' : 'Maximize'}>
                {win.maximized ? '❐' : '□'}
              </button>
            )}
            <button className="btn-icon" onClick={onClose} aria-label="Close">
              ×
            </button>
          </div>
        </div>
        <div className="modal-body">{children}</div>
        {movable && !win.maximized && <div className="modal-resize" title="Drag to resize" data-testid="modal-resize" {...win.handlers('resize')} />}
      </div>
    </div>
  )
}

export function Pager({ page, pageSize, total, onPage }: { page: number; pageSize: number; total: number; onPage: (p: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / pageSize))
  return (
    <div className="pager">
      <span className="muted">
        {total} total · page {page} of {pages}
      </span>
      <button className="btn btn-sm" disabled={page <= 1} onClick={() => onPage(page - 1)}>
        Previous
      </button>
      <button className="btn btn-sm" disabled={page >= pages} onClick={() => onPage(page + 1)}>
        Next
      </button>
    </div>
  )
}

const statusTone: Record<string, string> = {
  Pending: 'neutral', Queued: 'info', Sending: 'info', Sent: 'info', Delivered: 'good', Read: 'good',
  Failed: 'bad', Skipped: 'warn', AwaitingManualSend: 'warn', Cancelled: 'neutral',
  Draft: 'neutral', Approved: 'info', Running: 'info', Completed: 'good',
  LinkOpened: 'warn', Bounced: 'bad', Invalid: 'bad',
  New: 'neutral', Contacted: 'info', Interested: 'good', Interviewing: 'info', Onboarded: 'good', NotInterested: 'neutral',
  InReview: 'warn', Verified: 'good',
  Joined: 'good', Invited: 'info', None: 'neutral', Declined: 'bad',
}
const statusLabel: Record<string, string> = { AwaitingManualSend: 'Awaiting manual send', LinkOpened: 'Link opened', InReview: 'In review', NotInterested: 'Not interested' }

export function StatusBadge({ status }: { status: MessageStatus | string }) {
  return <span className={`badge badge-${statusTone[status] ?? 'neutral'}`}>{statusLabel[status] ?? status}</span>
}

export function Field({ label, children, hint }: { label: string; children: ReactNode; hint?: ReactNode }) {
  return (
    <label className="field">
      <span className="field-label">{label}</span>
      {children}
      {hint && <span className="field-hint">{hint}</span>}
    </label>
  )
}

export function Empty({ children }: { children: ReactNode }) {
  return <div className="empty">{children}</div>
}

export function Stat({ label, value, hint }: { label: string; value: ReactNode; hint?: ReactNode }) {
  return (
    <div className="stat">
      <div className="stat-label">{label}</div>
      <div className="stat-value">{value}</div>
      {hint && <div className="stat-hint">{hint}</div>}
    </div>
  )
}
