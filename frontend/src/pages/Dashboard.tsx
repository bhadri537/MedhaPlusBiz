import { Link } from 'react-router-dom'
import { api, download } from '../api'
import { BarChart, HBarList } from '../components/BarChart'
import { Empty, ErrorBanner, PageHeader, Stat, StatusBadge, fmtDay, useLoad } from '../components/ui'
import type { Dashboard } from '../types'

export default function DashboardPage() {
  const { data, error, reload } = useLoad(() => api.get<Dashboard>('/api/dashboard?days=14'))

  const s = data?.messagesByStatus
  const sent = s ? s.Sent + s.Delivered + s.Read : 0
  const apiCalls = data?.apiUsage.reduce((a, u) => a + u.count, 0) ?? 0
  const apiByCaller = Object.entries(
    (data?.apiUsage ?? []).reduce<Record<string, number>>((acc, u) => ({ ...acc, [u.caller]: (acc[u.caller] ?? 0) + u.count }), {}),
  ).sort((a, b) => b[1] - a[1])

  return (
    <>
      <PageHeader
        title="Dashboard"
        subtitle="Last 14 days"
        actions={
          <>
            <button className="btn" onClick={reload}>
              Refresh
            </button>
            <button className="btn" onClick={() => download('/api/dashboard/report?format=csv&days=30')}>
              Daily report (CSV)
            </button>
            <button className="btn" onClick={() => download('/api/dashboard/report?format=json&days=30')}>
              Full report (JSON)
            </button>
          </>
        }
      />
      <ErrorBanner error={error} />
      {data && s && (
        <>
          <div className="stats-grid">
            <Stat label="Contacts" value={data.contacts} hint={`${data.optedOut} opted out`} />
            <Stat label="Groups" value={data.groups} />
            <Stat label="Messages sent" value={sent} hint={`${s.Read} read`} />
            <Stat label="Delivered" value={s.Delivered + s.Read} />
            <Stat label="Failed" value={s.Failed} hint={s.Failed > 0 ? <Link to="/messages?status=Failed">Review failures</Link> : undefined} />
            <Stat label="Awaiting manual send" value={s.AwaitingManualSend} hint={s.AwaitingManualSend > 0 ? <Link to="/messages?status=AwaitingManualSend">Open queue</Link> : undefined} />
            <Stat label="Channel messages" value={data.channelMessages} hint={`${data.channels} channels`} />
            <Stat label="API calls (14d)" value={apiCalls} />
          </div>

          <div className="grid-2">
            <div className="card">
              <BarChart
                title="Messages sent per day"
                valueLabel="sent"
                data={data.daily.map((d) => ({
                  label: new Date(d.day).toLocaleDateString(undefined, { day: 'numeric', month: 'short' }),
                  value: d.sent,
                  detail: `${d.delivered} delivered · ${d.read} read · ${d.failed} failed`,
                }))}
              />
            </div>
            <div className="card">
              <h3>All messages by status</h3>
              <HBarList
                items={Object.entries(s)
                  .filter(([, v]) => v > 0)
                  .map(([k, v]) => ({ label: k === 'AwaitingManualSend' ? 'Awaiting manual send' : k, value: v }))}
              />
              {Object.values(s).every((v) => v === 0) && <Empty>No messages yet.</Empty>}
            </div>
          </div>

          <div className="card">
            <div className="card-head">
              <h3>Bulk messaging history</h3>
              <Link to="/campaigns">All campaigns</Link>
            </div>
            {data.recentCampaigns.length === 0 ? (
              <Empty>
                No campaigns yet. <Link to="/send">Send your first message</Link>.
              </Empty>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Campaign</th>
                      <th>Status</th>
                      <th>Created</th>
                      <th className="num">Recipients</th>
                      <th className="num">Sent</th>
                      <th className="num">Delivered</th>
                      <th className="num">Read</th>
                      <th className="num">Failed</th>
                      <th className="num">Skipped</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.recentCampaigns.map((c) => (
                      <tr key={c.id}>
                        <td>
                          <Link to={`/campaigns/${c.id}`}>{c.name}</Link>
                        </td>
                        <td>
                          <StatusBadge status={c.status} />
                        </td>
                        <td>{fmtDay(c.createdAt)}</td>
                        <td className="num">{c.total}</td>
                        <td className="num">{c.sent}</td>
                        <td className="num">{c.delivered}</td>
                        <td className="num">{c.read}</td>
                        <td className="num">{c.failed}</td>
                        <td className="num">{c.skipped}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          <div className="grid-2">
            <div className="card">
              <div className="card-head">
                <h3>Channel statistics</h3>
                <Link to="/channels">Channel reader</Link>
              </div>
              {data.channelStats.length === 0 ? (
                <Empty>No channels yet.</Empty>
              ) : (
                <div className="table-wrap">
                  <table className="table compact">
                    <thead>
                      <tr>
                        <th>Channel</th>
                        <th className="num">Messages</th>
                        <th className="num">With links</th>
                        <th className="num">With media</th>
                        <th>Top category</th>
                        <th>Latest</th>
                      </tr>
                    </thead>
                    <tbody>
                      {data.channelStats.map((c) => {
                        const top = Object.entries(c.categories).sort((a, b) => b[1] - a[1])[0]
                        return (
                          <tr key={c.channelId}>
                            <td>{c.channel}</td>
                            <td className="num">{c.messages}</td>
                            <td className="num">{c.withLinks}</td>
                            <td className="num">{c.withMedia}</td>
                            <td>{top ? `${top[0]} (${top[1]})` : '—'}</td>
                            <td>{fmtDay(c.lastMessage)}</td>
                          </tr>
                        )
                      })}
                    </tbody>
                  </table>
                </div>
              )}
            </div>
            <div className="card">
              <h3>API usage by caller (14 days)</h3>
              {apiByCaller.length === 0 ? (
                <Empty>No API calls recorded yet.</Empty>
              ) : (
                <HBarList items={apiByCaller.map(([caller, count]) => ({ label: caller, value: count }))} />
              )}
            </div>
          </div>
        </>
      )}
    </>
  )
}
