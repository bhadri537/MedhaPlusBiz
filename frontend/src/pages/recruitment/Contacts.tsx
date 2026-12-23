import { useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { api, qs } from '../../api'
import { useAuth } from '../../auth'
import { Empty, ErrorBanner, Field, Modal, Notice, Pager, StatusBadge, fmtDate, useAction, useLoad } from '../../components/ui'
import { RECRUITMENT_STATUSES, type Group, type ImportResult, type Paged, type RecruitmentChannel, type RecruitmentContact, type RecruitmentStatus } from '../../types'
import SendDialog from './SendDialog'

type BulkAction = 'Activate' | 'Deactivate' | 'Delete' | 'RecordConsent' | 'OptOut'
const statusLabel = (s: string) => (s === 'NotInterested' ? 'Not interested' : s)

const toInput = (c: RecruitmentContact) => ({
  name: c.name, email: c.email ?? null, countryCode: c.countryCode, mobile: c.mobile ?? null, city: c.city ?? null, status: c.status,
  isActive: c.isActive, consentGiven: c.consentGiven, consentSource: null as string | null,
})

export default function Contacts() {
  const { isAdmin } = useAuth()
  const [params, setParams] = useSearchParams()
  const invalidOnly = params.get('invalid') === '1'
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [status, setStatus] = useState('')
  const [emailStatus, setEmailStatus] = useState('')
  const [whatsAppStatus, setWhatsAppStatus] = useState('')
  const [active, setActive] = useState('')
  const [page, setPage] = useState(1)
  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [editing, setEditing] = useState<RecruitmentContact | 'new' | null>(null)
  const [importing, setImporting] = useState(false)
  const [sending, setSending] = useState<RecruitmentChannel[] | null>(null)
  const action = useAction()

  const filter = { search: query, status, emailStatus, whatsAppStatus, active, invalidOnly: invalidOnly || undefined }
  const list = useLoad(
    () => api.get<Paged<RecruitmentContact>>(`/api/recruitment/contacts${qs({ ...filter, page, pageSize: 25 })}`),
    [query, status, emailStatus, whatsAppStatus, active, invalidOnly, page],
  )
  const items = list.data?.items ?? []
  const filtered = <T,>(set: (v: T) => void) => (v: T) => {
    set(v)
    setPage(1)
  }

  const toggle = (ids: string[], on: boolean) =>
    setSelected((s) => {
      const n = new Set(s)
      ids.forEach((id) => (on ? n.add(id) : n.delete(id)))
      return n
    })

  const selectAll = async () => {
    const ids = await action.run(() => api.get<string[]>(`/api/recruitment/contacts/ids${qs(filter)}`))
    if (ids) setSelected(new Set(ids))
  }

  const bulk = async (ids: string[], what: BulkAction, question?: string) => {
    if (question && !confirm(question)) return
    let consentSource: string | null = null
    if (what === 'RecordConsent') {
      consentSource = prompt(`How did ${ids.length === 1 ? 'this contact' : `these ${ids.length} contacts`} agree to get recruitment messages? For example: "applied on the website".`)
      if (!consentSource?.trim()) return
    }
    const r = await action.run(() => api.post('/api/recruitment/contacts/bulk', { ids, action: what, consentSource }))
    if (r === undefined) return
    if (what === 'Delete') toggle(ids, false)
    list.reload()
  }

  const useSuggestion = async (c: RecruitmentContact, patch: { email?: string; mobile?: string }) => {
    await action.run(() => api.put(`/api/recruitment/contacts/${c.id}`, { ...toInput(c), ...patch }))
    list.reload()
  }

  const optIn = async (c: RecruitmentContact) => {
    if (!confirm(`Only opt ${c.name} back in if they asked to get messages again. Continue?`)) return
    await action.run(() => api.post(`/api/recruitment/contacts/${c.id}/opt-in`))
    list.reload()
  }

  const ids = [...selected]
  return (
    <>
      <ErrorBanner error={list.error || action.error} />
      <form
        className="filters"
        onSubmit={(e) => {
          e.preventDefault()
          setPage(1)
          setQuery(search)
        }}
      >
        <input aria-label="Search" placeholder="Name, city, email or mobile" value={search} onChange={(e) => setSearch(e.target.value)} />
        <select aria-label="Recruitment status" value={status} onChange={(e) => filtered(setStatus)(e.target.value)}>
          <option value="">Any status</option>
          {RECRUITMENT_STATUSES.map((s) => <option key={s} value={s}>{statusLabel(s)}</option>)}
        </select>
        <select aria-label="Email status" value={emailStatus} onChange={(e) => filtered(setEmailStatus)(e.target.value)}>
          <option value="">Email: any</option>
          {['Pending', 'Sent', 'Failed', 'Invalid'].map((s) => <option key={s} value={s}>Email: {s.toLowerCase()}</option>)}
        </select>
        <select aria-label="WhatsApp status" value={whatsAppStatus} onChange={(e) => filtered(setWhatsAppStatus)(e.target.value)}>
          <option value="">WhatsApp: any</option>
          {['Pending', 'LinkOpened', 'Sent', 'Failed', 'Invalid'].map((s) => <option key={s} value={s}>WhatsApp: {s === 'LinkOpened' ? 'link opened' : s.toLowerCase()}</option>)}
        </select>
        <select aria-label="Active" value={active} onChange={(e) => filtered(setActive)(e.target.value)}>
          <option value="">Active and inactive</option>
          <option value="true">Active</option>
          <option value="false">Inactive</option>
        </select>
        <button className="btn">Search</button>
        {isAdmin && (
          <>
            <button type="button" className="btn" onClick={() => setImporting(true)}>Import</button>
            <button type="button" className="btn btn-primary" onClick={() => setEditing('new')}>Add contact</button>
          </>
        )}
      </form>

      {invalidOnly && (
        <Notice kind="warn">
          <div>
            These contacts have an email address or mobile number that cannot be used. Correct it, or select the contacts and delete them.{' '}
            <button className="btn-link" onClick={() => setParams({ tab: 'contacts' })}>Show all contacts</button>
          </div>
        </Notice>
      )}

      {ids.length > 0 && isAdmin && (
        <div className="bulkbar">
          <strong>{ids.length} selected</strong>
          <button className="btn btn-sm btn-primary" onClick={() => setSending(['Email', 'WhatsApp'])}>Email and WhatsApp</button>
          <button className="btn btn-sm" onClick={() => setSending(['Email'])}>Email</button>
          <button className="btn btn-sm" onClick={() => setSending(['WhatsApp'])}>WhatsApp</button>
          <button className="btn btn-sm" onClick={() => bulk(ids, 'RecordConsent')}>Record consent</button>
          <button className="btn btn-sm" onClick={() => bulk(ids, 'Activate')}>Activate</button>
          <button className="btn btn-sm" onClick={() => bulk(ids, 'Deactivate')}>Deactivate</button>
          <button className="btn btn-sm btn-danger" onClick={() => bulk(ids, 'Delete', `Delete ${ids.length} contacts? This cannot be undone.`)}>Delete</button>
          {list.data && list.data.total > ids.length && <button className="btn btn-sm" onClick={selectAll}>Select all {list.data.total}</button>}
          <button className="btn btn-sm" onClick={() => setSelected(new Set())}>Clear</button>
        </div>
      )}

      <div className="card">
        {list.data && items.length === 0 ? (
          <Empty>No contacts found. Add one, or import a CSV or Excel file.</Empty>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  {isAdmin && (
                    <th className="check">
                      <input
                        type="checkbox"
                        aria-label="Select all on page"
                        checked={items.length > 0 && items.every((c) => selected.has(c.id))}
                        onChange={(e) => toggle(items.map((c) => c.id), e.target.checked)}
                      />
                    </th>
                  )}
                  <th>Name</th>
                  <th>Email</th>
                  <th>Mobile</th>
                  <th>Status</th>
                  <th>Consent</th>
                  {isAdmin && <th />}
                </tr>
              </thead>
              <tbody>
                {items.map((c) => (
                  <tr key={c.id} className={c.isActive && !c.optedOutAt ? '' : 'row-muted'}>
                    {isAdmin && (
                      <td className="check">
                        <input type="checkbox" aria-label={`Select ${c.name}`} checked={selected.has(c.id)} onChange={(e) => toggle([c.id], e.target.checked)} />
                      </td>
                    )}
                    <td>
                      {c.name}
                      <div className="small muted">{c.city}</div>
                    </td>
                    <td>
                      <Address
                        value={c.email} status={c.emailStatus} issue={c.emailIssue} suggestion={c.emailSuggestion} lastSent={c.lastEmailSentAt}
                        onFix={isAdmin ? (email) => useSuggestion(c, { email }) : undefined}
                      />
                    </td>
                    <td>
                      <Address
                        value={c.mobile && `${c.countryCode} ${c.mobile}`} status={c.whatsAppStatus} issue={c.phoneIssue} suggestion={c.phoneSuggestion}
                        lastSent={c.lastWhatsAppSentAt} onFix={isAdmin ? (mobile) => useSuggestion(c, { mobile }) : undefined}
                      />
                    </td>
                    <td>
                      <StatusBadge status={c.status} />
                      {!c.isActive && <div className="small">Inactive</div>}
                    </td>
                    <td>
                      {c.optedOutAt ? <span className="badge badge-bad">Opted out</span>
                        : c.consentGiven ? <span className="badge badge-good" title={c.consentSource ?? ''}>Yes</span>
                        : <span className="badge badge-warn">No</span>}
                    </td>
                    {isAdmin && (
                      <td>
                        <div className="row-actions">
                          <button className="btn btn-sm" onClick={() => setEditing(c)}>Edit</button>
                          <button className="btn btn-sm" onClick={() => setParams({ tab: 'history', contact: c.id })}>History</button>
                          {c.optedOutAt ? <button className="btn btn-sm" onClick={() => optIn(c)}>Opt in</button>
                            : <button className="btn btn-sm" onClick={() => bulk([c.id], 'OptOut', `Stop all messages to ${c.name}?`)}>Opt out</button>}
                          <button className="btn btn-sm btn-danger" onClick={() => bulk([c.id], 'Delete', `Delete ${c.name}? This cannot be undone.`)}>Delete</button>
                        </div>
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

      {editing && <ContactForm contact={editing === 'new' ? null : editing} onClose={() => setEditing(null)} onSaved={() => { setEditing(null); list.reload() }} />}
      {importing && <ImportDialog onClose={() => setImporting(false)} onDone={list.reload} />}
      {sending && <SendDialog contactIds={ids} channels={sending} onClose={() => setSending(null)} onSent={() => setSelected(new Set())} />}
    </>
  )
}

export function Address({ value, status, issue, suggestion, lastSent, onFix }: {
  value?: string | null
  status?: string | null
  issue?: string | null
  suggestion?: string | null
  lastSent?: string | null
  onFix?: (v: string) => void
}) {
  if (!value) return <span className="muted">—</span>
  return (
    <>
      <div className="small select-all">{value}</div>
      {status && <StatusBadge status={status} />} {lastSent && <span className="small muted">Sent {fmtDate(lastSent)}</span>}
      {issue && <div className="small muted">{issue}</div>}
      {suggestion && onFix && (
        <button className="btn btn-sm" onClick={() => onFix(suggestion)}>
          Change to {suggestion}
        </button>
      )}
    </>
  )
}

function ContactForm({ contact, onClose, onSaved }: { contact: RecruitmentContact | null; onClose: () => void; onSaved: () => void }) {
  const [f, setF] = useState(() =>
    contact ? toInput(contact)
      : { name: '', email: null, countryCode: '+91', mobile: null, city: null, status: 'New' as RecruitmentStatus, isActive: true, consentGiven: false, consentSource: null as string | null },
  )
  const { busy, error, run } = useAction()
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const ok = await run(() => (contact ? api.put(`/api/recruitment/contacts/${contact.id}`, f) : api.post('/api/recruitment/contacts', f)))
    if (ok !== undefined) onSaved()
  }
  return (
    <Modal title={contact ? 'Edit contact' : 'Add contact'} onClose={onClose}>
      <form className="form" onSubmit={submit}>
        <ErrorBanner error={error} />
        <Field label="Name">
          <input value={f.name} maxLength={200} required onChange={(e) => setF({ ...f, name: e.target.value })} />
        </Field>
        <Field label="Email" hint={contact?.emailIssue}>
          <input value={f.email ?? ''} inputMode="email" onChange={(e) => setF({ ...f, email: e.target.value })} />
        </Field>
        <div className="form-row">
          <Field label="Country code">
            <input value={f.countryCode} required pattern="\+?[0-9]{1,4}" title="For example +91" onChange={(e) => setF({ ...f, countryCode: e.target.value })} />
          </Field>
          <Field label="Mobile number" hint={contact?.phoneIssue}>
            <input value={f.mobile ?? ''} inputMode="tel" onChange={(e) => setF({ ...f, mobile: e.target.value })} />
          </Field>
        </div>
        <div className="form-row">
          <Field label="City">
            <input value={f.city ?? ''} maxLength={120} onChange={(e) => setF({ ...f, city: e.target.value })} />
          </Field>
          <Field label="Recruitment status">
            <select value={f.status} onChange={(e) => setF({ ...f, status: e.target.value as RecruitmentStatus })}>
              {RECRUITMENT_STATUSES.map((s) => <option key={s} value={s}>{statusLabel(s)}</option>)}
            </select>
          </Field>
        </div>
        <label className="checkbox">
          <input type="checkbox" checked={f.isActive} onChange={(e) => setF({ ...f, isActive: e.target.checked })} />
          Active
        </label>
        <label className="checkbox">
          <input type="checkbox" checked={f.consentGiven} onChange={(e) => setF({ ...f, consentGiven: e.target.checked })} />
          This person agreed to get recruitment messages from us
        </label>
        {f.consentGiven && !contact?.consentGiven && (
          <Field label="How did they agree? (optional)">
            <input value={f.consentSource ?? ''} placeholder="Applied on the website" onChange={(e) => setF({ ...f, consentSource: e.target.value })} />
          </Field>
        )}
        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose}>Cancel</button>
          <button className="btn btn-primary" disabled={busy}>Save</button>
        </div>
      </form>
    </Modal>
  )
}

function ImportDialog({ onClose, onDone }: { onClose: () => void; onDone: () => void }) {
  const groups = useLoad(() => api.get<Group[]>('/api/groups'))
  const [source, setSource] = useState<'file' | 'contacts'>('file')
  const [file, setFile] = useState<File | null>(null)
  const [groupId, setGroupId] = useState('')
  const [consent, setConsent] = useState(false)
  const [result, setResult] = useState<ImportResult | null>(null)
  const { busy, error, run } = useAction()

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const r = await run(() => {
      if (source === 'contacts') return api.post<ImportResult>('/api/recruitment/contacts/import-existing', { groupId: groupId || null })
      const form = new FormData()
      form.append('file', file!)
      form.append('consentGiven', String(consent))
      return api.upload<ImportResult>('/api/recruitment/contacts/import', form)
    })
    if (r) {
      setResult(r)
      onDone()
    }
  }

  return (
    <Modal title="Import tutor contacts" onClose={onClose}>
      <form className="form" onSubmit={submit}>
        <ErrorBanner error={error || groups.error} />
        <div className="radio-cards">
          <label className={source === 'file' ? 'active' : ''}>
            <input type="radio" name="source" checked={source === 'file'} onChange={() => setSource('file')} />
            From a CSV, Excel or phone contacts file
          </label>
          <label className={source === 'contacts' ? 'active' : ''}>
            <input type="radio" name="source" checked={source === 'contacts'} onChange={() => setSource('contacts')} />
            From the Contacts page
          </label>
        </div>
        {source === 'file' ? (
          <>
            <Field label="File" hint="Columns: Name, Email, Country Code, Mobile, City, Status, Consent">
              <input type="file" accept=".csv,.txt,.xlsx,.vcf" required onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
            </Field>
            <a className="small" href="/api/recruitment/contacts/import/sample">Download a sample CSV</a>
            <label className="checkbox">
              <input type="checkbox" checked={consent} onChange={(e) => setConsent(e.target.checked)} />
              Everyone in this file agreed to get recruitment messages (otherwise the Consent column is used)
            </label>
          </>
        ) : (
          <Field label="Which contacts?" hint="Consent and opt-outs are carried over">
            <select value={groupId} onChange={(e) => setGroupId(e.target.value)}>
              <option value="">All contacts</option>
              {groups.data?.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
            </select>
          </Field>
        )}
        {result && (
          <Notice kind={result.errors.length ? 'warn' : 'success'}>
            <div>
              {result.created} new, {result.updated} updated, {result.skipped} skipped.
              {result.errors.length > 0 && (
                <ul className="small">
                  {result.errors.slice(0, 10).map((er) => <li key={er}>{er}</li>)}
                  {result.errors.length > 10 && <li>…and {result.errors.length - 10} more</li>}
                </ul>
              )}
            </div>
          </Notice>
        )}
        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose}>{result ? 'Done' : 'Cancel'}</button>
          <button className="btn btn-primary" disabled={busy || (source === 'file' && !file)}>{busy ? 'Importing…' : 'Import'}</button>
        </div>
      </form>
    </Modal>
  )
}
