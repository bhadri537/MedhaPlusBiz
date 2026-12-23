import { useState, type FormEvent, type ReactNode } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, download, qs } from '../api'
import { useAuth } from '../auth'
import { Empty, ErrorBanner, Field, Modal, Notice, PageHeader, Pager, StatusBadge, fmtDate, fmtDay, useAction, useLoad } from '../components/ui'
import type { Contact, ContactFields, Group, ImportResult, Paged, VerifyResult } from '../types'

const COLUMNS: { key: string; label: string; render: (c: Contact) => ReactNode }[] = [
  {
    key: 'email', label: 'Email',
    render: (c) => (
      <>
        {c.email ?? '—'}
        {c.emailIssue && (
          <div className="issue">
            {c.emailIssue}
            {c.emailSuggestion && <>. Did you mean {c.emailSuggestion}?</>}
          </div>
        )}
      </>
    ),
  },
  { key: 'city', label: 'City', render: (c) => c.city ?? '—' },
  { key: 'state', label: 'State', render: (c) => c.state ?? '—' },
  { key: 'class', label: 'Class / degree', render: (c) => [c.schoolClass, c.degreeClass].filter(Boolean).join(', ') || '—' },
  { key: 'subject', label: 'Subject', render: (c) => c.subject ?? '—' },
  { key: 'groups', label: 'Groups', render: () => null },
  { key: 'pincode', label: 'Pincode', render: (c) => c.pincode ?? '—' },
  { key: 'address', label: 'Address', render: (c) => c.address ?? '—' },
  { key: 'fatherName', label: "Father's name", render: (c) => c.fatherName ?? '—' },
  { key: 'dateOfBirth', label: 'Date of birth', render: (c) => c.dateOfBirth ?? '—' },
  { key: 'gender', label: 'Gender', render: (c) => c.gender ?? '—' },
  { key: 'consentAt', label: 'Consent date', render: (c) => fmtDay(c.consentAt) },
  { key: 'optedOutAt', label: 'Opted out on', render: (c) => fmtDay(c.optedOutAt) },
]
// Custom fields are shown as "custom:<Field>". Company comes from imports and the app's own CSV export.
const DEFAULT_COLUMNS = ['email', 'city', 'custom:Company', 'class', 'subject', 'groups', 'consentAt']
/** Default columns added after people could save their own choice. Each is shown to them once. */
const LATER_DEFAULTS = ['custom:Company', 'consentAt']
const COLUMNS_KEY = 'medhaplus.contactColumns'
const SEEN_KEY = 'medhaplus.contactColumnsSeen'

function readList(key: string): string[] | null {
  try {
    const v: unknown = JSON.parse(localStorage.getItem(key) ?? 'null')
    return Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string') : null
  } catch {
    return null
  }
}

function saveColumns(columns: string[]) {
  localStorage.setItem(COLUMNS_KEY, JSON.stringify(columns))
  localStorage.setItem(SEEN_KEY, JSON.stringify(LATER_DEFAULTS))
}

function savedColumns(): string[] {
  const saved = readList(COLUMNS_KEY)
  if (!saved) return DEFAULT_COLUMNS
  const seen = readList(SEEN_KEY) ?? []
  const added = LATER_DEFAULTS.filter((k) => !seen.includes(k) && !saved.includes(k))
  if (added.length === 0) return saved
  const next = [...saved, ...added]
  saveColumns(next)
  return next
}

/** "KeySkills" is shown as "Key Skills". */
const fieldLabel = (key: string) => key.replace(/([a-z])([A-Z0-9])/g, '$1 $2')

