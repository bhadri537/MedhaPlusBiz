import { useState, type FormEvent } from 'react'
import { api, download } from '../api'
import { useAuth } from '../auth'
import { Empty, ErrorBanner, Field, Modal, Notice, PageHeader, StatusBadge, fmtDate, useAction, useLoad } from '../components/ui'
import type { ApiKey, Channel, ExportSchedule, Provider, User, Webhook, WebhookDelivery } from '../types'

export default function SettingsPage() {
  const { isAdmin } = useAuth()
  const tabs = [
    ['providers', 'WhatsApp providers'],
    ['exports', 'Scheduled exports'],
    ...(isAdmin ? [['keys', 'API keys'], ['webhooks', 'Webhooks'], ['users', 'Users']] : []),
  ]
  const [tab, setTab] = useState('providers')
  return (
    <>
      <PageHeader
        title="Settings & API"
        subtitle={
          <>
            REST API documentation: <a href="/swagger" target="_blank" rel="noreferrer">Swagger UI</a>. Authenticate with a JWT or the X-Api-Key header.
          </>
        }
      />
      <div className="tabs" role="tablist">
        {tabs.map(([k, label]) => (
          <button key={k} role="tab" aria-selected={tab === k} className={tab === k ? 'active' : ''} onClick={() => setTab(k)}>
            {label}
          </button>
        ))}
      </div>
      {tab === 'providers' && <Providers />}
      {tab === 'exports' && <Exports />}
      {tab === 'keys' && <ApiKeys />}
      {tab === 'webhooks' && <Webhooks />}
      {tab === 'users' && <Users />}
    </>
  )
}

const yes = (b: boolean) => (b ? 'Yes' : 'No')

