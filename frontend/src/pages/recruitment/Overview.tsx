import { Link } from 'react-router-dom'
import { api } from '../../api'
import { ErrorBanner, Notice, Stat, fmtDate, useLoad } from '../../components/ui'
import type { RecruitmentSummary, WhatsAppQueue } from '../../types'
import { QueueProgress } from './WhatsAppBatches'

export default function Overview() {
  const summary = useLoad(() => api.get<RecruitmentSummary>('/api/recruitment/summary'))
  const queue = useLoad(() => api.get<WhatsAppQueue | undefined>('/api/recruitment/whatsapp-queue'))
  const s = summary.data
  const invalid = <Link to="/recruitment?tab=contacts&invalid=1">Review and correct</Link>
  const failed = (channel: string) => <Link to={`/recruitment?tab=history&channel=${channel}&status=AnyFailure`}>See failures</Link>

  return (
    <>
      <ErrorBanner error={summary.error || queue.error} />
      {s && (
        <>
          {!s.emailConfigured && (
            <Notice kind="warn">
              <div>
                <strong>Email is not set up yet.</strong> Add the SMTP settings to the server's .env file and restart the app. WhatsApp works without them.
              </div>
            </Notice>
          )}
          <div className="stats-grid">
            <Stat label="Recruitment contacts" value={s.contacts} hint={`${s.activeContacts} active · ${s.optedOut} opted out`} />
            <Stat label="Without consent" value={s.withoutConsent} hint="Cannot be messaged yet" />
            <Stat label="Invalid emails" value={s.invalidEmails} hint={s.invalidEmails > 0 ? invalid : undefined} />
            <Stat label="Invalid mobile numbers" value={s.invalidMobiles} hint={s.invalidMobiles > 0 ? invalid : undefined} />
          </div>
          <div className="grid-2">
            <div className="card">
              <h3>Email</h3>
              <div className="stats-grid">
                <Stat label="Sent" value={s.emailsSent} />
                <Stat label="Failed" value={s.emailsFailed} hint={s.emailsFailed > 0 ? failed('Email') : undefined} />
                <Stat label="Being sent" value={s.emailsWaiting} />
                <Stat label="Contacts pending" value={s.pendingEmail} />
              </div>
              <p className="small muted">Last sent: {fmtDate(s.lastEmailSentAt)}</p>
            </div>
            <div className="card">
              <h3>WhatsApp</h3>
              <div className="stats-grid">
                <Stat label="Opened" value={s.whatsAppInitiated} hint="Link opened in WhatsApp" />
                <Stat label="Confirmed sent" value={s.whatsAppConfirmed} />
                <Stat label="Failed" value={s.whatsAppFailed} hint={s.whatsAppFailed > 0 ? failed('WhatsApp') : undefined} />
                <Stat label="Contacts pending" value={s.pendingWhatsApp} />
              </div>
              <p className="small muted">
                Last confirmed: {fmtDate(s.lastWhatsAppSentAt)} · Last opened: {fmtDate(s.lastWhatsAppOpenedAt)} · {s.whatsAppUsedToday} of{' '}
                {s.whatsAppDailyLimit} used in the last 24 hours
              </p>
            </div>
          </div>
          <div className="card">
            <div className="card-head">
              <h3>WhatsApp batch progress</h3>
              {queue.data && <Link to="/recruitment?tab=whatsapp">Continue</Link>}
            </div>
            {queue.data ? <QueueProgress queue={queue.data} /> : <p className="muted">No WhatsApp batches in progress.</p>}
          </div>
        </>
      )}
    </>
  )
}
