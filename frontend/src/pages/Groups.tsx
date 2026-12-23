import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, qs } from '../api'
import { useAuth } from '../auth'
import { Empty, ErrorBanner, Field, Modal, Notice, PageHeader, StatusBadge, useAction, useLoad } from '../components/ui'
import type { AutoGroupResult, Contact, Group, GroupMember, GroupType, Paged, Provider } from '../types'

export default function GroupsPage() {
  const { canWrite } = useAuth()
  const navigate = useNavigate()
  const groups = useLoad(() => api.get<Group[]>('/api/groups'))
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [creating, setCreating] = useState(false)
  const [automatic, setAutomatic] = useState(false)
  const [version, setVersion] = useState(0)
  const selected = groups.data?.find((g) => g.id === selectedId) ?? groups.data?.[0] ?? null

  return (
    <>
      <PageHeader
        title="Groups"
        subtitle="App-managed groups send each member an individual, personalised message. WhatsApp groups use the official Meta Groups API."
        actions={
          canWrite && (
            <>
              <button className="btn" onClick={() => setAutomatic(true)}>
                Automatic groups
              </button>
              <button className="btn btn-primary" onClick={() => setCreating(true)}>
                New group
              </button>
            </>
          )
        }
      />
      <ErrorBanner error={groups.error} />
      <div className="split">
        <div className="card list-pane">
          {groups.data?.length === 0 && <Empty>No groups yet.</Empty>}
          <ul className="select-list">
            {groups.data?.map((g) => (
              <li key={g.id}>
                <button className={selected?.id === g.id ? 'active' : ''} onClick={() => setSelectedId(g.id)}>
                  <span>{g.name}</span>
                  <span className="muted small">
                    {g.memberCount} members · {g.isAutomatic ? 'Automatic' : g.type === 'AppManaged' ? 'App-managed' : 'WhatsApp group'}
                  </span>
                </button>
              </li>
            ))}
          </ul>
        </div>
        {selected && (
          <GroupDetail
            key={`${selected.id}:${version}`}
            group={selected}
            canWrite={canWrite}
            onChanged={groups.reload}
            onSend={() => navigate('/send', { state: { groupIds: [selected.id] } })}
          />
        )}
      </div>
      {automatic && (
        <AutomaticGroups
          onClose={() => setAutomatic(false)}
          onApplied={() => {
            setAutomatic(false)
            setVersion((v) => v + 1)
            groups.reload()
          }}
        />
      )}
      {creating && (
        <CreateGroup
          onClose={() => setCreating(false)}
          onCreated={(g) => {
            setCreating(false)
            setSelectedId(g.id)
            groups.reload()
          }}
        />
      )}
    </>
  )
}

