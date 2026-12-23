import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { api, qs } from '../../api'
import { useAuth } from '../../auth'
import { Empty, ErrorBanner, Notice, Pager, StatusBadge, fmtDate, useAction, useLoad } from '../../components/ui'
import type { Paged, RecruitmentMessage, SkippedRecipient } from '../../types'

const statuses = ['Pending', 'Sending', 'LinkOpened', 'Sent', 'Failed', 'Bounced', 'Invalid', 'Cancelled']
const ANY_FAILURE = 'AnyFailure'
const canRetry = (m: RecruitmentMessage) => m.status === 'Failed' || m.status === 'Bounced'

export default function History() {
  const { isAdmin } = useAuth()
  const [params, setParams] = useSearchParams()
  const channel = params.get('channel') ?? ''
  const status = params.get('status') ?? ''
  const contactId = params.get('contact') ?? ''
  const [page, setPage] = useState(1)
  const [notice, setNotice] = useState<string | null>(null)
  const action = useAction()
  const list = useLoad(
    () => api.get<Paged<RecruitmentMessage>>(`/api/recruitment/messages${qs({ channel, status: status === ANY_FAILURE ? '' : status, failedOnly: status === ANY_FAILURE || undefined, contactId, page, pageSize: 25 })}`),
    [channel, status, contactId, page],
  )

  const filter = (k: string, v: string) => {
    const next = new URLSearchParams(params)
    if (v) next.set(k, v)
    else next.delete(k)
    setParams(next)
    setPage(1)
  }

  const retry = async (messageIds?: string[]) => {
    const r = await action.run(() =>
      api.post<{ requeued: number; skipped: SkippedRecipient[] }>('/api/recruitment/messages/retry', { messageIds, channel: messageIds ? null : channel || null }),
    )
    if (r)
      setNotice(
        `${r.requeued} queued again.` +
          (r.skipped.length ? ` ${r.skipped.length} not retried: ${r.skipped.slice(0, 5).map((s) => `${s.name} (${s.reason})`).join(', ')}${r.skipped.length > 5 ? '…' : ''}` : ''),
      )
    list.reload()
  }

  const correct = async (m: RecruitmentMessage, result: string) => {
    await action.run(() => api.post(`/api/recruitment/messages/${m.id}/result`, { result }))
    list.reload()
  }

  return (
    <>
      <ErrorBanner error={list.error || action.error} />
      {notice && <Notice>{notice}</Notice>}
      <div className="filters">
        <select aria-label="Channel" value={channel} onChange={(e) => filter('channel', e.target.value)}>
          <option value="">Both channels</option>
          <option value="Email">Email</option>
          <option value="WhatsApp">WhatsApp</option>
        </select>
        <select aria-label="Status" value={status} onChange={(e) => filter('status', e.target.value)}>
          <option value="">Any status</option>
          <option value={ANY_FAILURE}>All failures</option>
          {statuses.map((s) => (
            <option key={s} value={s}>
              {s === 'LinkOpened' ? 'Link opened' : s}
            </option>
          ))}
        </select>
        {contactId && (
          <button className="btn btn-sm" onClick={() => filter('contact', '')}>
            Show all contacts
          </button>
        )}
        <button className="btn btn-sm" onClick={list.reload}>
          Refresh
        </button>
        {isAdmin && (
          <button className="btn btn-sm" disabled={action.busy} onClick={() => confirm('Queue every failed message again?') && retry()}>
            Retry all failed{channel && ` (${channel})`}
          </button>
        )}
      </div>
      <div className="card">
        {list.data?.items.length === 0 ? (
          <Empty>No messages yet.</Empty>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>Contact</th>
                  <th>Channel</th>
                  <th>Message</th>
                  <th>Status</th>
                  <th>Time</th>
                  {isAdmin && <th />}
                </tr>
              </thead>
              <tbody>
                {list.data?.items.map((m) => (
                  <tr key={m.id}>
                    <td>
                      {m.contactName}
                      <div className="mono small muted">{m.recipient}</div>
                    </td>
                    <td>{m.channel}</td>
                    <td className="msg-cell">
                      <details>
                        <summary>{m.subject || m.body.slice(0, 40) + '…'}</summary>
                        <div className="pre-wrap small">{m.body}</div>
                      </details>
                    </td>
                    <td>
                      <StatusBadge status={m.status} />
                      {m.error && <div className="small muted">{m.error}</div>}
                    </td>
                    <td className="small">
                      <div>Queued {fmtDate(m.createdAt)}</div>
                      {m.linkOpenedAt && <div>Opened {fmtDate(m.linkOpenedAt)}</div>}
                      {m.sentAt && <div>{m.channel === 'Email' ? 'Sent' : 'Confirmed'} {fmtDate(m.sentAt)}</div>}
                      {m.failedAt && <div>Failed {fmtDate(m.failedAt)}</div>}
                    </td>
                    {isAdmin && (
                      <td className="row-actions">
                        {canRetry(m) && (
                          <button className="btn btn-sm" disabled={action.busy} onClick={() => retry([m.id])}>
                            Retry
                          </button>
                        )}
                        {m.channel === 'WhatsApp' && ['Sent', 'Failed', 'Invalid'].includes(m.status) && (
                          <select className="select-sm" aria-label={`Correct the result for ${m.contactName}`} value="" onChange={(e) => correct(m, e.target.value)}>
                            <option value="">Correct result…</option>
                            {m.status !== 'Sent' && <option value="Sent">Sent</option>}
                            {m.status !== 'Failed' && <option value="Failed">Failed</option>}
                            {m.status !== 'Invalid' && <option value="Invalid">Not on WhatsApp</option>}
                          </select>
                        )}
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {list.data && <Pager page={list.data.page} pageSize={list.data.pageSize} total={list.data.total} onPage={setPage} />}
      </div>
    </>
  )
}
