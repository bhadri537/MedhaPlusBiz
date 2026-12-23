import { useState } from 'react'
import { api, qs } from '../../api'
import { Empty, ErrorBanner, Pager, fmtDate, useLoad } from '../../components/ui'
import type { Paged, RecruitmentAudit } from '../../types'

/** "WhatsAppConfirmedSent" becomes "WhatsApp confirmed sent". */
const readable = (action: string) => {
  const words = action.replace('WhatsApp', 'Whatsapp').replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase()
  return (words[0].toUpperCase() + words.slice(1)).replace(/whatsapp/i, 'WhatsApp')
}

export default function AuditLog() {
  const [page, setPage] = useState(1)
  const { data, error } = useLoad(() => api.get<Paged<RecruitmentAudit>>(`/api/recruitment/audit${qs({ page })}`), [page])
  return (
    <>
      <ErrorBanner error={error} />
      <div className="card">
        {data?.items.length === 0 ? (
          <Empty>Nothing recorded yet.</Empty>
        ) : (
          <div className="table-wrap">
            <table className="table compact">
              <thead>
                <tr>
                  <th>Time</th>
                  <th>By</th>
                  <th>Action</th>
                  <th>Contact</th>
                  <th>Details</th>
                </tr>
              </thead>
              <tbody>
                {data?.items.map((a) => (
                  <tr key={a.id}>
                    <td className="small">{fmtDate(a.at)}</td>
                    <td className="small">{a.actor}</td>
                    <td>{readable(a.action)}</td>
                    <td>{a.contactName ?? '—'}</td>
                    <td className="small">{a.details ?? ''}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {data && <Pager page={data.page} pageSize={data.pageSize} total={data.total} onPage={setPage} />}
      </div>
    </>
  )
}