function GroupDetail({ group, canWrite, onChanged, onSend }: { group: Group; canWrite: boolean; onChanged: () => void; onSend: () => void }) {
  const members = useLoad(() => api.get<GroupMember[]>(`/api/groups/${group.id}/members`), [group.id])
  const [adding, setAdding] = useState(false)
  const [invite, setInvite] = useState(false)
  const action = useAction()

  const remove = async (contactId: string) => {
    await action.run(() => api.del(`/api/groups/${group.id}/members/${contactId}`))
    members.reload()
    onChanged()
  }
  const del = async () => {
    if (!confirm(`Delete group "${group.name}"? Contacts are kept.`)) return
    await action.run(() => api.del(`/api/groups/${group.id}`))
    onChanged()
  }
  const refreshLink = async (reset: boolean) => {
    if (reset && !confirm('Resetting invalidates the current invite link. Continue?')) return
    await action.run(() => api.post(`/api/groups/${group.id}/invite-link${qs({ reset })}`))
    onChanged()
  }

  return (
    <div className="card detail-pane">
      <div className="card-head">
        <div>
          <h2>{group.name}</h2>
          <p className="muted">{group.description}</p>
        </div>
        {canWrite && (
          <div className="actions">
            <button className="btn btn-primary" onClick={onSend} disabled={group.memberCount === 0 && group.type === 'AppManaged'}>
              Send message
            </button>
            <button className="btn" onClick={() => setAdding(true)}>
              Add members
            </button>
            <button className="btn btn-danger" onClick={del}>
              Delete
            </button>
          </div>
        )}
      </div>
      <ErrorBanner error={members.error || action.error} />
      {group.type === 'WhatsAppGroup' && (
        <Notice>
          <div>
            <strong>WhatsApp group</strong> (Groups API id <span className="mono">{group.externalGroupId}</span>). Members join only by tapping the invite
            link themselves, which records their consent.
          </div>
          <div className="invite-row">
            <span className="mono">{group.inviteLink ?? 'Invite link not received yet'}</span>
            {canWrite && (
              <>
                <button className="btn btn-sm" onClick={() => refreshLink(false)}>
                  Refresh link
                </button>
                <button className="btn btn-sm" onClick={() => refreshLink(true)}>
                  Reset link
                </button>
                <button className="btn btn-sm btn-primary" disabled={!group.inviteLink} onClick={() => setInvite(true)}>
                  Send invites
                </button>
              </>
            )}
          </div>
        </Notice>
      )}
      {members.data?.length === 0 ? (
        <Empty>This group has no members yet.</Empty>
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Name</th>
                <th>Phone</th>
                <th className="hide-sm">City</th>
                <th>Consent</th>
                {group.type === 'WhatsAppGroup' && <th>Invite</th>}
                {canWrite && <th />}
              </tr>
            </thead>
            <tbody>
              {members.data?.map((m) => (
                <tr key={m.contactId} className={m.optedOutAt ? 'row-muted' : ''}>
                  <td>{m.name}</td>
                  <td className="mono">{m.phone}</td>
                  <td className="hide-sm">{m.city ?? '—'}</td>
                  <td>
                    {m.optedOutAt ? <span className="badge badge-bad">Opted out</span> : m.consentGiven ? <span className="badge badge-good">Yes</span> : <span className="badge badge-warn">No</span>}
                  </td>
                  {group.type === 'WhatsAppGroup' && (
                    <td>
                      <StatusBadge status={m.inviteStatus} />
                    </td>
                  )}
                  {canWrite && (
                    <td className="row-actions">
                      <button className="btn btn-sm" onClick={() => remove(m.contactId)}>
                        Remove
                      </button>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {adding && (
        <ContactPicker
          exclude={new Set(members.data?.map((m) => m.contactId))}
          onClose={() => setAdding(false)}
          onPick={async (ids) => {
            await action.run(() => api.post(`/api/groups/${group.id}/members`, { ids }))
            setAdding(false)
            members.reload()
            onChanged()
          }}
        />
      )}
      {invite && <InviteDialog group={group} onClose={() => setInvite(false)} onSent={() => { setInvite(false); members.reload() }} />}
    </div>
  )
}

export function ContactPicker({ exclude, onClose, onPick }: { exclude?: Set<string>; onClose: () => void; onPick: (ids: string[]) => void }) {
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [picked, setPicked] = useState<Set<string>>(new Set())
  const list = useLoad(() => api.get<Paged<Contact>>(`/api/contacts${qs({ search: query, pageSize: 100 })}`), [query])
  const items = list.data?.items.filter((c) => !exclude?.has(c.id)) ?? []
  return (
    <Modal title="Select contacts" onClose={onClose}>
      <form className="filters" onSubmit={(e) => { e.preventDefault(); setQuery(search) }}>
        <input placeholder="Search contacts" value={search} onChange={(e) => setSearch(e.target.value)} autoFocus />
        <button className="btn">Search</button>
        <button type="button" className="btn" onClick={() => setPicked(new Set(items.map((c) => c.id)))}>
          Select all shown
        </button>
      </form>
      <div className="picker">
        {items.map((c) => (
          <label key={c.id} className="picker-row">
            <input
              type="checkbox"
              checked={picked.has(c.id)}
              onChange={(e) =>
                setPicked((s) => {
                  const n = new Set(s)
                  if (e.target.checked) n.add(c.id)
                  else n.delete(c.id)
                  return n
                })
              }
            />
            <span>{c.name}</span>
            <span className="muted mono small">{c.phone}</span>
            {c.optedOutAt && <span className="badge badge-bad">Opted out</span>}
          </label>
        ))}
        {items.length === 0 && <Empty>No matching contacts.</Empty>}
      </div>
      <div className="form-actions">
        <button className="btn" onClick={onClose}>
          Cancel
        </button>
        <button className="btn btn-primary" disabled={picked.size === 0} onClick={() => onPick([...picked])}>
          Add {picked.size || ''}
        </button>
      </div>
    </Modal>
  )
}

function AutomaticGroups({ onClose, onApplied }: { onClose: () => void; onApplied: () => void }) {
  const plan = useLoad(() => api.get<AutoGroupResult>('/api/groups/automatic'))
  const { busy, error, run } = useAction()
  const apply = async () => {
    if (await run(() => api.post<AutoGroupResult>('/api/groups/automatic'))) onApplied()
  }
  return (
    <Modal title="Automatic groups" onClose={onClose}>
      <p className="muted">
        Each contact is placed in one group: the most specific combination of city, class and subject that enough contacts share. Small places are
        combined by state. Updating replaces any changes made by hand to these groups. Groups you created yourself stay as they are.
      </p>
      <ErrorBanner error={plan.error || error} />
      {plan.data?.groups.length === 0 && <Empty>Add contacts first.</Empty>}
      {plan.data && plan.data.groups.length > 0 && (
        <div className="table-wrap">
          <table className="table compact">
            <thead>
              <tr>
                <th>Group</th>
                <th className="num">Contacts</th>
                <th />
              </tr>
            </thead>
            <tbody>
              {plan.data.groups.map((g) => (
                <tr key={g.name}>
                  <td>{g.name}</td>
                  <td className="num">{g.members}</td>
                  <td>{g.isNew && <span className="badge badge-info">New</span>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {plan.data && plan.data.removed.length > 0 && <Notice kind="warn">No longer needed and will be deleted: {plan.data.removed.join(', ')}</Notice>}
      <div className="form-actions">
        <button className="btn" onClick={onClose}>
          Cancel
        </button>
        <button className="btn btn-primary" disabled={busy || !plan.data?.groups.length} onClick={apply}>
          {busy ? 'Updating…' : 'Create or update groups'}
        </button>
      </div>
    </Modal>
  )
}

function CreateGroup({ onClose, onCreated }: { onClose: () => void; onCreated: (g: Group) => void }) {
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [type, setType] = useState<GroupType>('AppManaged')
  const [approval, setApproval] = useState(false)
  const providers = useLoad(() => api.get<Provider[]>('/api/providers'))
  const metaReady = providers.data?.some((p) => p.capabilities.officialGroups && p.isConfigured)
  const { busy, error, run } = useAction()

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const g = await run(() => api.post<Group>('/api/groups', { name, description, type, joinApprovalRequired: approval }))
    if (g) onCreated(g)
  }
  return (
    <Modal title="New group" onClose={onClose}>
      <form className="form" onSubmit={submit}>
        <ErrorBanner error={error} />
        <Field label="Name">
          <input value={name} onChange={(e) => setName(e.target.value)} required autoFocus />
        </Field>
        <Field label="Description">
          <input value={description} onChange={(e) => setDescription(e.target.value)} />
        </Field>
        <Field label="Type">
          <div className="radio-cards">
            <label className={type === 'AppManaged' ? 'active' : ''}>
              <input type="radio" checked={type === 'AppManaged'} onChange={() => setType('AppManaged')} />
              <strong>App-managed group</strong>
              <span className="muted small">Each member gets an individual personalised message. Works with every provider.</span>
            </label>
            <label className={type === 'WhatsAppGroup' ? 'active' : ''}>
              <input type="radio" checked={type === 'WhatsAppGroup'} onChange={() => setType('WhatsAppGroup')} disabled={!metaReady} />
              <strong>WhatsApp group (Groups API)</strong>
              <span className="muted small">
                A real WhatsApp group joined through an invite link. {metaReady ? 'Up to 8 participants.' : 'Needs Meta Cloud API with an Official Business Account.'}
              </span>
            </label>
          </div>
        </Field>
        {type === 'WhatsAppGroup' && (
          <label className="checkbox">
            <input type="checkbox" checked={approval} onChange={(e) => setApproval(e.target.checked)} />
            Require approval for join requests
          </label>
        )}
        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose}>
            Cancel
          </button>
          <button className="btn btn-primary" disabled={busy}>
            Create
          </button>
        </div>
      </form>
    </Modal>
  )
}

function InviteDialog({ group, onClose, onSent }: { group: Group; onClose: () => void; onSent: () => void }) {
  const [message, setMessage] = useState('Hi {FirstName}, you are invited to join our WhatsApp group "{GroupName}": {InviteLink}')
  const navigate = useNavigate()
  const { busy, error, run } = useAction()
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const c = await run(() => api.post<{ id: string }>(`/api/groups/${group.id}/invite`, { message }))
    if (c) {
      onSent()
      navigate(`/campaigns/${c.id}`)
    }
  }
  return (
    <Modal title="Send group invites" onClose={onClose}>
      <form className="form" onSubmit={submit}>
        <ErrorBanner error={error} />
        <p className="muted">Creates a draft campaign to members who have not joined yet. You review and approve it before anything is sent.</p>
        <Field label="Message" hint="{GroupName} and {InviteLink} are filled in automatically">
          <textarea rows={4} value={message} onChange={(e) => setMessage(e.target.value)} />
        </Field>
        <div className="form-actions">
          <button type="button" className="btn" onClick={onClose}>
            Cancel
          </button>
          <button className="btn btn-primary" disabled={busy}>
            Create draft
          </button>
        </div>
      </form>
    </Modal>
  )
}
