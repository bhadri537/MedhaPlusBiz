import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { api } from '../../api'
import { ErrorBanner, Field, Modal, Notice, useAction, useLoad } from '../../components/ui'
import type { ChannelPlan, RecruitmentChannel, SendPlan, Template } from '../../types'

const HELP = 'Placeholders: {Name}, {FirstName}, {City}, {Email}, {Phone}. Add a fallback with {City|your city}.'

export default function SendDialog({ contactIds, channels, onClose, onSent }: {
  contactIds: string[]
  channels: RecruitmentChannel[]
  onClose: () => void
  onSent: () => void
}) {
  const templates = useLoad(() => api.get<Template[]>('/api/templates'))
  return (
    <Modal title={`Message ${contactIds.length} ${contactIds.length === 1 ? 'contact' : 'contacts'}`} onClose={onClose} wide>
      <ErrorBanner error={templates.error} />
      {templates.data && <SendForm contactIds={contactIds} initial={channels} templates={templates.data} onClose={onClose} onSent={onSent} />}
    </Modal>
  )
}

/** The recruitment template of a channel comes first, so it is the one filled in. */
const forChannel = (templates: Template[], channel: RecruitmentChannel) =>
  templates.filter((t) => t.channel === channel).sort((a, b) => Number(b.category === 'Tutor recruitment') - Number(a.category === 'Tutor recruitment'))

function SendForm({ contactIds, initial, templates, onClose, onSent }: {
  contactIds: string[]
  initial: RecruitmentChannel[]
  templates: Template[]
  onClose: () => void
  onSent: () => void
}) {
  const navigate = useNavigate()
  const emails = forChannel(templates, 'Email')
  const texts = forChannel(templates, 'WhatsApp')
  const [form, setForm] = useState({
    email: initial.includes('Email'),
    whatsApp: initial.includes('WhatsApp'),
    emailSubject: emails[0]?.subject ?? '',
    emailBody: emails[0]?.body ?? '',
    whatsAppBody: texts[0]?.body ?? '',
  })
  const [plan, setPlan] = useState<SendPlan | null>(null)
  const { busy, error, run } = useAction()

  // Any change makes the preview out of date, so it has to be checked again before sending.
  const change = (patch: Partial<typeof form>) => {
    setForm({ ...form, ...patch })
    setPlan(null)
  }
  const body = { contactIds, ...form }
  const ready = (plan?.email?.ready ?? 0) + (plan?.whatsApp?.ready ?? 0)

  const preview = async () => {
    const p = await run(() => api.post<SendPlan>('/api/recruitment/send/preview', body))
    if (p) setPlan(p)
  }
  const send = async () => {
    const r = await run(() => api.post<{ emails: number; whatsApp: number }>('/api/recruitment/send', body))
    if (!r) return
    onSent()
    navigate(`/recruitment?tab=${r.whatsApp > 0 ? 'whatsapp' : 'history'}`)
  }

  const picker = (list: Template[], apply: (t: Template) => void) => (
    <Field label="Start from template">
      <select defaultValue={list[0]?.id ?? ''} onChange={(e) => { const t = list.find((x) => x.id === e.target.value); if (t) apply(t) }}>
        {list.length === 0 && <option value="">No templates</option>}
        {list.map((t) => (
          <option key={t.id} value={t.id}>
            {t.name}
          </option>
        ))}
      </select>
    </Field>
  )

  return (
    <div className="form">
      <div className="inline">
        <label className="checkbox">
          <input type="checkbox" checked={form.email} onChange={(e) => change({ email: e.target.checked })} />
          Email
        </label>
        <label className="checkbox">
          <input type="checkbox" checked={form.whatsApp} onChange={(e) => change({ whatsApp: e.target.checked })} />
          WhatsApp
        </label>
        <Link className="small" to="/templates">
          Edit templates
        </Link>
      </div>
      {form.email && (
        <>
          <h3>Email</h3>
          {picker(emails, (t) => change({ emailSubject: t.subject ?? '', emailBody: t.body }))}
          <Field label="Subject">
            <input value={form.emailSubject} maxLength={300} onChange={(e) => change({ emailSubject: e.target.value })} />
          </Field>
          <Field label="Email message" hint={`${HELP} An unsubscribe link is added.`}>
            <textarea rows={8} value={form.emailBody} onChange={(e) => change({ emailBody: e.target.value })} />
          </Field>
        </>
      )}
      {form.whatsApp && (
        <>
          <h3>WhatsApp</h3>
          {picker(texts, (t) => change({ whatsAppBody: t.body }))}
          <Field label="WhatsApp message" hint={HELP}>
            <textarea rows={6} value={form.whatsAppBody} onChange={(e) => change({ whatsAppBody: e.target.value })} />
          </Field>
        </>
      )}
      {plan?.email && <PlanView title="Email" plan={plan.email} />}
      {plan?.whatsApp && <PlanView title="WhatsApp" plan={plan.whatsApp} />}
      {plan?.blocker && <Notice kind="warn">{plan.blocker}</Notice>}
      <ErrorBanner error={error} />
      <div className="form-actions">
        <button className="btn" onClick={onClose}>
          Cancel
        </button>
        <button className={plan ? 'btn' : 'btn btn-primary'} disabled={busy || (!form.email && !form.whatsApp)} onClick={preview}>
          Preview
        </button>
        {plan && (
          <button className="btn btn-primary" disabled={busy || ready === 0 || !!plan.blocker} onClick={send}>
            {sendLabel(plan)}
          </button>
        )}
      </div>
    </div>
  )
}

const sendLabel = (p: SendPlan) => {
  const emails = p.email?.ready ? `Send ${p.email.ready} ${p.email.ready === 1 ? 'email' : 'emails'}` : ''
  const chats = p.whatsApp?.ready ? `${emails ? 'prepare' : 'Prepare'} ${p.whatsApp.ready} WhatsApp ${p.whatsApp.ready === 1 ? 'chat' : 'chats'}` : ''
  return [emails, chats].filter(Boolean).join(' and ') || 'Nobody to message'
}

export function PlanView({ title, plan }: { title: string; plan: ChannelPlan }) {
  const reasons = Object.entries(
    plan.skipped.reduce<Record<string, string[]>>((acc, s) => {
      ;(acc[s.reason] ??= []).push(s.name)
      return acc
    }, {}),
  )
  const sample = plan.samples[0]
  return (
    <div className="card">
      <h3>
        {title}: {plan.ready} ready{plan.skipped.length > 0 && `, ${plan.skipped.length} left out`}
      </h3>
      {reasons.length > 0 && (
        <ul className="small">
          {reasons.map(([reason, names]) => (
            <li key={reason}>
              {reason}: {names.slice(0, 5).join(', ')}
              {names.length > 5 && ` and ${names.length - 5} more`}
            </li>
          ))}
        </ul>
      )}
      {plan.missingVariables.length > 0 && (
        <Notice kind="warn">Some contacts have no value for {plan.missingVariables.map((v) => `{${v}}`).join(', ')}, so it is left blank for them.</Notice>
      )}
      {sample && (
        <>
          <p className="small muted">Example for {sample.name}:</p>
          <div className="preview-bubble">
            {sample.subject && <strong>{sample.subject + '\n\n'}</strong>}
            {sample.body}
          </div>
        </>
      )}
    </div>
  )
}