export default function ContactsPage() {
  const { canWrite, isAdmin } = useAuth()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [groupId, setGroupId] = useState('')
  const [consent, setConsent] = useState('')
  const [status, setStatus] = useState('')
  const [city, setCity] = useState('')
  const [subject, setSubject] = useState('')
  const [classOrDegree, setClassOrDegree] = useState('')
  const [columns, setColumns] = useState(savedColumns)
  const [verifyResult, setVerifyResult] = useState<VerifyResult | null>(null)
  const [page, setPage] = useState(1)
  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [editing, setEditing] = useState<Contact | 'new' | null>(null)
  const [importing, setImporting] = useState(false)
  const action = useAction()

  const groups = useLoad(() => api.get<Group[]>('/api/groups'))
  const fields = useLoad(() => api.get<ContactFields>('/api/contacts/fields'))
  const list = useLoad(
    () => api.get<Paged<Contact>>(`/api/contacts${qs({ search: query, groupId, consent, city, subject, classOrDegree, page, pageSize: 25, ...(status === 'issues' ? { issues: true } : { status }) })}`),
    [query, groupId, consent, status, city, subject, classOrDegree, page],
  )

  const toggle = (id: string) =>
    setSelected((s) => {
      const n = new Set(s)
      if (n.has(id)) n.delete(id)
      else n.add(id)
      return n
    })

  const reload = () => {
    list.reload()
    groups.reload()
    fields.reload()
  }

  const toggleColumn = (key: string) => {
    const next = columns.includes(key) ? columns.filter((k) => k !== key) : [...columns, key]
    setColumns(next)
    saveColumns(next)
  }

  const verify = async (ids: string[]) => {
    setVerifyResult(null)
    const r = await action.run(() => api.post<VerifyResult>('/api/contacts/verify', { ids }))
    if (r) {
      setVerifyResult(r)
      setSelected(new Set())
    }
    reload()
  }

  const returnToReview = async (id: string) => {
    setVerifyResult(null)
    await action.run(() => api.post('/api/contacts/return-to-review', { ids: [id] }))
    reload()
  }

  const addToGroup = async (gid: string) => {
    if (!gid) return
    await action.run(() => api.post(`/api/groups/${gid}/members`, { ids: [...selected] }))
    setSelected(new Set())
    reload()
  }

  const bulkDelete = async () => {
    if (!confirm(`Delete ${selected.size} contacts? This cannot be undone.`)) return
    await action.run(() => api.post('/api/contacts/bulk-delete', { ids: [...selected] }))
    setSelected(new Set())
    reload()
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

  const shown = [
    ...COLUMNS.filter((c) => columns.includes(c.key)),
    ...(fields.data?.customFields ?? [])
      .filter((k) => columns.includes(`custom:${k}`))
      .map((k) => ({ key: `custom:${k}`, label: fieldLabel(k), render: (c: Contact): ReactNode => c.attributes[k] ?? '—' })),
  ]
  const filter = (label: string, all: string, value: string, set: (v: string) => void, options: string[] = []) => (
    <select aria-label={label} value={value} onChange={(e) => { set(e.target.value); setPage(1) }}>
      <option value="">{all}</option>
      {options.map((o) => (
        <option key={o}>{o}</option>
      ))}
    </select>
  )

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
      {verifyResult && (
        <Notice kind={verifyResult.failed.length ? 'warn' : 'success'}>
          <div>
            {verifyResult.verified} verified.
            {verifyResult.failed.length > 0 && ` ${verifyResult.failed.length} still in review because a check failed:`}
          </div>
          {verifyResult.failed.length > 0 && (
            <ul className="small">
              {verifyResult.failed.slice(0, 10).map((f) => (
                <li key={f.id}>
                  {f.name}: {f.reason}
                </li>
              ))}
              {verifyResult.failed.length > 10 && <li>…and {verifyResult.failed.length - 10} more</li>}
            </ul>
          )}
        </Notice>
      )}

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
        <select aria-label="Status" value={status} onChange={(e) => { setStatus(e.target.value); setPage(1) }}>
          <option value="">Any status</option>
          <option value="InReview">In review{fields.data ? ` (${fields.data.inReview})` : ''}</option>
          <option value="Verified">Verified</option>
          <option value="issues">Invalid phone or email{fields.data ? ` (${fields.data.withIssues})` : ''}</option>
        </select>
        {filter('City', 'All cities', city, setCity, fields.data?.cities)}
        {filter('Class or degree', 'All classes', classOrDegree, setClassOrDegree, fields.data?.classes)}
        {filter('Subject', 'All subjects', subject, setSubject, fields.data?.subjects)}
        <button className="btn">Search</button>
        <details className="columns-menu">
          <summary className="btn">Columns</summary>
          <div className="menu">
            {[...COLUMNS, ...(fields.data?.customFields ?? []).map((k) => ({ key: `custom:${k}`, label: fieldLabel(k) }))].map((c) => (
              <label key={c.key} className="checkbox">
                <input type="checkbox" checked={columns.includes(c.key)} onChange={() => toggleColumn(c.key)} />
                {c.label}
              </label>
            ))}
          </div>
        </details>
      </form>

      {selected.size > 0 && canWrite && (
        <div className="bulkbar">
          <strong>{selected.size} selected</strong>
          <button className="btn btn-sm btn-primary" onClick={() => navigate('/send', { state: { contactIds: [...selected] } })}>
            Message selected
          </button>
          {isAdmin && (
            <button className="btn btn-sm" disabled={action.busy} onClick={() => verify([...selected])}>
              Mark verified
            </button>
          )}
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
                  <th>Status</th>
                  {shown.map((col) => (
                    <th key={col.key} className="hide-sm">
                      {col.label}
                    </th>
                  ))}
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
                    <td>
                      <span className="mono">{c.phone}</span>
                      {c.phoneIssue && <div className="issue">{c.phoneIssue}</div>}
                    </td>
                    <td>
                      <StatusBadge status={c.status} />
                      {c.verifiedAt && (
                        <div className="muted small" title={`Verified by ${c.verifiedBy ?? 'unknown'}`}>
                          {fmtDate(c.verifiedAt)}
                        </div>
                      )}
                    </td>
                    {shown.map((col) => (
                      <td key={col.key} className="hide-sm wrap">
                        {col.key === 'groups' ? c.groupIds.map(groupName).filter(Boolean).join(', ') || '—' : col.render(c)}
                      </td>
                    ))}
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
                        {isAdmin &&
                          (c.status === 'Verified' ? (
                            <button className="btn btn-sm" onClick={() => returnToReview(c.id)}>
                              Back to review
                            </button>
                          ) : (
                            <button className="btn btn-sm btn-primary" disabled={action.busy} onClick={() => verify([c.id])}>
                              Verify
                            </button>
                          ))}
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
            reload()
          }}
        />
      )}
      {importing && (
        <ImportDialog
          groups={groups.data ?? []}
          onClose={() => setImporting(false)}
          onDone={() => {
            reload()
          }}
        />
      )}
    </>
  )
}

