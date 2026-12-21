import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, download, qs } from '../api'
import { useAuth } from '../auth'
import { Empty, ErrorBanner, Field, Modal, Notice, PageHeader, Pager, useAction, useLoad } from '../components/ui'
import type { Contact, Group, ImportResult, Paged } from '../types'

export default function ContactsPage() {
  const { canWrite } = useAuth()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [groupId, setGroupId] = useState('')
  const [consent, setConsent] = useState('')
  const [page, setPage] = useState(1)
  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [editing, setEditing] = useState<Contact | 'new' | null>(null)
  const [importing, setImporting] = useState(false)
  const action = useAction()

  const groups = useLoad(() => api.get<Group[]>('/api/groups'))
  const list = useLoad(
    () => api.get<Paged<Contact>>(`/api/contacts${qs({ search: query, groupId, consent, page, pageSize: 25 })}`),
    [query, groupId, consent, page],
  )

  const toggle = (id: string) =>
    setSelected((s) => {
      const n = new Set(s)
      if (n.has(id)) n.delete(id)
      else n.add(id)
      return n
    })

  const addToGroup = async (gid: string) => {
    if (!gid) return
    await action.run(() => api.post(`/api/groups/${gid}/members`, { ids: [...selected] }))
    setSelected(new Set())
    list.reload()
    groups.reload()
  }

  const bulkDelete = async () => {
    if (!confirm(`Delete ${selected.size} contacts? This cannot be undone.`)) return
    await action.run(() => api.post('/api/contacts/bulk-delete', { ids: [...selected] }))
    setSelected(new Set())
    list.reload()
  }

  const optToggle = async (c: Contact) => {
    if (c.optedOutAt) {
      if (!confirm(`Only opt ${c.name} back in if they asked to receive messages again. Continue?`)) return
      await action.run(() => api.post(`/api/contacts/${c.id}/opt-in`))
    } else {
      await action.run(() => api.post(`/api/contacts/${c.id}/opt-out`, { reason: 'Marked by user' }))
    }
    list.reload()
  }

  const groupName = (id: string) => groups.data?.find((g) => g.id === id)?.name ?? ''

  return (
    <>
      <PageHeader
        title="Contacts"
        subtitle="Phone numbers and emails are encrypted at rest. Only contacts with recorded consent receive messages."
        actions={
          canWrite && (
            <>
              <button className="btn" onClick={() => download('/api/contacts/export?format=csv')}>
                Export CSV
              </button>
              <button className="btn" onClick={() => setImporting(true)}>
                Import
              </button>
              <button className="btn btn-primary" onClick={() => setEditing('new')}>
                Add contact
              </button>
            </>
          )
        }
      />
      <ErrorBanner error={list.error || action.error} />

      <form
        className="filters"
        onSubmit={(e) => {
          e.preventDefault()
          setPage(1)
          setQuery(search)
        }}
      >
        <input placeholder="Search name, city, tag or exact phone" value={search} onChange={(e) => setSearch(e.target.value)} />
        <select value={groupId} onChange={(e) => { setGroupId(e.target.value); setPage(1) }}>
          <option value="">All groups</option>
          {groups.data?.map((g) => (
            <option key={g.id} value={g.id}>
              {g.name}
            </option>
          ))}
        </select>
        <select value={consent} onChange={(e) => { setConsent(e.target.value); setPage(1) }}>
          <option value="">Any consent</option>
          <option value="true">Consent given</option>
          <option value="false">No consent</option>
        </select>
        <button className="btn">Search</button>
      </form>

      {selected.size > 0 && canWrite && (
        <div className="bulkbar">
          <strong>{selected.size} selected</strong>
          <button className="btn btn-sm btn-primary" onClick={() => navigate('/send', { state: { contactIds: [...selected] } })}>
            Message selected
          </button>
          <select defaultValue="" onChange={(e) => addToGroup(e.target.value)}>
            <option value="" disabled>
              Add to group…
            </option>
            {groups.data?.map((g) => (
              <option key={g.id} value={g.id}>
                {g.name}
              </option>
            ))}
          </select>
          <button className="btn btn-sm btn-danger" onClick={bulkDelete}>
            Delete
          </button>
          <button className="btn btn-sm" onClick={() => setSelected(new Set())}>
            Clear
          </button>
        </div>
      )}

      <div className="card">
        {list.data && list.data.items.length === 0 ? (
          <Empty>No contacts found. Import a CSV, Excel or vCard file to get started.</Empty>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  {canWrite && (
                    <th className="check">
                      <input
                        type="checkbox"
                        aria-label="Select all on page"
                        checked={!!list.data?.items.length && list.data.items.every((c) => selected.has(c.id))}
                        onChange={(e) => {
                          const ids = list.data?.items.map((c) => c.id) ?? []
                          setSelected((s) => {
                            const n = new Set(s)
                            ids.forEach((id) => (e.target.checked ? n.add(id) : n.delete(id)))
                            return n
                          })
                        }}
                      />
                    </th>
                  )}
                  <th>Name</th>
                  <th>Phone</th>
                  <th className="hide-sm">Email</th>
                  <th className="hide-sm">City</th>
                  <th className="hide-sm">Groups</th>
                  <th>Consent</th>
                  {canWrite && <th />}
                </tr>
              </thead>
              <tbody>
                {list.data?.items.map((c) => (
                  <tr key={c.id} className={c.optedOutAt ? 'row-muted' : ''}>
                    {canWrite && (
                      <td className="check">
                        <input type="checkbox" aria-label={`Select ${c.name}`} checked={selected.has(c.id)} onChange={() => toggle(c.id)} />
                      </td>
                    )}
                    <td>
                      <div>{c.name}</div>
                      <div className="tags">
                        {c.tags.map((t) => (
                          <span key={t} className="tag">
                            {t}
                          </span>
                        ))}
                      </div>
                    </td>
                    <td className="mono">{c.phone}</td>
                    <td className="hide-sm">{c.email ?? '—'}</td>
                    <td className="hide-sm">{c.city ?? '—'}</td>
                    <td className="hide-sm small">{c.groupIds.map(groupName).filter(Boolean).join(', ') || '—'}</td>
                    <td>
                      {c.optedOutAt ? (
                        <span className="badge badge-bad">Opted out</span>
                      ) : c.consentGiven ? (
                        <span className="badge badge-good">Yes</span>
                      ) : (
                        <span className="badge badge-warn">No</span>
                      )}
                    </td>
                    {canWrite && (
                      <td className="row-actions">
                        <button className="btn btn-sm" onClick={() => setEditing(c)}>
                          Edit
                        </button>
                        <button className="btn btn-sm" onClick={() => optToggle(c)}>
                          {c.optedOutAt ? 'Opt in' : 'Opt out'}
                        </button>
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

      {editing && (
        <ContactForm
          contact={editing === 'new' ? null : editing}
          groups={groups.data ?? []}
          onClose={() => setEditing(null)}
          onSaved={() => {
            setEditing(null)
            list.reload()
            groups.reload()
          }}
        />
      )}
      {importing && (
        <ImportDialog
          groups={groups.data ?? []}
          onClose={() => setImporting(false)}
          onDone={() => {
            list.reload()
            groups.reload()
          }}
        />
      )}
    </>
  )
}

function ContactForm({ contact, groups, onClose, onSaved }: { contact: Contact | null; groups: Group[]; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(contact?.name ?? '')
  const [phone, setPhone] = useState(contact?.phone ?? '')
  const [email, setEmail] = useState(contact?.email ?? '')
  const [city, setCity] = useState(contact?.city ?? '')
  const [tags, setTags] = useState(contact?.tags.join(', ') ?? '')
  const [consent, setConsent] = useState(contact?.consentGiven ?? false)
  const [groupIds, setGroupIds] = useState<string[]>(contact?.groupIds ?? [])
  const [attrs, setAttrs] = useState<[string, string][]>(Object.entries(contact?.attributes ?? {}))
  const { busy, error, run } = useAction()

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const body = {
      name, phone, email: email || null, city: city || null, consentGiven: consent, groupIds,
      tags: tags.split(',').map((t) => t.trim()).filter(Boolean),
      attributes: Object.fromEntries(attrs.filter(([k]) => k.trim())),
    }
    const ok = await run(() => (contact ? api.put(`/api/contacts/${contact.id}`, body) : api.post('/api/contacts', body)))
    if (ok !== undefined) onSaved()
  }

  return (
    <Modal title={contact ? 'Edit contact' : 'Add contact'} onClose={onClose}>
      <form onSubmit={submit} className="form">
        <ErrorBanner error={error} />
        <div className="form-row">
          <Field label="Name">
            <input value={name} onChange={(e) => setName(e.target.value)} required />
          </Field>
          <Field label="WhatsApp phone" hint="Include the country code, or the default country is assumed">
            <input value={phone} onChange={(e) => setPhone(e.target.value)} required />
          </Field>
        </div>
        <div className="form-row">
          <Field label="Email">
            <input type="email" value={email} onChange={(e) => setEmail(e.target.value)} />
          </Field>
          <Field label="City">
            <input value={city} onChange={(e) => setCity(e.target.value)} />
          </Field>
        </div>
        <Field label="Tags" hint="Comma separated">
          <input value={tags} onChange={(e) => setTags(e.target.value)} />
        </Field>
        <Field label="Custom fields" hint="Each becomes a placeholder, e.g. {Company}">
          <div className="kv-list">
            {attrs.map(([k, v], i) => (
              <div key={i} className="kv-row">
                <input placeholder="Field" value={k} onChange={(e) => setAttrs(attrs.map((a, j) => (j === i ? [e.target.value, a[1]] : a)))} />
                <input placeholder="Value" value={v} onChange={(e) => setAttrs(attrs.map((a, j) => (j === i ? [a[0], e.target.value] : a)))} />
                <button type="button" className="btn btn-sm" onClick={() => setAttrs(attrs.filter((_, j) => j !== i))}>
                  Remove
                </button>
              </div>
            ))}
            <button type="button" className="btn btn-sm" onClick={() => setAttrs([...attrs, ['', '']])}>
              Add field
            </button>
          </div>
        </Field>
        <Field label="Groups">
          <div className="chips">
            {groups.map((g) => (
              <label key={g.id} className="chip">
                <input
                  type="checkbox"
                  checked={groupIds.includes(g.id)}
                  onChange={(e) => setGroupIds(e.target.checked ? [...groupIds, g.id] : groupIds.filter((x) => x !== g.id))}
                />
                {g.name}
              </label>
            ))}
          </div>
        </Field>
        <label className="checkbox">
          <input type="checkbox" checked={consent} onChange={(e) => setConsent(e.target.checked)} />
          This contact has agreed to receive WhatsApp messages from us
        </label>
        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose}>
            Cancel
          </button>
          <button className="btn btn-primary" disabled={busy}>
            Save
          </button>
        </div>
      </form>
    </Modal>
  )
}

function ImportDialog({ groups, onClose, onDone }: { groups: Group[]; onClose: () => void; onDone: () => void }) {
  const [file, setFile] = useState<File | null>(null)
  const [groupId, setGroupId] = useState('')
  const [consent, setConsent] = useState(false)
  const [tags, setTags] = useState('')
  const [result, setResult] = useState<ImportResult | null>(null)
  const { busy, error, run } = useAction()

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (!file) return
    const form = new FormData()
    form.append('file', file)
    if (groupId) form.append('groupId', groupId)
    form.append('consentGiven', String(consent))
    if (tags) form.append('tags', tags)
    const r = await run(() => api.upload<ImportResult>('/api/contacts/import', form))
    if (r) {
      setResult(r)
      onDone()
    }
  }

  return (
    <Modal title="Import contacts" onClose={onClose}>
      <form onSubmit={submit} className="form">
        <p className="muted">
          Upload a CSV, Excel (.xlsx) or vCard (.vcf) file exported from your phone. Columns named Name, Phone, Email and City are detected
          automatically; any other column (for example Company) becomes a placeholder such as {'{Company}'}.{' '}
          <a href="/api/contacts/import/sample">Download a sample CSV</a>.
        </p>
        <ErrorBanner error={error} />
        <Field label="File">
          <input type="file" accept=".csv,.xlsx,.vcf,.txt" onChange={(e) => setFile(e.target.files?.[0] ?? null)} required />
        </Field>
        <div className="form-row">
          <Field label="Add to group (optional)">
            <select value={groupId} onChange={(e) => setGroupId(e.target.value)}>
              <option value="">None</option>
              {groups.map((g) => (
                <option key={g.id} value={g.id}>
                  {g.name}
                </option>
              ))}
            </select>
          </Field>
          <Field label="Tags (optional)">
            <input value={tags} onChange={(e) => setTags(e.target.value)} placeholder="e.g. expo-2026" />
          </Field>
        </div>
        <label className="checkbox">
          <input type="checkbox" checked={consent} onChange={(e) => setConsent(e.target.checked)} />
          Everyone in this file agreed to receive WhatsApp messages (otherwise a "Consent" column with yes/no is used)
        </label>
        {result && (
          <Notice kind="success">
            Imported: {result.created} new, {result.updated} updated, {result.skipped} skipped.
            {result.errors.length > 0 && (
              <ul className="small">
                {result.errors.slice(0, 10).map((er) => (
                  <li key={er}>{er}</li>
                ))}
                {result.errors.length > 10 && <li>…and {result.errors.length - 10} more</li>}
              </ul>
            )}
          </Notice>
        )}
        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose}>
            {result ? 'Done' : 'Cancel'}
          </button>
          <button className="btn btn-primary" disabled={busy || !file}>
            {busy ? 'Importing…' : 'Import'}
          </button>
        </div>
      </form>
    </Modal>
  )
}
