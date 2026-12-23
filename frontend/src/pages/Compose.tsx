import { useEffect, useState, type FormEvent } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { api, qs } from '../api'
import { ErrorBanner, Field, Notice, PageHeader, useAction, useLoad } from '../components/ui'
import type { Campaign, Contact, Group, Paged, Provider, Template } from '../types'
import { ContactPicker } from './Groups'
import { PLACEHOLDER_HELP } from './Templates'

interface NavState {
  contactIds?: string[]
  groupIds?: string[]
}

export default function ComposePage() {
  const navigate = useNavigate()
  const nav = (useLocation().state ?? {}) as NavState
  const groups = useLoad(() => api.get<Group[]>('/api/groups'))
  const templates = useLoad(() => api.get<Template[]>('/api/templates?channel=WhatsApp'))
  const providers = useLoad(() => api.get<Provider[]>('/api/providers'))

  const [name, setName] = useState(() => `Campaign ${new Date().toLocaleDateString()}`)
  const [groupIds, setGroupIds] = useState<string[]>(nav.groupIds ?? [])
  const [contactIds, setContactIds] = useState<string[]>(nav.contactIds ?? [])
  const [contacts, setContacts] = useState<Contact[]>([])
  const [picking, setPicking] = useState(false)
  const [templateId, setTemplateId] = useState('')
  const [body, setBody] = useState('')
  const [mediaUrl, setMediaUrl] = useState('')
  const [mediaType, setMediaType] = useState('')
  const [chosenProvider, setProvider] = useState('')
  const [batchSize, setBatchSize] = useState(25)
  const [delay, setDelay] = useState(60)
  const [scheduledAt, setScheduledAt] = useState('')
  const [preview, setPreview] = useState<{ text: string; missing: string[]; who: string } | null>(null)
  const action = useAction()
  const upload = useAction()

  const provider = chosenProvider || providers.data?.find((p) => p.isDefault)?.name || providers.data?.[0]?.name || ''

  // Resolve names for directly selected contacts.
  useEffect(() => {
    if (contactIds.length === 0) return
    api.get<Paged<Contact>>(`/api/contacts${qs({ pageSize: 500 })}`).then((r) => setContacts(r.items))
  }, [contactIds])
  const selectedContacts = contacts.filter((c) => contactIds.includes(c.id))

  const chosenTemplate = templates.data?.find((t) => t.id === templateId)
  const effectiveBody = body || chosenTemplate?.body || ''
  const selectedProvider = providers.data?.find((p) => p.name === provider)
  const memberTotal = groups.data?.filter((g) => groupIds.includes(g.id)).reduce((a, g) => a + g.memberCount, 0) ?? 0

  // Live preview for the first recipient we know about.
  useEffect(() => {
    if (!effectiveBody) return
    const t = setTimeout(async () => {
      let contactId = contactIds[0]
      if (!contactId && groupIds[0]) {
        const members = await api.get<{ contactId: string }[]>(`/api/groups/${groupIds[0]}/members`).catch(() => [])
        contactId = members[0]?.contactId
      }
      const r = await api
        .post<{ text: string; missingVariables: string[] }>('/api/templates/render', { body: effectiveBody, contactId })
        .catch(() => null)
      if (r) setPreview({ text: r.text, missing: r.missingVariables, who: contactId ? 'first recipient' : 'no recipient selected' })
    }, 400)
    return () => clearTimeout(t)
  }, [effectiveBody, contactIds, groupIds])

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
    const c = await action.run(() =>
      api.post<Campaign>('/api/campaigns', {
        name, body: body || null, templateId: templateId || null, contactIds, groupIds, mediaUrl: mediaUrl || null, mediaType: mediaType || null,
        provider, batchSize, batchDelaySeconds: delay, scheduledAt: scheduledAt ? new Date(scheduledAt).toISOString() : null,
      }),
    )
    if (c) navigate(`/campaigns/${c.id}`)
  }

  return (
    <>
      <PageHeader title="Send messages" subtitle="Create a draft, preview every personalised message, then approve it to start sending." />
      <ErrorBanner error={action.error} />
      <form className="compose" onSubmit={submit}>
        <section className="card">
          <h3>1. Recipients</h3>
          <Field label="Groups">
            <div className="chips">
              {groups.data?.map((g) => (
                <label key={g.id} className="chip">
                  <input
                    type="checkbox"
                    checked={groupIds.includes(g.id)}
                    onChange={(e) => setGroupIds(e.target.checked ? [...groupIds, g.id] : groupIds.filter((x) => x !== g.id))}
                  />
                  {g.name} <span className="muted">({g.memberCount})</span>
                </label>
              ))}
              {groups.data?.length === 0 && <span className="muted">No groups yet.</span>}
            </div>
          </Field>
          <Field label="Individual contacts">
            <div className="chips">
              {selectedContacts.map((c) => (
                <span key={c.id} className="chip chip-removable">
                  {c.name}
                  <button type="button" aria-label={`Remove ${c.name}`} onClick={() => setContactIds(contactIds.filter((id) => id !== c.id))}>
                    ×
                  </button>
                </span>
              ))}
              <button type="button" className="btn btn-sm" onClick={() => setPicking(true)}>
                Add contacts
              </button>
            </div>
          </Field>
          <p className="muted small">
            About {memberTotal + contactIds.length} recipients before de-duplication. Contacts without consent, opted-out numbers and duplicates of
            messages sent in the last 24 hours are skipped automatically.
          </p>
        </section>

        <section className="card">
          <h3>2. Message</h3>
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
                    setBody(t.body)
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
          <Field label="Message text" hint={PLACEHOLDER_HELP}>
            <textarea rows={6} value={body} onChange={(e) => setBody(e.target.value)} required={!templateId} />
          </Field>
          {preview && effectiveBody && (
            <div>
              <div className="field-label">Preview ({preview.who})</div>
              <pre className="preview-bubble">{preview.text || ' '}</pre>
              {preview.missing.length > 0 && <Notice kind="warn">Missing values for: {preview.missing.join(', ')}. They will be left blank.</Notice>}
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
          <h3>3. Delivery</h3>
          <Field label="Send with">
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
          </Field>
          {selectedProvider && !selectedProvider.capabilities.media && mediaUrl && (
            <Notice kind="warn">Click-to-chat links cannot carry attachments; the file link is added to the message text instead.</Notice>
          )}
          <div className="form-row three">
            <Field label="Batch size">
              <input type="number" min={1} max={500} value={batchSize} onChange={(e) => setBatchSize(Number(e.target.value))} />
            </Field>
            <Field label="Delay between batches (seconds)">
              <input type="number" min={0} value={delay} onChange={(e) => setDelay(Number(e.target.value))} />
            </Field>
            <Field label="Start at (optional)">
              <input type="datetime-local" value={scheduledAt} onChange={(e) => setScheduledAt(e.target.value)} />
            </Field>
          </div>
        </section>

        <div className="form-actions sticky">
          <button className="btn btn-primary" disabled={action.busy || (groupIds.length === 0 && contactIds.length === 0) || !effectiveBody}>
            {action.busy ? 'Preparing…' : 'Create draft and preview'}
          </button>
        </div>
      </form>
      {picking && (
        <ContactPicker
          exclude={new Set(contactIds)}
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