export function ContactForm({ contact, groups, onClose, onSaved }: { contact: Contact | null; groups: Group[]; onClose: () => void; onSaved: (saved: Contact) => void }) {
  const [name, setName] = useState(contact?.name ?? '')
  const [phone, setPhone] = useState(contact?.phone ?? '')
  const [email, setEmail] = useState(contact?.email ?? '')
  const [city, setCity] = useState(contact?.city ?? '')
  const [profile, setProfile] = useState({
    state: contact?.state ?? '', pincode: contact?.pincode ?? '', address: contact?.address ?? '', schoolClass: contact?.schoolClass ?? '',
    degreeClass: contact?.degreeClass ?? '', subject: contact?.subject ?? '', fatherName: contact?.fatherName ?? '',
    dateOfBirth: contact?.dateOfBirth ?? '', gender: contact?.gender ?? '',
  })
  const input = (key: keyof typeof profile, label: string, hint?: string, type = 'text') => (
    <Field label={label} hint={hint}>
      <input type={type} value={profile[key]} onChange={(e) => setProfile({ ...profile, [key]: e.target.value })} />
    </Field>
  )
  const [tags, setTags] = useState(contact?.tags.join(', ') ?? '')
  const [consent, setConsent] = useState(contact?.consentGiven ?? true)
  const [groupIds, setGroupIds] = useState<string[]>(contact?.groupIds ?? [])
  const [attrs, setAttrs] = useState<[string, string][]>(Object.entries(contact?.attributes ?? {}))
  const { busy, error, run } = useAction()

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const body = {
      ...Object.fromEntries(Object.entries(profile).map(([k, v]) => [k, v || null])),
      name, phone, email: email || null, city: city || null, consentGiven: consent, groupIds,
      tags: tags.split(',').map((t) => t.trim()).filter(Boolean),
      attributes: Object.fromEntries(attrs.filter(([k]) => k.trim())),
    }
    const saved = await run(() => (contact ? api.put<Contact>(`/api/contacts/${contact.id}`, body) : api.post<Contact>('/api/contacts', body)))
    if (saved) onSaved(saved)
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
        <div className="form-row">
          {input('state', 'State')}
          {input('pincode', 'Pincode')}
        </div>
        <div className="form-row">
          {input('schoolClass', 'School class', '1 to 12')}
          {input('degreeClass', 'Degree class', 'For example B.Com')}
          {input('subject', 'Subject')}
        </div>
        <div className="form-row">
          {input('fatherName', "Father's name")}
          {input('dateOfBirth', 'Date of birth', undefined, 'date')}
          {input('gender', 'Gender')}
        </div>
        {input('address', 'Address')}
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
        <div className="field">
          <span className="field-label">Groups</span>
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
        </div>
        <label className="checkbox">
          <input type="checkbox" checked={consent} onChange={(e) => setConsent(e.target.checked)} />
          This contact has agreed to receive messages from us by WhatsApp and email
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
  const [consent, setConsent] = useState(true)
  const [tags, setTags] = useState('')
  const [updateGroups, setUpdateGroups] = useState(true)
  const [result, setResult] = useState<ImportResult | null>(null)
  const { busy, error, run } = useAction()

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (!file) return
    const form = new FormData()
    form.append('file', file)
    if (groupId) form.append('groupId', groupId)
    form.append('consentGiven', String(consent))
    form.append('updateGroups', String(updateGroups))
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
          Upload a CSV, Excel (.xlsx) or vCard (.vcf) file exported from your phone. Name, phone, email, place, class, degree and
          subject columns are detected automatically. Any other column (for example Company) is kept as a custom field and becomes a placeholder such
          as {'{Company}'}. A phone number or email that is already in your contacts is never added twice, and new or changed contacts are{' '}
          <strong>In review</strong> until an admin verifies them.{' '}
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
          Everyone in this file agreed to receive messages by WhatsApp and email. Rows with "no" in a Consent column are left without consent. If unticked, only rows with "yes" get consent.
        </label>
        <label className="checkbox">
          <input type="checkbox" checked={updateGroups} onChange={(e) => setUpdateGroups(e.target.checked)} />
          Update the automatic mail and phone groups by city, school class and degree
        </label>
        {result && (
          <Notice kind="success">
            Imported: {result.created} new, {result.updated} updated, {result.unchanged ?? 0} already up to date, {result.skipped} skipped.
            {result.groups && ` ${result.groups.groups.length} automatic groups are up to date.`}
            {(result.warnings?.length ?? 0) > 0 && (
              <ul className="small">
                {result.warnings?.slice(0, 10).map((w) => (
                  <li key={w}>{w}</li>
                ))}
                {(result.warnings?.length ?? 0) > 10 && <li>…and {(result.warnings?.length ?? 0) - 10} more to check</li>}
              </ul>
            )}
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
