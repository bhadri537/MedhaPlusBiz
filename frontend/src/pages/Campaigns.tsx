import { useState } from 'react'
import { Link } from 'react-router-dom'
import { api, qs } from '../api'
import { Empty, ErrorBanner, PageHeader, Pager, StatusBadge, fmtDate, useLoad } from '../components/ui'
import type { Campaign, Paged } from '../types'

export default function CampaignsPage() {
  const [page, setPage] = useState(1)
  const [status, setStatus] = useState('')
  const list = useLoad(() => api.get<Paged<Campaign>>(`/api/campaigns${qs({ page, status, pageSize: 20 })}`), [page, status])

  return (
    <>
      <PageHeader
        title="Campaigns"
        subtitle="Bulk and group sends with their delivery progress."
        actions={
          <Link className="btn btn-primary" to="/send">
            New campaign
          </Link>
        }
      />
      <ErrorBanner error={list.error} />
      <div className="filters">
        <select value={status} onChange={(e) => { setStatus(e.target.value); setPage(1) }}>
          <option value="">All statuses</option>
          {['Draft', 'Approved', 'Running', 'Completed', 'Cancelled'].map((s) => (
            <option key={s}>{s}</option>
          ))}
        </select>
        <button className="btn" onClick={list.reload}>
          Refresh
        </button>
      </div>
      <div className="card">
        {list.data?.items.length === 0 ? (
          <Empty>No campaigns yet.</Empty>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>Name</th>
                  <th>Status</th>
                  <th className="hide-sm">Provider</th>
                  <th>Progress</th>
                  <th className="hide-sm">Created</th>
                </tr>
              </thead>
              <tbody>
                {list.data?.items.map((c) => (
                  <tr key={c.id}>
                    <td>
                      <Link to={`/campaigns/${c.id}`}>{c.name}</Link>
                    </td>
                    <td>
                      <StatusBadge status={c.status} />
                    </td>
                    <td className="hide-sm">{c.provider}</td>
                    <td>{c.stats && <Progress c={c} />}</td>
                    <td className="hide-sm">{fmtDate(c.createdAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {list.data && <Pager page={list.data.page} pageSize={list.data.pageSize} total={list.data.total} onPage={setPage} />}
      </div>
    </>
  )
}

export function Progress({ c }: { c: Campaign }) {
  const s = c.stats!
  const done = s.sent + s.delivered + s.read
  const eligible = s.total - s.skipped - s.cancelled
  return (
    <div className="progress-cell" title={`${done} sent of ${eligible} eligible · ${s.failed} failed · ${s.skipped} skipped`}>
      <div className="progress">
        <span style={{ width: `${eligible ? (done / eligible) * 100 : 0}%` }} />
      </div>
      <span className="small muted">
        {done}/{eligible} sent{s.failed ? ` · ${s.failed} failed` : ''}
        {s.awaitingManual ? ` · ${s.awaitingManual} to send manually` : ''}
      </span>
    </div>
  )
}
