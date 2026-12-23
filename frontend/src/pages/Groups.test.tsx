import { fireEvent, render, screen, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { api } from '../api'
import GroupsPage from './Groups'

vi.mock('../auth', () => ({ useAuth: () => ({ canWrite: true, isAdmin: true }) }))

const base = { type: 'AppManaged', joinApprovalRequired: false, createdAt: '', memberCount: 5 }
const groups = [
  { ...base, id: 'g1', name: 'Mail · Guntur', isAutomatic: true, channel: 'Mail', category: 'City' },
  { ...base, id: 'g2', name: 'Phone · Class 10', isAutomatic: true, channel: 'Phone', category: 'SchoolClass' },
  { ...base, id: 'g3', name: 'VIP', isAutomatic: false },
]
const plan = {
  groups: [
    { name: 'Mail · Guntur', description: '', channel: 'Mail', category: 'City', members: 5, isNew: false },
    { name: 'Mail · B.Com', description: '', channel: 'Mail', category: 'Degree', members: 6, isNew: true },
    { name: 'Phone · Guntur', description: '', channel: 'Phone', category: 'City', members: 8, isNew: true },
  ],
  removed: [], contacts: 10, mailContacts: 6, phoneContacts: 9, unassigned: 0,
}

beforeEach(() => {
  vi.spyOn(api, 'get').mockImplementation((url: string) => Promise.resolve(url.endsWith('/automatic') ? plan : url.endsWith('/members') ? [] : groups) as never)
})
afterEach(() => vi.restoreAllMocks())

const show = () => render(<MemoryRouter><GroupsPage /></MemoryRouter>)
const names = () => within(screen.getByRole('list')).queryAllByRole('button').map((b) => b.firstChild?.textContent)
const openWindow = async () => {
  show()
  fireEvent.click(screen.getByRole('button', { name: 'Automatic groups' }))
  const dialog = screen.getByRole('dialog')
  await within(dialog).findByRole('table')
  return dialog
}

describe('GroupsPage', () => {
  it('searches groups by name and type', async () => {
    show()
    await screen.findByRole('button', { name: /VIP/ })
    fireEvent.change(screen.getByLabelText('Search groups'), { target: { value: 'guntur mail' } })
    expect(names()).toEqual(['Mail · Guntur'])
    fireEvent.change(screen.getByLabelText('Search groups'), { target: { value: '' } })
    fireEvent.change(screen.getByLabelText('Type of group'), { target: { value: 'Phone' } })
    expect(names()).toEqual(['Phone · Class 10'])
  })

  it('offers email for a mail group and a message for other groups', async () => {
    show()
    fireEvent.click(await screen.findByRole('button', { name: /Mail · Guntur/ }))
    expect(screen.queryByRole('button', { name: 'Send message' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Send email' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: /VIP/ }))
    expect(screen.getByRole('button', { name: 'Send message' })).toBeInTheDocument()
  })

  it('shows mail and phone groups separately and searches them', async () => {
    const dialog = await openWindow()
    expect(dialog).toHaveTextContent('Mail · B.Com')
    expect(dialog).not.toHaveTextContent('Phone · Guntur')
    fireEvent.change(screen.getByLabelText('Search automatic groups'), { target: { value: 'guntur' } })
    expect(dialog).not.toHaveTextContent('Mail · B.Com')
    fireEvent.click(screen.getByRole('tab', { name: 'Phone groups (1)' }))
    expect(dialog).toHaveTextContent('Phone · Guntur')
  })

  it('moves, resizes and maximizes the window', async () => {
    // jsdom knows no real pointers, so it refuses to capture one.
    vi.spyOn(Element.prototype, 'setPointerCapture').mockImplementation(() => {})
    const dialog = await openWindow()
    dialog.getBoundingClientRect = () => ({ left: 100, top: 50, width: 500, height: 400 }) as DOMRect
    const head = within(dialog).getByRole('heading').parentElement!
    fireEvent.pointerDown(head, { button: 0, clientX: 200, clientY: 60 })
    fireEvent.pointerMove(head, { clientX: 260, clientY: 100 })
    fireEvent.pointerUp(head)
    expect(dialog).toHaveStyle({ left: '160px', top: '90px', width: '500px', height: '400px' })
    const corner = screen.getByTestId('modal-resize')
    fireEvent.pointerDown(corner, { button: 0, clientX: 600, clientY: 450 })
    fireEvent.pointerMove(corner, { clientX: 700, clientY: 0 })
    fireEvent.pointerUp(corner)
    expect(dialog).toHaveStyle({ left: '100px', width: '600px', height: '240px' })
    fireEvent.click(screen.getByRole('button', { name: 'Maximize' }))
    expect(dialog).toHaveStyle({ width: 'auto' })
    fireEvent.click(screen.getByRole('button', { name: 'Restore size' }))
    expect(dialog).toHaveStyle({ width: '600px' })
  })
})
