import { Suspense, lazy, useEffect, useRef, useState, type FormEvent } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { api, qs } from '../api'
import { parseAddresses, textToHtml, type TypedAddress } from '../components/emailText'
import { ErrorBanner, Field, Notice, PageHeader, useAction, useLoad } from '../components/ui'
import type { Campaign, Contact, EmailStatus, Group, GroupMember, MailField, Paged, Provider, Template } from '../types'
import { ContactForm } from './Contacts'
import { ContactPicker, CreateGroup, EditGroup } from './Groups'
import { PLACEHOLDER_HELP } from './Templates'

// The editor is large, so it is only loaded for emails.
const RichTextEditor = lazy(() => import('../components/RichTextEditor'))

interface NavState {
  contactIds?: string[]
  groupIds?: string[]
  channel?: Channel
}

type Channel = 'WhatsApp' | 'Email'
const MAIL_FIELDS: MailField[] = ['To', 'Cc', 'Bcc']
const FIELD_HINTS: Record<MailField, string> = { To: 'main recipients', Cc: 'copy, visible to everyone', Bcc: 'copy, hidden from everyone' }

interface MailPerson {
  id: string
  name: string
  email?: string | null
  valid: boolean
  field: MailField
  /** Typed in, so not in the contact list. */
  typed?: boolean
}

function FieldSelect({ label, value, onChange }: { label: string; value: MailField; onChange: (f: MailField) => void }) {
  return (
    <select className="select-sm" aria-label={label} value={value} onChange={(e) => onChange(e.target.value as MailField)}>
      {MAIL_FIELDS.map((f) => (
        <option key={f}>{f}</option>
      ))}
    </select>
  )
}

