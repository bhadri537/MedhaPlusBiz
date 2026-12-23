import { useEffect, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { api, download, qs } from '../api'
import { useAuth } from '../auth'
import { Empty, ErrorBanner, Notice, PageHeader, Pager, Stat, StatusBadge, fmtDate, useAction, useLoad } from '../components/ui'
import type { Campaign, Message, Paged } from '../types'
import { Progress } from './Campaigns'

export default function CampaignDetailPage() {
  const { id } = useParams()
  const { canWrite } = useAuth()
  const [page, setPage] = useState(1)
  const [status, setStatus] = useState('')
  const campaign = useLoad(() => api.get<Campaign>(`/api/campaigns/${id}`), [id])
  const messages = useLoad(() => api.get<Paged<Message>>(`/api/campaigns/${id}/messages${qs({ page, status, pageSize: 50 })}`), [id, page, status])
  const action = useAction()
  const c = campaign.data

  // Poll while the campaign is active so delivery status updates live.
  const active = c?.status === 'Approved' || c?.status === 'Running'
  const reloadCampaign = campaign.reload
  const reloadMessages = messages.reload
  useEffect(() => {
    if (!active) return
    const t = setInterval(() => {
      reloadCampaign()
      reloadMessages()
    }, 4000)
    return () => clearInterval(t)
  }, [active, reloadCampaign, reloadMessages])

  const act = async (path: string, confirmText?: string) => {
    if (confirmText && !confirm(confirmText)) return
    await action.run(() => api.post(`/api/campaigns/${id}/${path}`))
    campaign.reload()
    messages.reload()
  }

  const confirmManual = async (m: Message, sent: boolean) => {
    await action.run(() => api.post(`/api/messages/${m.id}/manual-confirm`, { sent }))
    campaign.reload()
    messages.reload()
  }

  if (!c) return <ErrorBanner error={campaign.error} />
  const s = c.stats!
  const eligible = s.pending
  const byEmail = c.provider === 'email'
  const manual = messages.data?.items.filter((m) => m.status === 'AwaitingManualSend') ?? []

  return (
    <>
      <PageHeader
        title={c.name}
        subtitle={
          <>
            <StatusBadge status={c.status} /> · {c.provider} · {byEmail ? `up to ${c.batchSize} people per email` : `batches of ${c.batchSize}`} every {c.batchDelaySeconds}s · created by {c.createdBy ?? '—'}{' '}
            {fmtDate(c.createdAt)}
          </>
        }
        actions={
          <>
            <Link className="btn" to="/campaigns">
              Back
            </Link>
            <button className="btn" onClick={() => download(`/api/campaigns/${id}/report?format=csv`)}>
              Report CSV
            </button>
            <button className="btn" onClick={() => download(`/api/campaigns/${id}/report?format=json`)}>
              Report JSON
            </button>
            {canWrite && s.failed > 0 && (
              <button className="btn" onClick={() => act('retry-failed')}>
                Retry {s.failed} failed
              </button>
            )}
            {canWrite && (c.status === 'Draft' || c.status === 'Approved' || c.status === 'Running') && (
              <button className="btn btn-danger" onClick={() => act('cancel', 'Cancel this campaign? Unsent messages will not be sent.')}>
                Cancel campaign
              </button>
            )}
          </>
        }
      />
      <ErrorBanner error={action.error || messages.error} />

      {c.status === 'Draft' && (
        <Notice kind="warn">
          <div>
            <strong>Review before sending.</strong> {byEmail ? `The email goes to ${eligible} people` : `${eligible} messages are ready`}; {s.skipped} recipients will be skipped (see the reason on each row). Nothing
            is sent until you approve.
          </div>
          {canWrite && (
            <div className="actions">
              <button
                className="btn btn-primary"
                disabled={eligible === 0 || action.busy}
                onClick={() => act('approve', `Approve and send ${byEmail ? `the email to ${eligible} people` : `${eligible} messages`}${c.scheduledAt ? ` starting ${fmtDate(c.scheduledAt)}` : ''}?`)}
              >
                Approve and send {eligible}
              </button>
            </div>
          )}
        </Notice>
      )}

      {byEmail && (
        <div className="card">
          <p>
            <strong>Subject:</strong> {c.subject}
          </p>
          {c.bodyHtml ? <EmailPreview html={c.bodyHtml} /> : <div className="pre-wrap">{c.body}</div>}
          {c.mediaUrl && <p className="small muted">Attachment: {c.mediaUrl.split('/').pop()}</p>}
        </div>
      )}
      <div className="stats-grid">
        <Stat label="Recipients" value={s.total} />
        <Stat label="Queued" value={s.queued + s.pending} />
        <Stat label="Sent" value={s.sent + s.delivered + s.read} />
        {!byEmail && <Stat label="Delivered" value={s.delivered + s.read} />}
        {!byEmail && <Stat label="Read" value={s.read} />}
        <Stat label="Failed" value={s.failed} />
        <Stat label="Skipped" value={s.skipped} />
        {!byEmail && <Stat label="To send manually" value={s.awaitingManual} />}
      </div>
      {c.status !== 'Draft' && (
        <div className="card">
          <Progress c={c} />
        </div>
      )}

      {manual.length > 0 && (
        <div className="card">
          <h3>Send from WhatsApp</h3>
          <p className="muted small">
            Each link opens WhatsApp with the personalised text filled in. Press send in WhatsApp, then confirm here. Nothing is sent without you.
          </p>
          <ul className="manual-list">
            {manual.map((m) => (
              <li key={m.id}>
                <div>
                  <strong>{m.recipientName}</strong> <span className="mono small muted">{m.recipient}</span>
                  <div className="small">{m.body}</div>
                </div>
                <div className="row-actions">
                  <a className="btn btn-sm btn-primary" href={m.deepLink ?? '#'} target="_blank" rel="noreferrer">
                    Open WhatsApp
                  </a>
                  {canWrite && (
                    <>
                      <button className="btn btn-sm" onClick={() => confirmManual(m, true)}>
                        Mark sent
                      </button>
                      <button className="btn btn-sm" onClick={() => confirmManual(m, false)}>
                        Skip
                      </button>
                    </>
                  )}
                </div>
              </li>
            ))}
          </ul>
        </div>
      )}

      <div className="card">
        <div className="card-head">
          <h3>{byEmail ? 'People' : c.status === 'Draft' ? 'Message preview' : 'Messages'}</h3>
          <select value={status} onChange={(e) => { setStatus(e.target.value); setPage(1) }}>
            <option value="">All</option>
            {['Pending', 'Queued', 'Sent', 'Delivered', 'Read', 'Failed', 'Skipped', 'AwaitingManualSend', 'Cancelled'].map((x) => (
              <option key={x} value={x}>
                {x === 'AwaitingManualSend' ? 'Awaiting manual send' : x}
              </option>
            ))}
          </select>
        </div>
        {messages.data?.items.length === 0 ? (
          <Empty>No messages with this status.</Empty>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>Recipient</th>
                  {!byEmail && <th>Message</th>}
                  <th>Status</th>
                  <th className="hide-sm">Updated</th>
                </tr>
              </thead>
              <tbody>
                {messages.data?.items.map((m) => (
                  <tr key={m.id}>
                    <td>
                      <div>
                        {m.recipientName} {m.mailField && <span className="badge badge-neutral">{m.mailField}</span>}
                      </div>
                      <div className="mono small muted">{m.recipient}</div>
                    </td>
                    {!byEmail && (
                      <td className="msg-cell">
                        <div className="pre-wrap">{m.body}</div>
                        {m.mediaUrl && <div className="small muted">Attachment: {m.mediaUrl.split('/').pop()}</div>}
                      </td>
                    )}
                    <td>
                      <StatusBadge status={m.status} />
                      {m.statusReason && <div className="small muted">{m.statusReason}</div>}
                    </td>
                    <td className="hide-sm small">{fmtDate(m.readAt ?? m.deliveredAt ?? m.sentAt ?? m.failedAt ?? m.nextAttemptAt ?? m.createdAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {messages.data && <Pager page={messages.data.page} pageSize={messages.data.pageSize} total={messages.data.total} onPage={setPage} />}
      </div>
    </>
  )
}

/** The server has cleaned the text already. The empty sandbox also blocks scripts, in case something slips through. */
function EmailPreview({ html }: { html: string }) {
  const page = `<!doctype html><base target="_blank"><style>body{font:15px/1.5 Arial,sans-serif;color:#191919;background:#fff;margin:12px}p{margin:0 0 10px;min-height:1em}img{max-width:100%;height:auto}</style>${html}`
  return <iframe className="email-preview" title="Email preview" sandbox="" srcDoc={page} />
}
