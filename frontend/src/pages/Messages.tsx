import { useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { api, download, qs } from '../api'
import { useAuth } from '../auth'
import { Empty, ErrorBanner, Field, Notice, PageHeader, Pager, StatusBadge, fmtDate, useAction, useLoad } from '../components/ui'
import type { Inbound, Message, Paged, Provider } from '../types'

const STATUSES = ['Queued', 'Sent', 'Delivered', 'Read', 'Failed', 'Skipped', 'AwaitingManualSend', 'Cancelled']

export default function MessagesPage() {
  const [params, setParams] = useSearchParams()
  const tab = params.get('tab') ?? 'sent'
  const setTab = (t: string) => setParams({ tab: t })
  return (
    <>
      <PageHeader title="Messages" subtitle="Sending history with delivery status, incoming messages and one-off sends." />
      <div className="tabs" role="tablist">
        {[
          ['sent', 'Sent history'],
          ['incoming', 'Incoming'],
          ['quick', 'Quick send'],
        ].map(([k, label]) => (
          <button key={k} role="tab" aria-selected={tab === k} className={tab === k ? 'active' : ''} onClick={() => setTab(k)}>
            {label}
          </button>
        ))}
      </div>
      {tab === 'sent' && <SentHistory initialStatus={params.get('status') ?? ''} />}
      {tab === 'incoming' && <Incoming />}
      {tab === 'quick' && <QuickSend />}
    </>
  )
}

function SentHistory({ initialStatus }: { initialStatus: string }) {
  const { canWrite } = useAuth()
  const [status, setStatus] = useState(initialStatus)
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [page, setPage] = useState(1)
  const filter = { status, search: query, from: from || undefined, to: to ? `${to}T23:59:59` : undefined }
  const list = useLoad(() => api.get<Paged<Message>>(`/api/messages${qs({ ...filter, page, pageSize: 50 })}`), [status, query, from, to, page])
  const action = useAction()

  const confirmManual = async (m: Message, result: 'sent' | 'failed' | 'skipped') => {
    await action.run(() => api.post(`/api/messages/${m.id}/manual-confirm`, { sent: result === 'sent', failed: result === 'failed' }))
    list.reload()
  }

  return (
    <>
      <ErrorBanner error={list.error || action.error} />
      <form className="filters" onSubmit={(e) => { e.preventDefault(); setQuery(search); setPage(1) }}>
        <input placeholder="Search recipient or text" value={search} onChange={(e) => setSearch(e.target.value)} />
        <select value={status} onChange={(e) => { setStatus(e.target.value); setPage(1) }}>
          <option value="">All statuses</option>
          {STATUSES.map((s) => (
            <option key={s} value={s}>
              {s === 'AwaitingManualSend' ? 'Awaiting manual send' : s}
            </option>
          ))}
        </select>
        <input type="date" aria-label="From" value={from} onChange={(e) => setFrom(e.target.value)} />
        <input type="date" aria-label="To" value={to} onChange={(e) => setTo(e.target.value)} />
        <button className="btn">Apply</button>
        <button type="button" className="btn" onClick={() => download(`/api/messages/export${qs({ format: 'csv', status, from: filter.from, to: filter.to })}`)}>
          Export CSV
        </button>
        <button type="button" className="btn" onClick={() => download(`/api/messages/export${qs({ format: 'json', status, from: filter.from, to: filter.to })}`)}>
          Export JSON
        </button>
        {canWrite && status === 'Failed' && (
          <button type="button" className="btn" onClick={async () => { await action.run(() => api.post('/api/messages/retry-failed')); list.reload() }}>
            Retry all failed
          </button>
        )}
      </form>
      <div className="card">
        {list.data?.items.length === 0 ? (
          <Empty>No messages match these filters.</Empty>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>Recipient</th>
                  <th>Message</th>
                  <th>Status</th>
                  <th className="hide-sm">Provider</th>
                  <th className="hide-sm">Created</th>
                  <th />
                </tr>
              </thead>
              <tbody>
                {list.data?.items.map((m) => (
                  <tr key={m.id}>
                    <td>
                      <div>{m.recipientName}</div>
                      <div className="mono small muted">{m.recipient}</div>
                    </td>
                    <td className="msg-cell">
                      <div className="pre-wrap">{m.body}</div>
                    </td>
                    <td>
                      <StatusBadge status={m.status} />
                      {m.statusReason && <div className="small muted">{m.statusReason}</div>}
                    </td>
                    <td className="hide-sm">
                      {m.provider}
                      <div className="small muted">{m.source}</div>
                    </td>
                    <td className="hide-sm small">{fmtDate(m.createdAt)}</td>
                    <td className="row-actions">
                      {m.status === 'AwaitingManualSend' && (
                        <>
                          <a className="btn btn-sm btn-primary" href={m.deepLink ?? '#'} target="_blank" rel="noreferrer">
                            Open WhatsApp
                          </a>
                          {canWrite && (
                            <>
                              <button className="btn btn-sm" onClick={() => confirmManual(m, 'sent')}>Mark sent</button>
                              <button className="btn btn-sm" onClick={() => confirmManual(m, 'failed')}>Failed</button>
                              <button className="btn btn-sm" onClick={() => confirmManual(m, 'skipped')}>Skip</button>
                            </>
                          )}
                        </>
                      )}
                    </td>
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

function Incoming() {
  const [page, setPage] = useState(1)
  const list = useLoad(() => api.get<Paged<Inbound>>(`/api/messages/incoming${qs({ page, pageSize: 50 })}`), [page])
  return (
    <>
      <ErrorBanner error={list.error} />
      <Notice>
        Incoming messages arrive through the WhatsApp Cloud API webhook (<span className="mono">/api/whatsapp/webhook</span>) and need Meta API access.
        Replies such as STOP or UNSUBSCRIBE automatically opt the sender out.
      </Notice>
      <div className="filters">
        <button className="btn" onClick={() => download('/api/messages/export?direction=inbound&format=csv')}>Export CSV</button>
        <button className="btn" onClick={() => download('/api/messages/export?direction=inbound&format=json')}>Export JSON</button>
      </div>
      <div className="card">
        {list.data?.items.length === 0 ? (
          <Empty>No incoming messages yet.</Empty>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>From</th>
                  <th>Message</th>
                  <th>Type</th>
                  <th>Received</th>
                </tr>
              </thead>
              <tbody>
                {list.data?.items.map((m) => (
                  <tr key={m.id}>
                    <td>
                      <div>{m.fromName ?? '—'}</div>
                      <div className="mono small muted">{m.from}</div>
                    </td>
                    <td className="pre-wrap">{m.body ?? '—'}</td>
                    <td>{m.messageType}</td>
                    <td className="small">{fmtDate(m.receivedAt)}</td>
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

function QuickSend() {
  const { canWrite } = useAuth()
  const providers = useLoad(() => api.get<Provider[]>('/api/providers'))
  const [phone, setPhone] = useState('')
  const [name, setName] = useState('')
  const [body, setBody] = useState('')
  const [provider, setProvider] = useState('')
  const [result, setResult] = useState<Message | null>(null)
  const { busy, error, run } = useAction()

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const m = await run(() => api.post<Message>('/api/messages/send', { phone, name: name || null, body, provider: provider || null }))
    if (m) setResult(m)
  }
  if (!canWrite) return <Notice>Your role can view messages but not send them.</Notice>
  return (
    <form className="card form narrow" onSubmit={submit}>
      <ErrorBanner error={error} />
      <div className="form-row">
        <Field label="Phone">
          <input value={phone} onChange={(e) => setPhone(e.target.value)} required placeholder="+91 98xxxxxxxx" />
        </Field>
        <Field label="Name (for {Name})">
          <input value={name} onChange={(e) => setName(e.target.value)} />
        </Field>
      </div>
      <Field label="Message">
        <textarea rows={4} value={body} onChange={(e) => setBody(e.target.value)} required />
      </Field>
      <Field label="Provider">
        <select value={provider} onChange={(e) => setProvider(e.target.value)}>
          <option value="">Default</option>
          {providers.data?.filter((p) => p.isConfigured).map((p) => (
            <option key={p.name} value={p.name}>{p.displayName}</option>
          ))}
        </select>
      </Field>
      <p className="small muted">Consent and opt-out rules still apply: unknown numbers or numbers without consent are skipped.</p>
      {result && (
        <Notice kind={result.status === 'Skipped' ? 'warn' : 'success'}>
          Message {result.status === 'Skipped' ? `skipped: ${result.statusReason}` : 'queued'}.{' '}
          <a href="/messages?tab=sent">View history</a>
        </Notice>
      )}
      <div className="form-actions">
        <button className="btn btn-primary" disabled={busy}>Send</button>
      </div>
    </form>
  )
}
