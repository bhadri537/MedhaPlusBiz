import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../../api'
import { useAuth } from '../../auth'
import { ErrorBanner, Field, Notice, useAction, useLoad } from '../../components/ui'
import type { RecruitmentSettings, RecruitmentSummary } from '../../types'

export default function SettingsTab() {
  const settings = useLoad(() => api.get<RecruitmentSettings>('/api/recruitment/settings'))
  const summary = useLoad(() => api.get<RecruitmentSummary>('/api/recruitment/summary'))
  return (
    <>
      <ErrorBanner error={settings.error || summary.error} />
      {settings.data && <SettingsForm initial={settings.data} />}
      {summary.data && (
        <div className="card">
          <h3>Email service</h3>
          <ul className="plain-list">
            <li>
              Sending: {summary.data.emailConfigured ? <span className="badge badge-good">Set up</span> : <span className="badge badge-warn">Not set up</span>}
              {!summary.data.emailConfigured && <span className="small muted"> Add SMTP_HOST, SMTP_USERNAME, SMTP_PASSWORD and EMAIL_FROM to the server's .env file.</span>}
            </li>
            <li>
              Bounce reports: {summary.data.bounceWebhookConfigured ? <span className="badge badge-good">On</span> : <span className="badge badge-neutral">Off</span>}
              <span className="small muted"> Addresses refused straight away are always caught. Later bounces need a service that reports them, such as Brevo or SendGrid.</span>
            </li>
          </ul>
        </div>
      )}
      <p className="muted">
        The message texts are on the <Link to="/templates">Templates</Link> page.
      </p>
    </>
  )
}

function SettingsForm({ initial }: { initial: RecruitmentSettings }) {
  const { isAdmin } = useAuth()
  const [s, setS] = useState(initial)
  const [saved, setSaved] = useState(false)
  const { busy, error, run } = useAction()

  const field = (key: keyof RecruitmentSettings, label: string, min: number, max: number, hint: string) => (
    <Field label={label} hint={hint}>
      <input
        type="number"
        required
        min={min}
        max={max}
        disabled={!isAdmin}
        value={Number.isNaN(s[key]) ? '' : s[key]}
        onChange={(e) => {
          setS({ ...s, [key]: e.target.valueAsNumber })
          setSaved(false)
        }}
      />
    </Field>
  )

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (await run(() => api.put('/api/recruitment/settings', s))) setSaved(true)
  }

  return (
    <form className="card form narrow" onSubmit={submit}>
      <h3>WhatsApp batches</h3>
      <ErrorBanner error={error} />
      {saved && <Notice kind="success">Saved. Batches already in progress keep their size and delay.</Notice>}
      {field('batchSize', 'Contacts per batch', 1, 10, '1 to 10')}
      {field('batchDelayMinutes', 'Minutes between batches', 1, 1440, 'Counted from the last message opened in the previous batch')}
      {field('dailyMessageLimit', 'WhatsApp message limit', 100, 500, '100 to 500 in any 24 hours')}
      <h3>Both channels</h3>
      {field('duplicateWindowDays', 'Days before the same contact can be sent another advertisement', 0, 365, 'Checked separately for email and WhatsApp. 0 turns the check off.')}
      {isAdmin && (
        <div className="form-actions">
          <button className="btn btn-primary" disabled={busy}>
            Save
          </button>
        </div>
      )}
    </form>
  )
}
