import { useState, type FormEvent } from 'react'
import { api, download, qs } from '../api'
import { useAuth } from '../auth'
import { Empty, ErrorBanner, Field, Modal, Notice, PageHeader, Pager, fmtDate, useAction, useLoad } from '../components/ui'
import type { Channel, ChannelMessage, Paged } from '../types'

export default function ChannelsPage() {
  const { canWrite } = useAuth()
  const channels = useLoad(() => api.get<Channel[]>('/api/channels'))
  const categories = useLoad(() => api.get<string[]>('/api/channels/categories'))
  const [channelId, setChannelId] = useState('')
  const [keyword, setKeyword] = useState('')
  const [query, setQuery] = useState('')
  const [category, setCategory] = useState('')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [page, setPage] = useState(1)
  const [importFor, setImportFor] = useState<Channel | null>(null)
  const [editing, setEditing] = useState<Channel | 'new' | null>(null)
  const filter = { channelId, keyword: query, category, from: from || undefined, to: to ? `${to}T23:59:59` : undefined }
  const messages = useLoad(
    () => api.get<Paged<ChannelMessage>>(`/api/channels/messages${qs({ ...filter, page, pageSize: 25 })}`),
    [channelId, query, category, from, to, page],
  )
  const action = useAction()

  const setMsgCategory = async (m: ChannelMessage, c: string) => {
    await action.run(() => api.put(`/api/channels/messages/${m.id}/category`, { category: c }))
    messages.reload()
  }

  return (
    <>
      <PageHeader
        title="Channel reader"
        subtitle="Structured data from WhatsApp channels you follow, imported from exports you are authorised to make. No scraping."
        actions={canWrite && <button className="btn btn-primary" onClick={() => setEditing('new')}>Add channel</button>}
      />
      <ErrorBanner error={channels.error || messages.error || action.error} />
      <Notice>
        WhatsApp has no official API for reading channels you follow. Add each channel here, then import its content from a WhatsApp "Export chat"
        .txt file, or from a JSON or CSV file with date, author and text columns. Links, images and attachments are extracted automatically and each
        message is categorised by keyword rules.
      </Notice>

      <div className="cards-grid">
        {channels.data?.map((c) => (
          <div key={c.id} className={`card channel-card ${channelId === c.id ? 'selected' : ''}`}>
            <div className="card-head">
              <h3>{c.name}</h3>
              {!c.isMonitored && <span className="tag">paused</span>}
            </div>
            <p className="muted small">{c.description}</p>
            <p className="small">
              {c.messageCount} messages · last import {fmtDate(c.lastImportedAt)}
            </p>
            <div className="row-actions">
              <button className="btn btn-sm" onClick={() => { setChannelId(channelId === c.id ? '' : c.id); setPage(1) }}>
                {channelId === c.id ? 'Show all' : 'Filter'}
              </button>
              {canWrite && (
                <>
                  <button className="btn btn-sm btn-primary" onClick={() => setImportFor(c)}>Import</button>
                  <button className="btn btn-sm" onClick={() => setEditing(c)}>Edit</button>
                </>
              )}
            </div>
          </div>
        ))}
      </div>

      <form className="filters" onSubmit={(e) => { e.preventDefault(); setQuery(keyword); setPage(1) }}>
        <select value={channelId} onChange={(e) => { setChannelId(e.target.value); setPage(1) }}>
          <option value="">All channels</option>
          {channels.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
        </select>
        <input placeholder="Keyword" value={keyword} onChange={(e) => setKeyword(e.target.value)} />
        <select value={category} onChange={(e) => { setCategory(e.target.value); setPage(1) }}>
          <option value="">All categories</option>
          {categories.data?.map((c) => <option key={c}>{c}</option>)}
        </select>
        <input type="date" aria-label="From" value={from} onChange={(e) => setFrom(e.target.value)} />
        <input type="date" aria-label="To" value={to} onChange={(e) => setTo(e.target.value)} />
        <button className="btn">Apply</button>
        <button type="button" className="btn" onClick={() => download(`/api/channels/messages/export${qs({ ...filter, format: 'json' })}`)}>Export JSON</button>
        <button type="button" className="btn" onClick={() => download(`/api/channels/messages/export${qs({ ...filter, format: 'csv' })}`)}>Export CSV</button>
      </form>

      <div className="card">
        {messages.data?.items.length === 0 ? (
          <Empty>No channel messages match these filters.</Empty>
        ) : (
          <ul className="feed">
            {messages.data?.items.map((m) => (
              <li key={m.id}>
                <div className="feed-meta">
                  <strong>{m.channel}</strong>
                  <span className="muted small">{fmtDate(m.postedAt)}</span>
                  {canWrite ? (
                    <select className="select-sm" value={m.category} onChange={(e) => setMsgCategory(m, e.target.value)} aria-label="Category">
                      {[...new Set([m.category, ...(categories.data ?? [])])].map((c) => <option key={c}>{c}</option>)}
                    </select>
                  ) : (
                    <span className="tag">{m.category}</span>
                  )}
                </div>
                <div className="pre-wrap">{m.text || <span className="muted">(no text)</span>}</div>
                {(m.links.length > 0 || m.attachments.length > 0) && (
                  <div className="feed-extras small">
                    {m.links.map((l) => (
                      <a key={l} href={l} target="_blank" rel="noreferrer noopener">{l}</a>
                    ))}
                    {m.attachments.map((a) => (
                      <span key={a} className="tag">{m.images.includes(a) ? 'Image' : 'File'}: {a}</span>
                    ))}
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}
        {messages.data && <Pager page={messages.data.page} pageSize={messages.data.pageSize} total={messages.data.total} onPage={setPage} />}
      </div>

      {importFor && (
        <ImportChannel
          channel={importFor}
          onClose={() => setImportFor(null)}
          onDone={() => { channels.reload(); messages.reload(); categories.reload() }}
        />
      )}
      {editing && (
        <ChannelForm
          channel={editing === 'new' ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={() => { setEditing(null); channels.reload() }}
        />
      )}
    </>
  )
}

function ImportChannel({ channel, onClose, onDone }: { channel: Channel; onClose: () => void; onDone: () => void }) {
  const [file, setFile] = useState<File | null>(null)
  const [dayFirst, setDayFirst] = useState(true)
  const [result, setResult] = useState<{ imported: number; duplicates: number; total: number } | null>(null)
  const { busy, error, run } = useAction()
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (!file) return
    const form = new FormData()
    form.append('file', file)
    form.append('dayFirst', String(dayFirst))
    const r = await run(() => api.upload<{ imported: number; duplicates: number; total: number }>(`/api/channels/${channel.id}/import`, form))
    if (r) { setResult(r); onDone() }
  }
  return (
    <Modal title={`Import into ${channel.name}`} onClose={onClose}>
      <form className="form" onSubmit={submit}>
        <ErrorBanner error={error} />
        <Field label="Export file" hint=".txt (WhatsApp Export chat), .json or .csv">
          <input type="file" accept=".txt,.json,.csv" onChange={(e) => setFile(e.target.files?.[0] ?? null)} required />
        </Field>
        <label className="checkbox">
          <input type="checkbox" checked={dayFirst} onChange={(e) => setDayFirst(e.target.checked)} />
          Dates are day first (31/12/2026) when it cannot be detected
        </label>
        {result && (
          <Notice kind="success">
            {result.imported} new messages imported, {result.duplicates} duplicates ignored ({result.total} in file).
          </Notice>
        )}
        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose}>{result ? 'Done' : 'Cancel'}</button>
          <button className="btn btn-primary" disabled={busy || !file}>{busy ? 'Importing…' : 'Import'}</button>
        </div>
      </form>
    </Modal>
  )
}

function ChannelForm({ channel, onClose, onSaved }: { channel: Channel | null; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(channel?.name ?? '')
  const [description, setDescription] = useState(channel?.description ?? '')
  const [url, setUrl] = useState(channel?.url ?? '')
  const [monitored, setMonitored] = useState(channel?.isMonitored ?? true)
  const { busy, error, run } = useAction()
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const body = { name, description, url: url || null, isMonitored: monitored }
    const ok = await run(() => (channel ? api.put(`/api/channels/${channel.id}`, body) : api.post('/api/channels', body)))
    if (ok !== undefined) onSaved()
  }
  const del = async () => {
    if (!channel || !confirm(`Delete ${channel.name} and all its imported messages?`)) return
    await run(() => api.del(`/api/channels/${channel.id}`))
    onSaved()
  }
  return (
    <Modal title={channel ? 'Edit channel' : 'Add channel'} onClose={onClose}>
      <form className="form" onSubmit={submit}>
        <ErrorBanner error={error} />
        <Field label="Channel name"><input value={name} onChange={(e) => setName(e.target.value)} required /></Field>
        <Field label="Description"><input value={description} onChange={(e) => setDescription(e.target.value)} /></Field>
        <Field label="Channel link (optional)"><input value={url} onChange={(e) => setUrl(e.target.value)} placeholder="https://whatsapp.com/channel/…" /></Field>
        <label className="checkbox">
          <input type="checkbox" checked={monitored} onChange={(e) => setMonitored(e.target.checked)} /> Monitor this channel
        </label>
        <div className="form-actions">
          {channel && <button type="button" className="btn btn-danger" onClick={del}>Delete</button>}
          <button type="button" className="btn" onClick={onClose}>Cancel</button>
          <button className="btn btn-primary" disabled={busy}>Save</button>
        </div>
      </form>
    </Modal>
  )
}