export default function ComposePage() {
  const navigate = useNavigate()
  const nav = (useLocation().state ?? {}) as NavState
  const [channel, setChannel] = useState<Channel>(nav.channel ?? 'WhatsApp')
  const byEmail = channel === 'Email'
  const emailStatus = useLoad(() => api.get<EmailStatus>('/api/providers/email'))
  const allGroups = useLoad(() => api.get<Group[]>('/api/groups'))
  // Mail groups are for email only, and phone groups for WhatsApp only.
  const groups = allGroups.data?.filter((g) => g.channel !== (byEmail ? 'Phone' : 'Mail'))
  const templates = useLoad(() => api.get<Template[]>(`/api/templates?channel=${channel}`), [channel])
  const providers = useLoad(() => api.get<Provider[]>('/api/providers'))

  const [name, setName] = useState(() => `Campaign ${new Date().toLocaleDateString()}`)
  const [groupIds, setGroupIds] = useState<string[]>(nav.groupIds ?? [])
  const [contactIds, setContactIds] = useState<string[]>(nav.contactIds ?? [])
  const [contacts, setContacts] = useState<Contact[]>([])
  const [picking, setPicking] = useState(false)
  const [groupFields, setGroupFields] = useState<Record<string, MailField>>({})
  const [personFields, setPersonFields] = useState<Record<string, MailField>>({})
  const [typed, setTyped] = useState<(TypedAddress & { field: MailField })[]>([])
  const [addressText, setAddressText] = useState('')
  const [addressError, setAddressError] = useState<string | null>(null)
  const [editingContact, setEditingContact] = useState<Contact | 'new' | null>(null)
  const [editingGroup, setEditingGroup] = useState<Group | 'new' | null>(null)
  const [contactsVersion, setContactsVersion] = useState(0)
  const [perEmail, setPerEmail] = useState(50)
  // The editor keeps its own text. A new version number makes it start again with "start".
  const [email, setEmail] = useState({ html: '', text: '' })
  const [emailStart, setEmailStart] = useState({ html: '', version: 0 })
  const [addingPictures, setAddingPictures] = useState(false)
  const [subject, setSubject] = useState('')
  const [templateId, setTemplateId] = useState('')
  const [body, setBody] = useState('')
  const [mediaUrl, setMediaUrl] = useState('')
  const [mediaType, setMediaType] = useState('')
  const [chosenProvider, setProvider] = useState('')
  const [batchSize, setBatchSize] = useState(25)
  const [delay, setDelay] = useState(60)
  const [scheduledAt, setScheduledAt] = useState('')
  const [preview, setPreview] = useState<{ text: string; missing: string[]; who: string } | null>(null)
  const addressBox = useRef<HTMLInputElement>(null)
  const action = useAction()
  const upload = useAction()

  const provider = chosenProvider || providers.data?.find((p) => p.isDefault)?.name || providers.data?.[0]?.name || ''

  // Resolve names for directly selected contacts.
  useEffect(() => {
    if (contactIds.length === 0) return
    api.get<Paged<Contact>>(`/api/contacts${qs({ pageSize: 500 })}`).then((r) => setContacts(r.items))
  }, [contactIds, contactsVersion])
  const selectedContacts = contacts.filter((c) => contactIds.includes(c.id))

  const chosenTemplate = templates.data?.find((t) => t.id === templateId)
  // A picture without text is also a message.
  const effectiveBody = byEmail ? email.text.trim() || (email.html.includes('<img') ? ' ' : '') : body || chosenTemplate?.body || ''
  const selectedProvider = providers.data?.find((p) => p.name === provider)
  const chosenGroups = groups?.filter((g) => groupIds.includes(g.id)) ?? []
  const memberTotal = chosenGroups.reduce((a, g) => a + g.memberCount, 0)

  // For email, show who is in the chosen groups, so that each person can be put in To, Cc or Bcc.
  const memberKey = byEmail ? groupIds.join(',') : ''
  const members = useLoad(
    async () => Object.fromEntries(await Promise.all((memberKey ? memberKey.split(',') : []).map(async (id) => [id, await api.get<GroupMember[]>(`/api/groups/${id}/members`)] as const))),
    [memberKey],
  )
  const fieldOf = (groupId: string) => groupFields[groupId] ?? 'Bcc'
  const people = new Map<string, MailPerson>()
  // Someone in several groups is listed once, in the first of To, Cc and Bcc. The server does the same.
  for (const g of [...chosenGroups].sort((a, b) => MAIL_FIELDS.indexOf(fieldOf(a.id)) - MAIL_FIELDS.indexOf(fieldOf(b.id))))
    for (const m of members.data?.[g.id] ?? [])
      if (!people.has(m.contactId))
        people.set(m.contactId, { id: m.contactId, name: m.name, email: m.email, valid: m.hasValidEmail, field: personFields[m.contactId] ?? fieldOf(g.id) })
  for (const c of selectedContacts)
    if (!people.has(c.id)) people.set(c.id, { id: c.id, name: c.name, email: c.email, valid: !!c.email && !c.emailIssue, field: personFields[c.id] ?? 'Bcc' })
  for (const t of typed) people.set(t.email, { id: t.email, name: t.name ?? t.email, email: t.email, valid: true, field: t.field, typed: true })
  const mailList = [...people.values()]
  const reachable = mailList.filter((p) => p.valid)
  const count = (f: MailField) => reachable.filter((p) => p.field === f).length
  const visible = count('To') + count('Cc')

  const startEmail = (html: string, text: string) => {
    setEmail({ html, text })
    setEmailStart((s) => ({ html, version: s.version + 1 }))
  }
  const addTyped = () => {
    const { found, wrong } = parseAddresses(addressText)
    const known = new Set(mailList.map((p) => p.email?.toLowerCase()))
    const fresh = found.filter((a) => !known.has(a.email.toLowerCase()) && known.add(a.email.toLowerCase()))
    setTyped([...typed, ...fresh.map((a) => ({ ...a, field: 'Bcc' as MailField }))])
    setAddressText(wrong.join(', '))
    setAddressError(wrong.length ? `Not a valid email address: ${wrong.join(', ')}` : found.length > fresh.length ? 'Addresses that are already in the list were not added again.' : null)
  }
  const setPersonField = (p: MailPerson, field: MailField) =>
    p.typed ? setTyped(typed.map((t) => (t.email === p.id ? { ...t, field } : t))) : setPersonFields({ ...personFields, [p.id]: field })
  const removePerson = (p: MailPerson) => (p.typed ? setTyped(typed.filter((t) => t.email !== p.id)) : setContactIds(contactIds.filter((id) => id !== p.id)))
  const editContact = async (id: string) => {
    const c = await action.run(() => api.get<Contact>(`/api/contacts/${id}`))
    if (c) setEditingContact(c)
  }
  const reloadPeople = () => {
    allGroups.reload()
    members.reload()
    setContactsVersion((v) => v + 1)
  }

  const chooseChannel = (next: Channel) => {
    if (next === channel) return
    if (next === 'Email' && !email.html && body) startEmail(textToHtml(body), body)
    setChannel(next)
    setTemplateId('')
    const hidden = next === 'Email' ? 'Phone' : 'Mail'
    setGroupIds(groupIds.filter((id) => allGroups.data?.find((g) => g.id === id)?.channel !== hidden))
  }
  const setGroupField = (groupId: string, field: MailField) => {
    setGroupFields({ ...groupFields, [groupId]: field })
    // The choice for the group applies to everyone in it, including people changed one by one before.
    const ids = new Set(members.data?.[groupId]?.map((m) => m.contactId))
    setPersonFields(Object.fromEntries(Object.entries(personFields).filter(([id]) => !ids.has(id))))
  }

  // Live preview for the first recipient we know about.
  useEffect(() => {
    if (!effectiveBody) return
    const t = setTimeout(async () => {
      // Everyone gets the same email, so it is shown without personal details.
      let contactId: string | undefined = byEmail ? undefined : contactIds[0]
      if (!byEmail && !contactId && groupIds[0]) {
        const members = await api.get<{ contactId: string }[]>(`/api/groups/${groupIds[0]}/members`).catch(() => [])
        contactId = members[0]?.contactId
      }
      const r = await api
        .post<{ text: string; missingVariables: string[] }>('/api/templates/render', { body: effectiveBody, contactId })
        .catch(() => null)
      if (r) setPreview({ text: r.text, missing: r.missingVariables, who: contactId ? 'first recipient' : 'no recipient selected' })
    }, 400)
    return () => clearTimeout(t)
  }, [effectiveBody, contactIds, groupIds, byEmail])

  const uploadImage = async (file: File) => {
    const form = new FormData()
    form.append('file', file)
    return (await api.upload<{ url: string }>('/api/media', form)).url
  }

  const onFile = async (file: File | undefined) => {
    if (!file) return
    const form = new FormData()
    form.append('file', file)
    const r = await upload.run(() => api.upload<{ url: string; contentType: string }>('/api/media', form))
    if (r) {
      setMediaUrl(r.url)
      setMediaType(r.contentType)
    }
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    // An address that was typed but not added yet would silently be left out.
    if (byEmail && addressText.trim()) {
      setAddressError('Press Add to include this address, or clear the box.')
      addressBox.current?.focus()
      return
    }
    const c = await action.run(() =>
      api.post<Campaign>('/api/campaigns', {
        name, body: byEmail ? null : body || null, templateId: templateId || null, contactIds, groupIds, mediaUrl: mediaUrl || null, mediaType: mediaType || null,
        provider: byEmail ? 'email' : provider, batchSize: byEmail ? perEmail : batchSize, batchDelaySeconds: delay,
        ...(byEmail && {
          subject: subject || null,
          groupFields: Object.fromEntries(groupIds.map((id) => [id, fieldOf(id)])),
          contactFields: personFields,
          bodyHtml: email.html,
          extraRecipients: typed,
        }),
        scheduledAt: scheduledAt ? new Date(scheduledAt).toISOString() : null,
      }),
    )
    if (c) navigate(`/campaigns/${c.id}`)
  }

  return (
    <>
      <PageHeader title="Send messages" subtitle="Create a draft, check it, then approve it to start sending." />
      <ErrorBanner error={action.error || allGroups.error || members.error} />
      <form className="compose" onSubmit={submit}>
        <section className="card">
          <h3>1. Send by</h3>
          <div className="radio-cards">
            <label className={byEmail ? '' : 'active'}>
              <input type="radio" name="channel" checked={!byEmail} onChange={() => chooseChannel('WhatsApp')} />
              <strong>WhatsApp</strong>
              <span className="muted small">A separate, personalised message for each phone number.</span>
            </label>
            <label className={byEmail ? 'active' : ''}>
              <input type="radio" name="channel" checked={byEmail} disabled={!emailStatus.data?.isConfigured} onChange={() => chooseChannel('Email')} />
              <strong>Email (SMTP)</strong>
              <span className="muted small">
                {emailStatus.data && !emailStatus.data.isConfigured
                  ? 'Not set up. Set SMTP_HOST and EMAIL_FROM in the .env file.'
                  : `One email to the group${emailStatus.data?.from ? `, from ${emailStatus.data.from}` : ''}. You choose who is in To, Cc and Bcc.`}
              </span>
            </label>
          </div>
        </section>

        <section className="card">
          <h3>2. Recipients</h3>
          {/* Not a Field: its label would tick the first group when someone clicks between the groups. */}
          <div className="field">
            <span className="field-label">Groups</span>
            <div className="chips">
              {groups?.map((g) => (
                <label key={g.id} className="chip">
                  <input
                    type="checkbox"
                    checked={groupIds.includes(g.id)}
                    onChange={(e) => setGroupIds(e.target.checked ? [...groupIds, g.id] : groupIds.filter((x) => x !== g.id))}
                  />
                  {g.name} <span className="muted">({g.memberCount})</span>
                </label>
              ))}
              <button type="button" className="btn btn-sm" onClick={() => setEditingGroup('new')}>
                New group
              </button>
              {groups?.length === 0 && <span className="muted">{byEmail ? 'No mail groups yet. Create them with Automatic groups on the Groups page.' : 'No groups yet.'}</span>}
            </div>
          </div>
          {chosenGroups.length > 0 && (
            <div className="field">
              <span className="field-label">{byEmail ? 'Where should each group go?' : 'Selected groups'}</span>
              <ul className="mail-groups">
                {chosenGroups.map((g) => (
                  <li key={g.id}>
                    <span>{g.name}</span>
                    <span className="inline">
                      {byEmail && (
                        <span className="segmented" role="radiogroup" aria-label={`Field for ${g.name}`}>
                          {MAIL_FIELDS.map((f) => (
                            <label key={f} title={FIELD_HINTS[f]} className={fieldOf(g.id) === f ? 'active' : ''}>
                              <input type="radio" name={`field-${g.id}`} checked={fieldOf(g.id) === f} onChange={() => setGroupField(g.id, f)} />
                              {f}
                            </label>
                          ))}
                        </span>
                      )}
                      <button type="button" className="btn btn-sm" aria-label={`Edit group ${g.name}`} onClick={() => setEditingGroup(g)}>
                        Edit
                      </button>
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          )}
          <div className="field">
            <span className="field-label">Individual contacts</span>
            <div className="chips">
              {selectedContacts.map((c) => (
                <span key={c.id} className="chip chip-removable">
                  {c.name}
                  <button type="button" aria-label={`Edit ${c.name}`} title="Edit" onClick={() => editContact(c.id)}>
                    ✎
                  </button>
                  <button type="button" aria-label={`Remove ${c.name}`} onClick={() => setContactIds(contactIds.filter((id) => id !== c.id))}>
                    ×
                  </button>
                </span>
              ))}
              <button type="button" className="btn btn-sm" onClick={() => setPicking(true)}>
                Add contacts
              </button>
              <button type="button" className="btn btn-sm" onClick={() => setEditingContact('new')}>
                New contact
              </button>
            </div>
          </div>
          {byEmail && (
            <div className="field">
              <label className="field-label" htmlFor="other-addresses">
                Other email addresses
              </label>
              <div className="inline address-row">
                <input
                  id="other-addresses"
                  ref={addressBox}
                  value={addressText}
                  placeholder="name@example.com, Ravi Kumar <ravi@example.com>"
                  onChange={(e) => {
                    setAddressText(e.target.value)
                    setAddressError(null)
                  }}
                  onKeyDown={(e) => {
                    if (e.key !== 'Enter') return
                    // Enter would otherwise submit the whole page.
                    e.preventDefault()
                    addTyped()
                  }}
                />
                <button type="button" className="btn" disabled={!addressText.trim()} onClick={addTyped}>
                  Add
                </button>
              </div>
              {addressError ? <span className="field-error" role="alert">{addressError}</span> : <span className="field-hint">For people who are not in your contacts. Separate several addresses with commas.</span>}
            </div>
          )}
          {byEmail && mailList.length > 0 && (
            <div className="field">
              <span className="field-label">
                People: {count('To')} in To, {count('Cc')} in Cc, {count('Bcc')} in Bcc
                {mailList.length > reachable.length && `, ${mailList.length - reachable.length} without a valid email`}
              </span>
              <div className="picker mail-people">
                {mailList.map((p) => (
                  <div key={p.id} className="picker-row">
                    <span>{p.name}</span>
                    <span className="muted small mail-address">{p.valid ? p.email : 'No valid email address, will be skipped'}</span>
                    {p.valid && <FieldSelect label={`Field for ${p.name}`} value={p.field} onChange={(f) => setPersonField(p, f)} />}
                    {!p.typed && (
                      <button type="button" className="btn btn-sm" aria-label={`Edit contact ${p.name}`} onClick={() => editContact(p.id)}>
                        Edit
                      </button>
                    )}
                    {(p.typed || contactIds.includes(p.id)) && (
                      <button type="button" className="btn btn-sm" aria-label={`Remove ${p.name} from the list`} onClick={() => removePerson(p)}>
                        Remove
                      </button>
                    )}
                  </div>
                ))}
              </div>
            </div>
          )}
          {byEmail && visible > 0 && reachable.length > 1 && (
            <Notice kind="warn">
              Everyone who gets this email can see the {visible} {visible === 1 ? 'address' : 'addresses'} in To and Cc. Use Bcc to keep addresses private.
            </Notice>
          )}
          <p className="muted small">
            {byEmail ? `${reachable.length} people have a valid email address.` : `About ${memberTotal + contactIds.length} recipients before de-duplication.`} Contacts without consent, people who opted out and duplicates of
            messages sent in the last 24 hours are skipped automatically.
          </p>
        </section>

        <section className="card">
          <h3>3. Message</h3>
          <div className="form-row">
            <Field label="Campaign name">
              <input value={name} onChange={(e) => setName(e.target.value)} required />
            </Field>
            <Field label="Template (optional)">
              <select
                value={templateId}
                onChange={(e) => {
                  setTemplateId(e.target.value)
                  const t = templates.data?.find((x) => x.id === e.target.value)
                  if (t) {
                    if (byEmail) startEmail(textToHtml(t.body), t.body)
                    else setBody(t.body)
                    if (t.subject) setSubject(t.subject)
                    if (t.mediaUrl) setMediaUrl(t.mediaUrl)
                    if (t.mediaType) setMediaType(t.mediaType)
                  }
                }}
              >
                <option value="">No template</option>
                {templates.data?.map((t) => (
                  <option key={t.id} value={t.id}>
                    {t.name}
                  </option>
                ))}
              </select>
            </Field>
          </div>
          {byEmail && (
            <Field label="Subject">
              <input value={subject} maxLength={300} onChange={(e) => setSubject(e.target.value)} required />
            </Field>
          )}
          {byEmail ? (
            <div className="field">
              <span className="field-label">Message text</span>
              <Suspense fallback={<div className="muted">Loading the editor…</div>}>
                <RichTextEditor
                  key={emailStart.version}
                  label="Message text"
                  initialHtml={emailStart.html}
                  onChange={(html, text) => setEmail({ html, text })}
                  uploadImage={uploadImage}
                  onBusy={setAddingPictures}
                />
              </Suspense>
              <span className="field-hint">Everyone gets the same email, so names and other personal details can't be filled in.</span>
            </div>
          ) : (
            <Field label="Message text" hint={PLACEHOLDER_HELP}>
              <textarea rows={6} value={body} onChange={(e) => setBody(e.target.value)} required={!templateId} />
            </Field>
          )}
          {preview && effectiveBody && (
            <div>
              {!byEmail && <div className="field-label">Preview ({preview.who})</div>}
              {!byEmail && <pre className="preview-bubble">{preview.text || ' '}</pre>}
              {preview.missing.length > 0 && (
                <Notice kind="warn">
                  {byEmail
                    ? `Remove ${preview.missing.map((m) => `{${m}}`).join(', ')}: a shared email can't be personalised. A fallback such as {${preview.missing[0]}|there} also works.`
                    : `Missing values for: ${preview.missing.join(', ')}. They will be left blank.`}
                </Notice>
              )}
            </div>
          )}
          <Field label="Attachment (image, video or document)">
            <div className="inline">
              <input type="file" accept="image/*,video/mp4,.pdf,.doc,.docx,.xls,.xlsx,.ppt,.pptx,.txt" onChange={(e) => onFile(e.target.files?.[0])} />
              {upload.busy && <span className="muted">Uploading…</span>}
              {mediaUrl && (
                <span className="chip chip-removable">
                  {mediaUrl.split('/').pop()}
                  <button type="button" aria-label="Remove attachment" onClick={() => { setMediaUrl(''); setMediaType('') }}>
                    ×
                  </button>
                </span>
              )}
            </div>
          </Field>
          <ErrorBanner error={upload.error} />
        </section>

        <section className="card">
          <h3>4. Delivery</h3>
          {!byEmail && <Field label="Send with">
            <div className="radio-cards">
              {providers.data?.map((p) => (
                <label key={p.name} className={provider === p.name ? 'active' : ''}>
                  <input type="radio" checked={provider === p.name} onChange={() => setProvider(p.name)} disabled={!p.isConfigured} />
                  <strong>{p.displayName}</strong>
                  <span className="muted small">
                    {!p.isConfigured
                      ? 'Not configured (needs Meta API access)'
                      : p.capabilities.automatedSending
                        ? 'Sends automatically with delivery tracking.'
                        : 'You open each prepared WhatsApp link and press send yourself.'}
                  </span>
                </label>
              ))}
            </div>
          </Field>}
          {!byEmail && selectedProvider && !selectedProvider.capabilities.media && mediaUrl && (
            <Notice kind="warn">Click-to-chat links cannot carry attachments; the file link is added to the message text instead.</Notice>
          )}
          <div className="form-row three">
            {byEmail ? (
              <Field label="People per email" hint={reachable.length > perEmail ? `Sent as ${Math.ceil(reachable.length / Math.max(1, perEmail))} emails` : undefined}>
                <input type="number" min={1} max={emailStatus.data?.maxPerEmail ?? 100} value={perEmail} onChange={(e) => setPerEmail(Number(e.target.value))} />
              </Field>
            ) : (
              <Field label="Batch size">
                <input type="number" min={1} max={500} value={batchSize} onChange={(e) => setBatchSize(Number(e.target.value))} />
              </Field>
            )}
            <Field label={byEmail ? 'Delay between emails (seconds)' : 'Delay between batches (seconds)'}>
              <input type="number" min={0} value={delay} onChange={(e) => setDelay(Number(e.target.value))} />
            </Field>
            <Field label="Start at (optional)">
              <input type="datetime-local" value={scheduledAt} onChange={(e) => setScheduledAt(e.target.value)} />
            </Field>
          </div>
        </section>

        <div className="form-actions sticky">
          <button className="btn btn-primary" disabled={action.busy || addingPictures || (groupIds.length === 0 && contactIds.length === 0 && !(byEmail && (typed.length > 0 || addressText.trim()))) || !effectiveBody}>
            {action.busy ? 'Preparing…' : 'Create draft and preview'}
          </button>
        </div>
      </form>
      {editingContact && (
        <ContactForm
          contact={editingContact === 'new' ? null : editingContact}
          groups={allGroups.data ?? []}
          onClose={() => setEditingContact(null)}
          onSaved={(saved) => {
            if (editingContact === 'new') setContactIds([...contactIds, saved.id])
            setEditingContact(null)
            reloadPeople()
          }}
        />
      )}
      {editingGroup === 'new' && (
        <CreateGroup
          onClose={() => setEditingGroup(null)}
          onCreated={(g) => {
            setGroupIds([...groupIds, g.id])
            allGroups.reload()
            // The next step is to add its members.
            setEditingGroup(g)
          }}
        />
      )}
      {editingGroup && editingGroup !== 'new' && <EditGroup key={editingGroup.id} group={editingGroup} onClose={() => setEditingGroup(null)} onChanged={reloadPeople} />}
      {picking && (
        <ContactPicker
          exclude={new Set(contactIds)}
          channel={byEmail ? 'Mail' : undefined}
          onClose={() => setPicking(false)}
          onPick={(ids) => {
            setContactIds([...contactIds, ...ids])
            setPicking(false)
          }}
        />
      )}
    </>
  )
}
