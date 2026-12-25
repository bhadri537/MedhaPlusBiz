import { useState } from 'react'
import { api, qs } from '../api'
import type { ForwardSource, ForwardableMessage, Paged } from '../types'
import { isPicture } from './picture'
import { Empty, ErrorBanner, Modal, Notice, Pager, fmtDate, useLoad } from './ui'
import { WhatsAppText } from './whatsappText'

const SOURCES: Record<ForwardSource, { label: string; empty: string }> = {
  Sent: { label: 'Sent', empty: 'No sent WhatsApp messages found.' },
  Received: { label: 'Received', empty: 'No received messages found. They arrive only when the WhatsApp Cloud API webhook is set up.' },
  Channel: { label: 'Channels', empty: 'No channel messages found. Import a channel export on the Channels page.' },
}
const PAGE_SIZE = 20

/** Lets the user choose one earlier WhatsApp message to send again. */
export function ForwardPicker({ replaces, onClose, onPick }: { replaces: boolean; onClose: () => void; onPick: (m: ForwardableMessage) => void }) {
  const [source, setSource] = useState<ForwardSource>('Sent')
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [page, setPage] = useState(1)
  const [picked, setPicked] = useState<ForwardableMessage | null>(null)
  const list = useLoad(() => api.get<Paged<ForwardableMessage>>(`/api/messages/forwardable${qs({ source, search: query, page, pageSize: PAGE_SIZE })}`), [source, query, page])
  const show = (next: { source?: ForwardSource; query?: string; page?: number }) => {
    setSource(next.source ?? source)
    setQuery(next.query ?? query)
    setPage(next.page ?? 1)
    setPicked(null)
  }

  return (
    <Modal title="Forward a message" onClose={onClose} wide movable>
      <div className="tabs" role="tablist">
        {(Object.keys(SOURCES) as ForwardSource[]).map((s) => (
          <button key={s} type="button" role="tab" aria-selected={source === s} className={source === s ? 'active' : ''} onClick={() => show({ source: s })}>
            {SOURCES[s].label}
          </button>
        ))}
      </div>
      <form className="filters" onSubmit={(e) => { e.preventDefault(); show({ query: search }) }}>
        <input type="search" aria-label="Search messages" placeholder="Search name or text" value={search} onChange={(e) => setSearch(e.target.value)} />
        <button className="btn">Search</button>
      </form>
      <ErrorBanner error={list.error} />
      <div className="picker">
        {!list.loading && list.data?.items.map((m) => {
          const text = m.body.replaceAll('{{', '{').replaceAll('}}', '}')
          const usable = !!m.body.trim() || !!m.mediaUrl
          return (
            <label key={m.id} className="picker-row forward-row">
              <input type="radio" name="forward" aria-label={`${m.from}: ${text}`} disabled={!usable} checked={picked?.id === m.id} onChange={() => setPicked(m)} />
              {isPicture(m.mediaUrl) && <img src={m.mediaUrl!} alt="" />}
              <span className="forward-text">
                <span className="muted small">
                  {m.from} · {fmtDate(m.date)}
                </span>
                <span className="forward-body">
                  <WhatsAppText text={text} />
                </span>
                {m.mediaUrl && !isPicture(m.mediaUrl) && <span className="muted small">📎 {m.mediaUrl.split('/').pop()}</span>}
                {m.missingMedia && (
                  <span className="muted small">{usable ? `The ${m.missingMedia} is not stored here, so only the text is forwarded.` : `This ${m.missingMedia} is not stored here, so it can't be forwarded.`}</span>
                )}
              </span>
            </label>
          )
        })}
        {list.loading && <Empty>Loading…</Empty>}
        {!list.loading && list.data?.items.length === 0 && <Empty>{SOURCES[source].empty}</Empty>}
      </div>
      {list.data && list.data.total > PAGE_SIZE && <Pager page={page} pageSize={PAGE_SIZE} total={list.data.total} onPage={(p) => show({ page: p })} />}
      {replaces && picked && <Notice kind="warn">This replaces the message and attachment that are on the page now.</Notice>}
      <div className="form-actions">
        <button type="button" className="btn" onClick={onClose}>
          Cancel
        </button>
        <button type="button" className="btn btn-primary" disabled={!picked} onClick={() => picked && onPick(picked)}>
          Forward this message
        </button>
      </div>
    </Modal>
  )
}
