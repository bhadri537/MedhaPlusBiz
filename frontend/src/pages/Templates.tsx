import { useState, type FormEvent } from 'react'
import { api } from '../api'
import { useAuth } from '../auth'
import { Empty, ErrorBanner, Field, Modal, PageHeader, fmtDay, useAction, useLoad } from '../components/ui'
import type { RecruitmentChannel, Template } from '../types'

export const PLACEHOLDER_HELP = 'Placeholders: {Name}, {FirstName}, {City}, {Email}, {Phone} or any custom field such as {Company}. Add a fallback with {City|your city}.'

export default function TemplatesPage() {
  const { canWrite } = useAuth()
  const list = useLoad(() => api.get<Template[]>('/api/templates'))
  const [editing, setEditing] = useState<Template | 'new' | null>(null)
  const action = useAction()

  const del = async (t: Template) => {
    if (!confirm(`Delete template "${t.name}"?`)) return
    await action.run(() => api.del(`/api/templates/${t.id}`))
    list.reload()
  }

  return (
    <>
      <PageHeader
        title="Message templates"
        subtitle="Reusable messages with variables."
        actions={canWrite && <button className="btn btn-primary" onClick={() => setEditing('new')}>New template</button>}
      />
      <ErrorBanner error={list.error || action.error} />
      {list.data?.length === 0 && <Empty>No templates yet.</Empty>}
      <div className="cards-grid">
        {list.data?.map((t) => (
          <div key={t.id} className="card template-card">
            <div className="card-head">
              <h3>{t.name}</h3>
              <span className="tags">
                <span className="tag">{t.channel}</span>
                {t.category && <span className="tag">{t.category}</span>}
              </span>
            </div>
            {t.subject && <p><strong>{t.subject}</strong></p>}
            <p className="template-body">{t.body}</p>
            <div className="tags">
              {t.variables.map((v) => (
                <span key={v} className="tag tag-var">{`{${v}}`}</span>
              ))}
            </div>
            {t.providerTemplateName && <p className="small muted">Meta template: {t.providerTemplateName} ({t.language})</p>}
            {t.mediaUrl && <p className="small muted">Attachment: {t.mediaUrl}</p>}
            <div className="card-foot">
              <span className="muted small">Updated {fmtDay(t.updatedAt)}</span>
              {canWrite && (
                <span className="row-actions">
                  <button className="btn btn-sm" onClick={() => setEditing(t)}>Edit</button>
                  <button className="btn btn-sm" onClick={() => del(t)}>Delete</button>
                </span>
              )}
            </div>
          </div>
        ))}
      </div>
      {editing && (
        <TemplateForm
          template={editing === 'new' ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={() => {
            setEditing(null)
            list.reload()
          }}
        />
      )}
    </>
  )
}

function TemplateForm({ template, onClose, onSaved }: { template: Template | null; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(template?.name ?? '')
  const [channel, setChannel] = useState<RecruitmentChannel>(template?.channel ?? 'WhatsApp')
  const [subject, setSubject] = useState(template?.subject ?? '')
  const [body, setBody] = useState(template?.body ?? '')
  const [category, setCategory] = useState(template?.category ?? '')
  const [mediaUrl, setMediaUrl] = useState(template?.mediaUrl ?? '')
  const [providerName, setProviderName] = useState(template?.providerTemplateName ?? '')
  const [language, setLanguage] = useState(template?.language ?? 'en')
  const [params, setParams] = useState(template?.providerTemplateParams.join(', ') ?? '')
  const [preview, setPreview] = useState<string | null>(null)
  const { busy, error, run } = useAction()

  const doPreview = async () => {
    const r = await run(() =>
      api.post<{ text: string; missingVariables: string[] }>('/api/templates/render', {
        body,
        variables: { Name: 'Asha Raman', FirstName: 'Asha', City: 'Chennai', Email: 'asha@example.com', Company: 'Raman Traders' },
      }),
    )
    if (r) setPreview(r.text + (r.missingVariables.length ? `\n\n(Missing values: ${r.missingVariables.join(', ')})` : ''))
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const payload = {
      name, body, channel, subject: channel === 'Email' ? subject : null, category: category || null, mediaUrl: mediaUrl || null, providerTemplateName: providerName || null, language,
      providerTemplateParams: params.split(',').map((p) => p.trim()).filter(Boolean),
    }
    const ok = await run(() => (template ? api.put(`/api/templates/${template.id}`, payload) : api.post('/api/templates', payload)))
    if (ok !== undefined) onSaved()
  }

  return (
    <Modal title={template ? 'Edit template' : 'New template'} onClose={onClose} wide>
      <form className="form" onSubmit={submit}>
        <ErrorBanner error={error} />
        <div className="form-row">
          <Field label="Name">
            <input value={name} onChange={(e) => setName(e.target.value)} required />
          </Field>
          <Field label="Category">
            <input value={category} onChange={(e) => setCategory(e.target.value)} placeholder="Marketing, Utility…" />
          </Field>
        </div>
        <Field label="Channel" hint={channel === 'Email' ? 'Email templates are used for tutor recruitment. An unsubscribe link is added to every email.' : undefined}>
          <select value={channel} onChange={(e) => setChannel(e.target.value as RecruitmentChannel)}>
            <option value="WhatsApp">WhatsApp</option>
            <option value="Email">Email</option>
          </select>
        </Field>
        {channel === 'Email' && (
          <Field label="Subject">
            <input value={subject} onChange={(e) => setSubject(e.target.value)} maxLength={300} required />
          </Field>
        )}
        <Field label="Message" hint={PLACEHOLDER_HELP}>
          <textarea rows={6} value={body} onChange={(e) => setBody(e.target.value)} required />
        </Field>
        <div className="form-row">
          <button type="button" className="btn" onClick={doPreview} disabled={!body}>
            Preview with sample contact
          </button>
        </div>
        {preview && <pre className="preview-bubble">{preview}</pre>}
        {channel === 'WhatsApp' && <><Field label="Default attachment URL (optional)">
          <input value={mediaUrl} onChange={(e) => setMediaUrl(e.target.value)} placeholder="/media/brochure.pdf or https://…" />
        </Field>
        <details>
          <summary>Meta Cloud API approved template (optional)</summary>
          <p className="small muted">
            Business-initiated messages outside the 24-hour window must use a template approved in WhatsApp Manager. Map its {'{{1}}'}, {'{{2}}'}…
            parameters to placeholders in order.
          </p>
          <div className="form-row">
            <Field label="Approved template name">
              <input value={providerName} onChange={(e) => setProviderName(e.target.value)} />
            </Field>
            <Field label="Language code">
              <input value={language} onChange={(e) => setLanguage(e.target.value)} />
            </Field>
          </div>
          <Field label="Parameter mapping" hint="e.g. FirstName, City">
            <input value={params} onChange={(e) => setParams(e.target.value)} />
          </Field>
        </details></>}
        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose}>Cancel</button>
          <button className="btn btn-primary" disabled={busy}>Save</button>
        </div>
      </form>
    </Modal>
  )
}
