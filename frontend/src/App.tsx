import { useState } from 'react'
import { Navigate, NavLink, Route, Routes, useLocation } from 'react-router-dom'
import { useAuth } from './auth'
import CampaignDetailPage from './pages/CampaignDetail'
import CampaignsPage from './pages/Campaigns'
import ChannelsPage from './pages/Channels'
import ComposePage from './pages/Compose'
import ContactsPage from './pages/Contacts'
import DashboardPage from './pages/Dashboard'
import GroupsPage from './pages/Groups'
import LoginPage from './pages/Login'
import MessagesPage from './pages/Messages'
import RecruitmentPage from './pages/Recruitment'
import SettingsPage from './pages/Settings'
import TemplatesPage from './pages/Templates'

const nav = [
  { to: '/', label: 'Dashboard', end: true },
  { to: '/send', label: 'Send messages' },
  { to: '/campaigns', label: 'Campaigns' },
  { to: '/messages', label: 'Messages' },
  { to: '/contacts', label: 'Contacts' },
  { to: '/groups', label: 'Groups' },
  { to: '/recruitment', label: 'Tutor recruitment' },
  { to: '/templates', label: 'Templates' },
  { to: '/channels', label: 'Channel reader' },
  { to: '/settings', label: 'Settings & API' },
]

export default function App() {
  const { user, logout } = useAuth()
  const [menuOpen, setMenuOpen] = useState(false)
  const location = useLocation()

  if (!user) {
    return (
      <Routes>
        <Route path="/login" element={<LoginPage />} />
        <Route path="*" element={<Navigate to="/login" state={{ from: location.pathname }} replace />} />
      </Routes>
    )
  }

  return (
    <div className={`shell ${menuOpen ? 'menu-open' : ''}`}>
      <aside className="sidebar">
        <div className="brand">
          <img src="/favicon.svg" alt="" width={28} height={28} />
          <span>MedhaPlus</span>
        </div>
        <nav>
          {nav.map((n) => (
            <NavLink key={n.to} to={n.to} end={n.end} onClick={() => setMenuOpen(false)}>
              {n.label}
            </NavLink>
          ))}
        </nav>
        <div className="sidebar-foot">
          <div className="muted small">
            {user.displayName} · {user.role}
          </div>
          <button className="btn btn-sm" onClick={logout}>
            Sign out
          </button>
        </div>
      </aside>
      <div className="main">
        <header className="topbar">
          <button className="btn-icon menu-toggle" aria-label="Menu" onClick={() => setMenuOpen((o) => !o)}>
            ☰
          </button>
          <span className="topbar-title">MedhaPlus Messaging</span>
        </header>
        <main className="content">
          <Routes>
            <Route path="/" element={<DashboardPage />} />
            <Route path="/send" element={<ComposePage />} />
            <Route path="/campaigns" element={<CampaignsPage />} />
            <Route path="/campaigns/:id" element={<CampaignDetailPage />} />
            <Route path="/messages" element={<MessagesPage />} />
            <Route path="/contacts" element={<ContactsPage />} />
            <Route path="/groups" element={<GroupsPage />} />
            <Route path="/recruitment" element={<RecruitmentPage />} />
            <Route path="/templates" element={<TemplatesPage />} />
            <Route path="/channels" element={<ChannelsPage />} />
            <Route path="/settings" element={<SettingsPage />} />
            <Route path="/login" element={<Navigate to="/" replace />} />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
        </main>
      </div>
      {menuOpen && <div className="scrim" onClick={() => setMenuOpen(false)} />}
    </div>
  )
}
