import { useEffect, useState } from 'react'
import { api } from '../../api'
import { useAuth } from '../../auth'
import { Empty, ErrorBanner, Notice, fmtDate, useAction, useLoad } from '../../components/ui'
import type { RecruitmentMessage, WhatsAppQueue } from '../../types'

export function QueueProgress({ queue }: { queue: WhatsAppQueue }) {
  const c = queue.counts
  const active = c.total - c.cancelled
  const done = active - c.pending
  return (
    <div className="form">
      <div className="progress" role="progressbar" aria-label="WhatsApp messages opened" aria-valuemin={0} aria-valuemax={active} aria-valuenow={done}>
        <span style={{ width: `${active ? (done / active) * 100 : 0}%` }} />
      </div>
      <p className="small">
        {queue.currentBatch ? (
          <>
            <strong>
              Batch {queue.currentBatch} of {queue.batchCount}
            </strong>{' '}
            ·{' '}
          </>
        ) : null}
        {c.pending} pending · {c.linkOpened} opened, not confirmed · {c.sent} confirmed sent · {c.failed} failed · {c.invalid} not on WhatsApp
        {c.cancelled > 0 && ` · ${c.cancelled} skipped or cancelled`}
      </p>
    </div>
  )
}

const countdown = (ms: number) => {
  const s = Math.max(0, Math.ceil(ms / 1000))
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`
}

export default function WhatsAppBatches() {
  const { isAdmin } = useAuth()
  const { data: queue, error, reload, loading } = useLoad(() => api.get<WhatsAppQueue | undefined>('/api/recruitment/whatsapp-queue'))
  const action = useAction()
  const [now, setNow] = useState(() => Date.now())
  const opensAt = queue?.availableAt ? new Date(queue.availableAt).getTime() : null
  const waiting = opensAt !== null && opensAt > now

  useEffect(() => {
    if (opensAt === null) return
    const t = setInterval(() => {
      setNow(Date.now())
      if (Date.now() >= opensAt) {
        clearInterval(t)
        reload()
      }
    }, 1000)
    return () => clearInterval(t)
  }, [opensAt, reload])

  const open = async (m: RecruitmentMessage) => {
    // The tab has to be opened during the click itself, or the browser blocks it as a pop-up.
    const tab = window.open('', '_blank')
    const r = await action.run(() => api.post<{ url: string }>(`/api/recruitment/messages/${m.id}/open-link`))
    if (r && tab) {
      tab.opener = null
      tab.location.href = r.url
    } else {
      tab?.close()
      if (r) action.setError('Your browser blocked the WhatsApp tab. Allow pop-ups for this site, then choose Open again.')
    }
    reload()
  }

  const setResult = async (m: RecruitmentMessage, result: 'Sent' | 'Failed' | 'Invalid' | 'Skipped') => {
    let note: string | null = null
    if (result === 'Failed') {
      note = prompt('What went wrong? (optional)', '')
      if (note === null) return
    }
    await action.run(() => api.post(`/api/recruitment/messages/${m.id}/result`, { result, error: note }))
    reload()
  }

  const cancel = async () => {
    if (!queue || !confirm(`Cancel the ${queue.counts.pending} messages that have not been opened yet?`)) return
    await action.run(() => api.post(`/api/recruitment/send/${queue.runId}/cancel`))
    reload()
  }

  if (!queue) return error ? <ErrorBanner error={error} /> : loading ? null : <Empty>No WhatsApp messages to send. Choose contacts on the Contacts tab to start.</Empty>

  return (
    <>
      <ErrorBanner error={error || action.error} />
      <div className="card">
        <div className="card-head">
          <h3>Started {fmtDate(queue.createdAt)}</h3>
          {isAdmin && queue.counts.pending > 0 && (
            <button className="btn btn-sm btn-danger" onClick={cancel} disabled={action.busy}>
              Cancel remaining
            </button>
          )}
        </div>
        <QueueProgress queue={queue} />
        <p className="small muted">
          Each button opens WhatsApp with the message filled in. Check it, press send in WhatsApp, then confirm the result here. Nothing is sent
          automatically.
        </p>
      </div>

      {queue.awaitingConfirmation.length > 0 && (
        <div className="card">
          <h3>Did you send these?</h3>
          <ul className="manual-list">
            {queue.awaitingConfirmation.map((m) => (
              <li key={m.id}>
                <div>
                  <strong>{m.contactName}</strong> <span className="mono small muted">{m.recipient}</span>
                  <div className="small muted">Opened {fmtDate(m.linkOpenedAt)}</div>
                </div>
                {isAdmin && (
                  <div className="row-actions">
                    <button className="btn btn-sm btn-primary" disabled={action.busy} onClick={() => setResult(m, 'Sent')}>
                      Yes, sent
                    </button>
                    <button className="btn btn-sm" disabled={action.busy} onClick={() => setResult(m, 'Failed')}>
                      Failed
                    </button>
                    <button className="btn btn-sm" disabled={action.busy} onClick={() => setResult(m, 'Invalid')}>
                      Not on WhatsApp
                    </button>
                    <button className="btn btn-sm" disabled={action.busy} onClick={() => setResult(m, 'Skipped')}>
                      Not sent, skip
                    </button>
                    <button className="btn btn-sm" disabled={action.busy} onClick={() => open(m)}>
                      Open again
                    </button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        </div>
      )}

      {queue.currentBatch && (
        <div className="card">
          <h3>
            Batch {queue.currentBatch} of {queue.batchCount}
          </h3>
          {waiting && (
            <Notice>
              <div role="timer">
                Opens in <strong>{countdown(Math.min(opensAt - now, queue.batchDelayMinutes * 60_000))}</strong>. There is a {queue.batchDelayMinutes}-minute gap between batches.
              </div>
            </Notice>
          )}
          <ul className="manual-list">
            {queue.current.map((m) => (
              <li key={m.id}>
                <div className="msg-cell">
                  <strong>{m.contactName}</strong> <span className="mono small muted">{m.recipient}</span>
                  <div className="small pre-wrap">{m.body}</div>
                </div>
                {isAdmin && (
                  <div className="row-actions">
                    <button className="btn btn-sm btn-primary" disabled={waiting || action.busy} onClick={() => open(m)}>
                      Open WhatsApp
                    </button>
                    <button className="btn btn-sm" disabled={action.busy} onClick={() => setResult(m, 'Skipped')}>
                      Skip
                    </button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        </div>
      )}
    </>
  )
}
