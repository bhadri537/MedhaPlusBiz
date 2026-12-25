import { Suspense, lazy, useEffect, useRef, useState, type FormEvent } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { api, qs } from '../api'
import { parseAddresses, prepareImage, type TypedAddress } from '../components/emailText'
import { ForwardPicker } from '../components/ForwardPicker'
import { ErrorBanner, Field, Notice, PageHeader, fmtDate, useAction, useLoad } from '../components/ui'
import { parsePhones, type TypedPhone } from '../components/phones'
import { isPicture } from '../components/picture'
import { whatsAppToHtml } from '../components/whatsappFormat'
import { WhatsAppText } from '../components/whatsappText'
import type { Campaign, Contact, EmailStatus, ForwardableMessage, Group, GroupMember, MailField, Paged, Provider, Template } from '../types'
import { ContactForm } from './Contacts'
import { ContactPicker, CreateGroup, EditGroup } from './Groups'
import { PLACEHOLDER_HELP } from './Templates'

// The editors are large, so they are loaded after the page.
const WhatsAppEditor = lazy(() => import('../components/WhatsAppEditor'))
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
  phone?: string
  /** Why this person will be left out. */
  skipped?: string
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
  const [phones, setPhones] = useState<TypedPhone[]>([])
  const [addressText, setAddressText] = useState('')
  const [addressError, setAddressError] = useState<string | null>(null)
  const [editingContact, setEditingContact] = useState<Contact | 'new' | null>(null)
  const [editingGroup, setEditingGroup] = useState<Group | 'new' | null>(null)
  const [contactsVersion, setContactsVersion] = useState(0)
  const [perEmail, setPerEmail] = useState(50)
  // The editor keeps its own text. A new version number makes it start again with "start".
  const [email, setEmail] = useState({ html: '', text: '' })
  const [emailVersion, setEmailVersion] = useState(0)
  const [bodyVersion, setBodyVersion] = useState(0)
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
  const [choosingForward, setChoosingForward] = useState(false)
  const [forwarded, setForwarded] = useState<ForwardableMessage | null>(null)
  const [preview, setPreview] = useState<{ text: string; missing: string[]; who: string } | null>(null)
  const addressBox = useRef<HTMLInputElement>(null)
  const action = useAction()
  const upload = useAction()

  // Automatic sending comes first when it is set up. The simulator only pretends to send.
  const automatic = providers.data?.find((p) => p.isConfigured && p.capabilities.automatedSending && p.name !== 'simulator')
  const provider = chosenProvider || automatic?.name || providers.data?.find((p) => p.isDefault)?.name || providers.data?.[0]?.name || ''

  // Resolve names for directly selected contacts.
  useEffect(() => {
    if (contactIds.length === 0) return
    api.get<Paged<Contact>>(`/api/contacts${qs({ pageSize: 500 })}`).then((r) => setContacts(r.items))
  }, [contactIds, contactsVersion])
  const selectedContacts = contacts.filter((c) => contactIds.includes(c.id))

  const chosenTemplate = templates.data?.find((t) => t.id === templateId)
  // A picture without text is also a message.
  const effectiveBody = byEmail ? email.text.trim() || (email.html.includes('<img') ? ' ' : '') : body || chosenTemplate?.body || (mediaUrl ? ' ' : '')
  const picture = !byEmail && isPicture(mediaUrl) ? mediaUrl : undefined
  const selectedProvider = providers.data?.find((p) => p.name === provider)
  const chosenGroups = groups?.filter((g) => groupIds.includes(g.id)) ?? []

  // Show who is in the chosen groups. For email, each person can be put in To, Cc or Bcc.
  const memberKey = groupIds.join(',')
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

  // The same list for WhatsApp, with phone numbers.
  const callable = new Map<string, MailPerson>()
  const callee = (id: string, x: Pick<Contact, 'name' | 'phone' | 'consentGiven' | 'optedOutAt'>): MailPerson => ({
    id, name: x.name || x.phone, phone: x.phone, valid: true, field: 'Bcc', skipped: x.optedOutAt ? 'opted out, will be skipped' : x.consentGiven ? undefined : 'no consent, will be skipped',
  })
  for (const g of chosenGroups) for (const m of members.data?.[g.id] ?? []) callable.set(m.contactId, callee(m.contactId, m))
  for (const c of selectedContacts) callable.set(c.id, callee(c.id, c))
  for (const t of phones) callable.set(t.phone, { id: t.phone, name: t.name ?? t.phone, phone: t.phone, valid: true, field: 'Bcc', typed: true })
  const phoneList = [...callable.values()]
  const list = byEmail ? mailList : phoneList

  const startEmail = (html: string, text: string) => {
    setEmail({ html, text })
    setEmailVersion((v) => v + 1)
  }
  const addTyped = () => {
    const { found, wrong } = parseAddresses(addressText)
    const known = new Set(mailList.map((p) => p.email?.toLowerCase()))
    const fresh = found.filter((a) => !known.has(a.email.toLowerCase()) && known.add(a.email.toLowerCase()))
    setTyped([...typed, ...fresh.map((a) => ({ ...a, field: 'Bcc' as MailField }))])
    setAddressText(wrong.join(', '))
    setAddressError(wrong.length ? `Not a valid email address: ${wrong.join(', ')}` : found.length > fresh.length ? 'Addresses that are already in the list were not added again.' : null)
  }
  const addPhones = () => {
    const { found, wrong } = parsePhones(addressText)
    // The last ten digits are the same with and without the country code.
    const known = new Set(phoneList.map((p) => p.phone?.slice(-10)))
    const fresh = found.filter((p) => !known.has(p.phone.slice(-10)) && known.add(p.phone.slice(-10)))
    setPhones([...phones, ...fresh])
    setAddressText(wrong.join(', '))
    setAddressError(wrong.length ? `Not a valid phone number: ${wrong.join(', ')}` : found.length > fresh.length ? 'Numbers that are already in the list were not added again.' : null)
  }
  const addOthers = byEmail ? addTyped : addPhones
  const setPersonField = (p: MailPerson, field: MailField) =>
    p.typed ? setTyped(typed.map((t) => (t.email === p.id ? { ...t, field } : t))) : setPersonFields({ ...personFields, [p.id]: field })
  const removePerson = (p: MailPerson) => (p.typed ? (byEmail ? setTyped(typed.filter((t) => t.email !== p.id)) : setPhones(phones.filter((t) => t.phone !== p.id))) : setContactIds(contactIds.filter((id) => id !== p.id)))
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
    if (next === 'Email' && !email.html && body) startEmail(whatsAppToHtml(body), body)
    setChannel(next)
    setAddressText('')
    setAddressError(null)
    setTemplateId('')
    setForwarded(null)
    const hidden = next === 'Email' ? 'Phone' : 'Mail'
    setGroupIds(groupIds.filter((id) => allGroups.data?.find((g) => g.id === id)?.channel !== hidden))
  }
  const setGroupField = (groupId: string, field: MailField) => {
    setGroupFields({ ...groupFields, [groupId]: field })
    // The choice for the group applies to everyone in it, including people changed one by one before.
    const ids = new Set(members.data?.[groupId]?.map((m) => m.contactId))
    setPersonFields(Object.fromEntries(Object.entries(personFields).filter(([id]) => !ids.has(id))))
  }

  // WhatsApp has no forward function for apps, so the content of the old message becomes the new message.
  const forward = (m: ForwardableMessage) => {
    setForwarded(m)
    setChoosingForward(false)
    setBody(m.body)
    setBodyVersion((v) => v + 1)
    setTemplateId(m.templateId ?? '')
    setMediaUrl(m.mediaUrl ?? '')
    setMediaType(m.mediaType ?? '')
  }
  const forwardedName = forwarded?.personName?.split(' ').find((w) => w.length > 1)
  const namesPerson = !!forwardedName && body.toLowerCase().includes(forwardedName.toLowerCase())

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
    const r = await upload.run(async () => {
      const form = new FormData()
      form.append('file', !byEmail && file.type.startsWith('image/') ? await prepareImage(file) : file)
      return api.upload<{ url: string; contentType: string }>('/api/media', form)
    })
    if (r) {
      setMediaUrl(r.url)
      setMediaType(r.contentType)
    }
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    // An address or number that was typed but not added yet would silently be left out.
    if (addressText.trim()) {
      setAddressError(`Press Add to include this ${byEmail ? 'address' : 'number'}, or clear the box.`)
      addressBox.current?.focus()
      return
    }
    const c = await action.run(() =>
      api.post<Campaign>('/api/campaigns', {
        name, body: byEmail ? null : body || null, templateId: templateId || null, contactIds, groupIds, mediaUrl: mediaUrl || null, mediaType: mediaType || null,
        provider: byEmail ? 'email' : provider, batchSize: byEmail ? perEmail : batchSize, batchDelaySeconds: delay,
        ...(!byEmail && { extraPhones: phones }),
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
          <div className="field">
              <label className="field-label" htmlFor="other-addresses">
                {byEmail ? 'Other email addresses' : 'Other phone numbers'}
              </label>
              <div className="inline address-row">
                <input
                  id="other-addresses"
                  ref={addressBox}
                  value={addressText}
                  placeholder={byEmail ? 'name@example.com, Ravi Kumar <ravi@example.com>' : '+91 98400 00001, Ravi Kumar <98400 00002>'}
                  onChange={(e) => {
                    setAddressText(e.target.value)
                    setAddressError(null)
                  }}
                  onKeyDown={(e) => {
                    if (e.key !== 'Enter') return
                    // Enter would otherwise submit the whole page.
                    e.preventDefault()
                    addOthers()
                  }}
                />
                <button type="button" className="btn" disabled={!addressText.trim()} onClick={addOthers}>
                  Add
                </button>
              </div>
              {addressError ? <span className="field-error" role="alert">{addressError}</span> : <span className="field-hint">For people who are not in your contacts. Separate several {byEmail ? 'addresses' : 'numbers'} with commas.</span>}
          </div>
          {list.length > 0 && (
            <div className="field">
              <span className="field-label">
                {byEmail ? `People: ${count('To')} in To, ${count('Cc')} in Cc, ${count('Bcc')} in Bcc` : `People: ${list.length}`}
                {byEmail && mailList.length > reachable.length && `, ${mailList.length - reachable.length} without a valid email`}
              </span>
              <div className="picker mail-people">
                {list.map((p) => (
                  <div key={p.id} className="picker-row">
                    <span>{p.name}</span>
                    <span className="muted small mail-address">{byEmail ? (p.valid ? p.email : 'No valid email address, will be skipped') : p.skipped ? `${p.phone} · ${p.skipped}` : p.phone}</span>
                    {byEmail && p.valid && <FieldSelect label={`Field for ${p.name}`} value={p.field} onChange={(f) => setPersonField(p, f)} />}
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
            {byEmail ? `${reachable.length} people have a valid email address.` : `Each person gets a separate message.`} Contacts without consent, people who opted out and duplicates of
            messages sent in the last 24 hours are skipped automatically.
          </p>
        </section>

        <section className="card">
          <h3>3. Message</h3>
          {!byEmail && (
            <div className="field">
              <div className="inline">
                <button type="button" className="btn" onClick={() => setChoosingForward(true)}>
                  Forward a message
                </button>
                <span className="muted small">Choose an earlier WhatsApp message to send to the selected groups and people.</span>
              </div>
            </div>
          )}
          {!byEmail && forwarded && (
            <Notice>
              <span>
                Forwarding the message from {forwarded.from}, {fmtDate(forwarded.date)}. It is sent as a new message, without WhatsApp's "Forwarded" label. You can still change it below.
              </span>
              {forwarded.missingMedia && <span>The {forwarded.missingMedia} of that message is not stored here. Add it below if you need it.</span>}
            </Notice>
          )}
          {!byEmail && namesPerson && (
            <Notice kind="warn">
              This message was written for {forwarded?.personName}, and everyone will get the same text. Replace the name, for example with {'{FirstName}'}.
            </Notice>
          )}
          <div className="form-row">
            <Field label="Campaign name">
              <input value={name} onChange={(e) => setName(e.target.value)} required />
            </Field>
            <Field label="Template (optional)">
              <select
                value={templateId}
                onChange={(e) => {
                  setTemplateId(e.target.value)
                  setForwarded(null)
                  const t = templates.data?.find((x) => x.id === e.target.value)
                  if (t) {
                    if (byEmail) startEmail(whatsAppToHtml(t.body), t.body)
                    else {
                      setBody(t.body)
                      setBodyVersion((v) => v + 1)
                    }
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
                  key={emailVersion}
                  label="Message text"
                  initialHtml={email.html}
                  onChange={(html, text) => setEmail({ html, text })}
                  uploadImage={uploadImage}
                  onBusy={setAddingPictures}
                />
              </Suspense>
              <span className="field-hint">Everyone gets the same email, so names and other personal details can't be filled in.</span>
            </div>
          ) : (
            <div className="field">
              <span className="field-label">Message text</span>
              <Suspense fallback={<div className="muted">Loading the editor…</div>}>
                <WhatsAppEditor key={bodyVersion} label="Message text" initialText={body} onChange={setBody} onFile={onFile} picture={picture} uploading={upload.busy} onRemovePicture={() => { setMediaUrl(''); setMediaType('') }} />
              </Suspense>
              <span className="field-hint">{PLACEHOLDER_HELP}</span>
            </div>
          )}
          {preview && effectiveBody && (
            <div>
              {!byEmail && <div className="field-label">Preview ({preview.who})</div>}
              {!byEmail && <pre className="preview-bubble">{picture && <img className="wa-bubble-picture" src={picture} alt="" />}<WhatsAppText text={effectiveBody.trim() ? preview.text : ''} /></pre>}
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
                        ? 'Sends by itself after you approve. Numbers that can\'t be reached are marked as failed.'
                        : 'You open each prepared WhatsApp link and press send yourself.'}
                  </span>
                </label>
              ))}
            </div>
          </Field>}
          {!byEmail && selectedProvider?.capabilities.requiresMetaAccess && (
            <Notice kind="warn">
              {chosenTemplate?.providerTemplateName
                ? 'This template was approved by Meta, so its approved wording is sent. Changes to the text above are not used.'
                : 'WhatsApp delivers your own text only to people who wrote to you in the last 24 hours. For everyone else, choose a template that Meta has approved.'}
            </Notice>
          )}
          {!byEmail && selectedProvider && !selectedProvider.capabilities.media && mediaUrl && (
            <Notice kind="warn">
              {picture
                ? 'A click-to-chat link can\'t carry the picture. It is copied for you each time WhatsApp opens, so press Ctrl+V there before you send.'
                : 'Click-to-chat links cannot carry attachments; the file link is added to the message text instead.'}
            </Notice>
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
          <button className="btn btn-primary" disabled={action.busy || addingPictures || upload.busy || (groupIds.length === 0 && contactIds.length === 0 && !(byEmail ? typed : phones).length && !addressText.trim()) || !effectiveBody}>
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
      {choosingForward && <ForwardPicker replaces={!!body.trim() || !!mediaUrl} onClose={() => setChoosingForward(false)} onPick={forward} />}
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
