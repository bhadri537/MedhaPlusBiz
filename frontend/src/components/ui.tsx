import { useCallback, useEffect, useState, type ReactNode } from 'react'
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

export function Modal({ title, onClose, children, wide }: { title: string; onClose: () => void; children: ReactNode; wide?: boolean }) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose()
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onClose])
  return (
    <div className="modal-backdrop" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className={`modal ${wide ? 'modal-wide' : ''}`} role="dialog" aria-modal="true" aria-label={title}>
        <div className="modal-head">
          <h2>{title}</h2>
          <button className="btn-icon" onClick={onClose} aria-label="Close">
            ×
          </button>
        </div>
        <div className="modal-body">{children}</div>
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
