import { useSearchParams } from 'react-router-dom'
import { PageHeader } from '../components/ui'
import AuditLog from './recruitment/AuditLog'
import Contacts from './recruitment/Contacts'
import History from './recruitment/History'
import Overview from './recruitment/Overview'
import SettingsTab from './recruitment/SettingsTab'
import WhatsAppBatches from './recruitment/WhatsAppBatches'

const tabs = [
  ['overview', 'Overview', Overview],
  ['contacts', 'Contacts', Contacts],
  ['whatsapp', 'WhatsApp batches', WhatsAppBatches],
  ['history', 'History', History],
  ['audit', 'Audit log', AuditLog],
  ['settings', 'Settings', SettingsTab],
] as const

export default function RecruitmentPage() {
  const [params, setParams] = useSearchParams()
  const tab = tabs.find(([k]) => k === params.get('tab')) ?? tabs[0]
  const Tab = tab[2]
  return (
    <>
      <PageHeader title="Tutor recruitment" subtitle="Invite tutors by email and WhatsApp, and keep track of who was contacted." />
      <div className="tabs" role="tablist">
        {tabs.map(([k, label]) => (
          <button key={k} role="tab" aria-selected={tab[0] === k} className={tab[0] === k ? 'active' : ''} onClick={() => setParams({ tab: k })}>
            {label}
          </button>
        ))}
      </div>
      <Tab />
    </>
  )
}