function Providers() {
  const providers = useLoad(() => api.get<Provider[]>('/api/providers'))
  const compliance = useLoad(() => api.get<{ requireConsent: boolean; duplicateWindowHours: number; optOutKeywords: string[]; optOutCount: number; contactsWithoutConsent: number }>('/api/compliance'))
  return (
    <>
      <ErrorBanner error={providers.error} />
      <div className="card">
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Provider</th>
                <th>Configured</th>
                <th>Automated sending</th>
                <th>Media</th>
                <th>Delivery receipts</th>
                <th>Incoming</th>
                <th>WhatsApp groups</th>
                <th>Needs Meta access</th>
              </tr>
            </thead>
            <tbody>
              {providers.data?.map((p) => (
                <tr key={p.name}>
                  <td>
                    {p.displayName} {p.isDefault && <span className="tag">default</span>}
                    <div className="mono small muted">{p.name}</div>
                  </td>
                  <td>{p.isConfigured ? <span className="badge badge-good">Yes</span> : <span className="badge badge-warn">No</span>}</td>
                  <td>{yes(p.capabilities.automatedSending)}</td>
                  <td>{yes(p.capabilities.media)}</td>
                  <td>{yes(p.capabilities.deliveryReceipts)}</td>
                  <td>{yes(p.capabilities.incomingMessages)}</td>
                  <td>{yes(p.capabilities.officialGroups)}</td>
                  <td>{yes(p.capabilities.requiresMetaAccess)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <p className="small muted">
          Providers are configured on the server (WhatsApp section of appsettings or environment variables). The Meta Cloud API needs an access token and
          phone number id; its webhook URL is <span className="mono">/api/whatsapp/webhook</span>.
        </p>
      </div>
      {compliance.data && (
        <div className="card">
          <h3>Compliance</h3>
          <ul className="plain-list">
            <li>Consent required before messaging: <strong>{yes(compliance.data.requireConsent)}</strong> ({compliance.data.contactsWithoutConsent} contacts without consent)</li>
            <li>Duplicate protection window: <strong>{compliance.data.duplicateWindowHours} hours</strong></li>
            <li>Opt-out keywords: <strong>{compliance.data.optOutKeywords.join(', ')}</strong></li>
            <li>Numbers on the opt-out list: <strong>{compliance.data.optOutCount}</strong></li>
          </ul>
        </div>
      )}
    </>
  )
}

function Exports() {
  const { canWrite } = useAuth()
  const schedules = useLoad(() => api.get<ExportSchedule[]>('/api/exports/schedules'))
  const files = useLoad(() => api.get<{ name: string; size: number; createdAt: string }[]>('/api/exports/files'))
  const channels = useLoad(() => api.get<Channel[]>('/api/channels'))
  const [creating, setCreating] = useState(false)
  const action = useAction()

  const run = async (s: ExportSchedule) => {
    await action.run(() => api.post(`/api/exports/schedules/${s.id}/run`))
    schedules.reload()
    files.reload()
  }
  const del = async (s: ExportSchedule) => {
    if (!confirm(`Delete schedule "${s.name}"?`)) return
    await action.run(() => api.del(`/api/exports/schedules/${s.id}`))
    schedules.reload()
  }
  return (
    <>
      <ErrorBanner error={schedules.error || action.error} />
      <div className="card">
        <div className="card-head">
          <h3>Schedules</h3>
          {canWrite && <button className="btn btn-primary" onClick={() => setCreating(true)}>New schedule</button>}
        </div>
        <p className="small muted">Each run exports the records added since the previous run and saves the file on the server.</p>
        {schedules.data?.length === 0 ? (
          <Empty>No scheduled exports.</Empty>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>Name</th>
                  <th>Dataset</th>
                  <th>Format</th>
                  <th>Every</th>
                  <th>Last run</th>
                  <th>Next run</th>
                  <th />
                </tr>
              </thead>
              <tbody>
                {schedules.data?.map((s) => (
                  <tr key={s.id}>
                    <td>{s.name} {!s.enabled && <span className="tag">paused</span>}</td>
                    <td>{s.dataset}{s.keyword ? ` · "${s.keyword}"` : ''}{s.category ? ` · ${s.category}` : ''}</td>
                    <td>{s.format.toUpperCase()}</td>
                    <td>{s.intervalHours}h</td>
                    <td className="small">{fmtDate(s.lastRunAt)}</td>
                    <td className="small">{fmtDate(s.nextRunAt)}</td>
                    <td className="row-actions">
                      {canWrite && (
                        <>
                          <button className="btn btn-sm" onClick={() => run(s)}>Run now</button>
                          <button className="btn btn-sm" onClick={() => del(s)}>Delete</button>
                        </>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
      <div className="card">
        <h3>Export files</h3>
        {files.data?.length === 0 ? (
          <Empty>No files yet.</Empty>
        ) : (
          <ul className="plain-list">
            {files.data?.map((f) => (
              <li key={f.name}>
                <button className="btn-link" onClick={() => download(`/api/exports/files/${encodeURIComponent(f.name)}`)}>{f.name}</button>
                <span className="muted small"> · {(f.size / 1024).toFixed(1)} KB · {fmtDate(f.createdAt)}</span>
              </li>
            ))}
          </ul>
        )}
      </div>
      {creating && (
        <ScheduleForm
          channels={channels.data ?? []}
          onClose={() => setCreating(false)}
          onSaved={() => { setCreating(false); schedules.reload() }}
        />
      )}
    </>
  )
}

function ScheduleForm({ channels, onClose, onSaved }: { channels: Channel[]; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState('Daily channel export')
  const [dataset, setDataset] = useState('channel-messages')
  const [format, setFormat] = useState('csv')
  const [channelId, setChannelId] = useState('')
  const [keyword, setKeyword] = useState('')
  const [interval, setIntervalHours] = useState(24)
  const { busy, error, run } = useAction()
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const ok = await run(() => api.post('/api/exports/schedules', { name, dataset, format, channelId: channelId || null, keyword: keyword || null, intervalHours: interval, enabled: true }))
    if (ok !== undefined) onSaved()
  }
  return (
    <Modal title="New scheduled export" onClose={onClose}>
      <form className="form" onSubmit={submit}>
        <ErrorBanner error={error} />
        <Field label="Name"><input value={name} onChange={(e) => setName(e.target.value)} required /></Field>
        <div className="form-row">
          <Field label="Dataset">
            <select value={dataset} onChange={(e) => setDataset(e.target.value)}>
              <option value="channel-messages">Channel messages</option>
              <option value="outbound-messages">Sent messages</option>
              <option value="inbound-messages">Incoming messages</option>
              <option value="contacts">Contacts</option>
            </select>
          </Field>
          <Field label="Format">
            <select value={format} onChange={(e) => setFormat(e.target.value)}>
              <option value="csv">CSV</option>
              <option value="json">JSON</option>
            </select>
          </Field>
        </div>
        {dataset === 'channel-messages' && (
          <div className="form-row">
            <Field label="Channel">
              <select value={channelId} onChange={(e) => setChannelId(e.target.value)}>
                <option value="">All channels</option>
                {channels.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
              </select>
            </Field>
            <Field label="Keyword filter"><input value={keyword} onChange={(e) => setKeyword(e.target.value)} /></Field>
          </div>
        )}
        <Field label="Run every (hours)">
          <input type="number" min={1} value={interval} onChange={(e) => setIntervalHours(Number(e.target.value))} />
        </Field>
        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose}>Cancel</button>
          <button className="btn btn-primary" disabled={busy}>Create</button>
        </div>
      </form>
    </Modal>
  )
}

function ApiKeys() {
  const keys = useLoad(() => api.get<ApiKey[]>('/api/api-keys'))
  const [name, setName] = useState('')
  const [role, setRole] = useState('Operator')
  const [created, setCreated] = useState<string | null>(null)
  const action = useAction()
  const create = async (e: FormEvent) => {
    e.preventDefault()
    const r = await action.run(() => api.post<{ apiKey: string }>('/api/api-keys', { name, role }))
    if (r) { setCreated(r.apiKey); setName(''); keys.reload() }
  }
  const revoke = async (k: ApiKey) => {
    if (!confirm(`Revoke "${k.name}"? Applications using it will stop working.`)) return
    await action.run(() => api.del(`/api/api-keys/${k.id}`))
    keys.reload()
  }
  return (
    <>
      <ErrorBanner error={keys.error || action.error} />
      <form className="card filters" onSubmit={create}>
        <input placeholder="Key name, e.g. CRM integration" value={name} onChange={(e) => setName(e.target.value)} required />
        <select value={role} onChange={(e) => setRole(e.target.value)}>
          <option>Operator</option>
          <option>Viewer</option>
          <option>Admin</option>
        </select>
        <button className="btn btn-primary" disabled={action.busy}>Create API key</button>
      </form>
      {created && (
        <Notice kind="success">
          Copy this key now; it will not be shown again: <code className="mono select-all">{created}</code>
          <div className="small">Use it as the <span className="mono">X-Api-Key</span> header.</div>
        </Notice>
      )}
      <div className="card">
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr><th>Name</th><th>Key prefix</th><th>Role</th><th className="num">Requests</th><th>Last used</th><th>Status</th><th /></tr>
            </thead>
            <tbody>
              {keys.data?.map((k) => (
                <tr key={k.id} className={k.revokedAt ? 'row-muted' : ''}>
                  <td>{k.name}</td>
                  <td className="mono">mpk_{k.prefix}_…</td>
                  <td>{k.role}</td>
                  <td className="num">{k.usageCount}</td>
                  <td className="small">{fmtDate(k.lastUsedAt)}</td>
                  <td>{k.revokedAt ? <span className="badge badge-bad">Revoked</span> : <span className="badge badge-good">Active</span>}</td>
                  <td className="row-actions">{!k.revokedAt && <button className="btn btn-sm" onClick={() => revoke(k)}>Revoke</button>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {keys.data?.length === 0 && <Empty>No API keys yet.</Empty>}
      </div>
    </>
  )
}

function Webhooks() {
  const hooks = useLoad(() => api.get<Webhook[]>('/api/webhooks'))
  const events = useLoad(() => api.get<string[]>('/api/webhooks/events'))
  const deliveries = useLoad(() => api.get<WebhookDelivery[]>('/api/webhooks/deliveries'))
  const [url, setUrl] = useState('')
  const [selected, setSelected] = useState<string[]>([])
  const [secret, setSecret] = useState<string | null>(null)
  const action = useAction()
  const create = async (e: FormEvent) => {
    e.preventDefault()
    const r = await action.run(() => api.post<{ secret: string }>('/api/webhooks', { url, events: selected.length ? selected : ['*'] }))
    if (r) { setSecret(r.secret); setUrl(''); hooks.reload() }
  }
  const act = async (fn: () => Promise<unknown>) => { await action.run(fn); hooks.reload(); deliveries.reload() }
  return (
    <>
      <ErrorBanner error={hooks.error || action.error} />
      <form className="card form" onSubmit={create}>
        <h3>Add webhook</h3>
        <Field label="Endpoint URL"><input type="url" value={url} onChange={(e) => setUrl(e.target.value)} required placeholder="https://your-app.example.com/hooks/whatsapp" /></Field>
        <Field label="Events" hint="None selected means all events">
          <div className="chips">
            {events.data?.map((ev) => (
              <label key={ev} className="chip">
                <input type="checkbox" checked={selected.includes(ev)} onChange={(e) => setSelected(e.target.checked ? [...selected, ev] : selected.filter((x) => x !== ev))} />
                {ev}
              </label>
            ))}
          </div>
        </Field>
        <div className="form-actions"><button className="btn btn-primary" disabled={action.busy}>Add webhook</button></div>
      </form>
      {secret && (
        <Notice kind="success">
          Signing secret (shown once): <code className="mono select-all">{secret}</code>
          <div className="small">Verify each request: X-MedhaPlus-Signature = "sha256=" + HMAC-SHA256(secret, raw body).</div>
        </Notice>
      )}
      <div className="card">
        <h3>Subscriptions</h3>
        {hooks.data?.length === 0 && <Empty>No webhooks yet.</Empty>}
        <ul className="plain-list">
          {hooks.data?.map((h) => (
            <li key={h.id} className="hook-row">
              <span className="mono">{h.url}</span>
              <span className="small muted">{h.events.join(', ')}</span>
              {!h.active && <span className="tag">paused</span>}
              <span className="row-actions">
                <button className="btn btn-sm" onClick={() => act(() => api.post(`/api/webhooks/${h.id}/test`))}>Send test</button>
                <button className="btn btn-sm" onClick={() => act(() => api.put(`/api/webhooks/${h.id}/active?active=${!h.active}`))}>{h.active ? 'Pause' : 'Resume'}</button>
                <button className="btn btn-sm" onClick={() => confirm('Delete webhook?') && act(() => api.del(`/api/webhooks/${h.id}`))}>Delete</button>
              </span>
            </li>
          ))}
        </ul>
      </div>
      <div className="card">
        <div className="card-head"><h3>Recent deliveries</h3><button className="btn btn-sm" onClick={deliveries.reload}>Refresh</button></div>
        {deliveries.data?.length === 0 ? <Empty>No deliveries yet.</Empty> : (
          <div className="table-wrap">
            <table className="table compact">
              <thead><tr><th>Event</th><th>Status</th><th className="num">Attempts</th><th>Response</th><th>Created</th></tr></thead>
              <tbody>
                {deliveries.data?.map((d) => (
                  <tr key={d.id}>
                    <td>{d.event}</td>
                    <td><StatusBadge status={d.status === 'Delivered' ? 'Delivered' : d.status === 'Failed' ? 'Failed' : 'Queued'} /></td>
                    <td className="num">{d.attempts}</td>
                    <td className="small">{d.lastStatusCode ?? ''} {d.lastError ?? ''}</td>
                    <td className="small">{fmtDate(d.createdAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </>
  )
}

function Users() {
  const users = useLoad(() => api.get<User[]>('/api/users'))
  const [email, setEmail] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [password, setPassword] = useState('')
  const [role, setRole] = useState('Operator')
  const action = useAction()
  const create = async (e: FormEvent) => {
    e.preventDefault()
    const ok = await action.run(() => api.post('/api/users', { email, displayName, password, role }))
    if (ok) { setEmail(''); setDisplayName(''); setPassword(''); users.reload() }
  }
  const toggle = async (u: User) => {
    await action.run(() => api.put(`/api/users/${u.id}`, { isActive: !u.isActive }))
    users.reload()
  }
  return (
    <>
      <ErrorBanner error={users.error || action.error} />
      <form className="card filters" onSubmit={create}>
        <input type="email" placeholder="Email" value={email} onChange={(e) => setEmail(e.target.value)} required />
        <input placeholder="Display name" value={displayName} onChange={(e) => setDisplayName(e.target.value)} required />
        <input type="password" placeholder="Password (8+ characters)" minLength={8} value={password} onChange={(e) => setPassword(e.target.value)} required />
        <select value={role} onChange={(e) => setRole(e.target.value)}>
          <option>Operator</option>
          <option>Viewer</option>
          <option>Admin</option>
        </select>
        <button className="btn btn-primary" disabled={action.busy}>Add user</button>
      </form>
      <div className="card">
        <p className="small muted">Admin: everything. Operator: manage contacts and send. Viewer: read-only.</p>
        <div className="table-wrap">
          <table className="table">
            <thead><tr><th>Name</th><th>Email</th><th>Role</th><th>Status</th><th /></tr></thead>
            <tbody>
              {users.data?.map((u) => (
                <tr key={u.id} className={u.isActive ? '' : 'row-muted'}>
                  <td>{u.displayName}</td>
                  <td>{u.email}</td>
                  <td>{u.role}</td>
                  <td>{u.isActive ? 'Active' : 'Disabled'}</td>
                  <td className="row-actions"><button className="btn btn-sm" onClick={() => toggle(u)}>{u.isActive ? 'Disable' : 'Enable'}</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </>
  )
}
