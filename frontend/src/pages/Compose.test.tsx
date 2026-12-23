import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { api } from '../api'
import ComposePage from './Compose'

const group = { type: 'AppManaged', joinApprovalRequired: false, createdAt: '', memberCount: 2, isAutomatic: true, category: 'City' }
const groups = [
  { ...group, id: 'g1', name: 'Mail · Guntur', channel: 'Mail' },
  { ...group, id: 'g2', name: 'Phone · Guntur', channel: 'Phone' },
]
const member = { phone: '', consentGiven: true, inviteStatus: 'Joined', addedAt: '' }
const members = [
  { ...member, contactId: 'c1', name: 'Ann', email: 'ann@example.com', hasValidEmail: true },
  { ...member, contactId: 'c2', name: 'Bob', email: 'bob@example.com', hasValidEmail: true },
  { ...member, contactId: 'c3', name: 'Eve', email: null, hasValidEmail: false },
]
let configured = true

// The real editor is tested in RichTextEditor.test.tsx.
vi.mock('../components/RichTextEditor', () => ({
  default: ({ label, initialHtml, onChange }: { label: string; initialHtml: string; onChange: (html: string, text: string) => void }) => (
    <textarea aria-label={label} defaultValue={initialHtml} onChange={(e) => onChange(`<p>${e.target.value}</p>`, e.target.value)} />
  ),
}))
const typeMessage = (value: string) => fireEvent.change(screen.getByLabelText('Message text'), { target: { value } })

beforeEach(() => {
  configured = true
  vi.spyOn(api, 'get').mockImplementation((url: string) =>
    Promise.resolve(
      url === '/api/groups' ? groups : url.endsWith('/members') ? members : url === '/api/providers/email' ? { isConfigured: configured, from: 'office@example.com', maxPerEmail: 100 } : [],
    ) as never)
  vi.spyOn(api, 'post').mockResolvedValue({ id: 'x', text: '', missingVariables: [] } as never)
})
afterEach(() => vi.restoreAllMocks())

const show = (state?: object) => render(<MemoryRouter initialEntries={[{ pathname: '/send', state }]}><ComposePage /></MemoryRouter>)

describe('ComposePage by email', () => {
  it('sends the chosen To, Cc and Bcc fields', async () => {
    show()
    await screen.findByLabelText(/Phone · Guntur/)
    await waitFor(() => expect(screen.getByRole('radio', { name: /Email/ })).toBeEnabled())
    fireEvent.click(screen.getByRole('radio', { name: /Email/ }))
    expect(screen.queryByLabelText(/Phone · Guntur/)).not.toBeInTheDocument()
    fireEvent.click(screen.getByLabelText(/Mail · Guntur/))
    expect(await screen.findByText(/0 in To, 0 in Cc, 2 in Bcc, 1 without a valid email/)).toBeInTheDocument()
    expect(screen.queryByText(/can see the/)).not.toBeInTheDocument()

    fireEvent.click(screen.getByRole('radio', { name: 'To' }))
    fireEvent.change(screen.getByLabelText('Field for Bob'), { target: { value: 'Cc' } })
    expect(screen.getByText(/1 in To, 1 in Cc, 0 in Bcc/)).toBeInTheDocument()
    expect(screen.getByText(/can see the 2 addresses/)).toBeInTheDocument()

    fireEvent.change(screen.getByLabelText('Subject'), { target: { value: 'News' } })
    typeMessage('Hello')
    fireEvent.click(screen.getByRole('button', { name: 'Create draft and preview' }))
    await waitFor(() =>
      expect(api.post).toHaveBeenCalledWith('/api/campaigns', expect.objectContaining({
        provider: 'email', subject: 'News', groupIds: ['g1'], groupFields: { g1: 'To' }, contactFields: { c2: 'Cc' }, batchSize: 50, bodyHtml: '<p>Hello</p>', body: null,
      })))
  })

  it('takes addresses that are not in the contacts', async () => {
    show({ channel: 'Email' })
    const box = await screen.findByLabelText('Other email addresses')
    fireEvent.change(box, { target: { value: 'Ravi <ravi@example.com>; me@example.com, wrong' } })
    fireEvent.keyDown(box, { key: 'Enter' })
    expect(box).toHaveValue('wrong')
    expect(screen.getByRole('alert')).toHaveTextContent('Not a valid email address: wrong')
    fireEvent.change(screen.getByLabelText('Field for Ravi'), { target: { value: 'To' } })
    fireEvent.change(screen.getByLabelText('Subject'), { target: { value: 'News' } })
    await screen.findByLabelText('Message text')
    typeMessage('Hello')

    // Text left in the box must not be lost without notice.
    const send = screen.getByRole('button', { name: 'Create draft and preview' })
    fireEvent.click(send)
    expect(screen.getByRole('alert')).toHaveTextContent('Press Add')
    expect(api.post).not.toHaveBeenCalledWith('/api/campaigns', expect.anything())
    fireEvent.change(box, { target: { value: '' } })
    fireEvent.click(screen.getByRole('button', { name: 'Remove me@example.com from the list' }))
    fireEvent.click(send)
    await waitFor(() =>
      expect(api.post).toHaveBeenCalledWith('/api/campaigns', expect.objectContaining({ extraRecipients: [{ email: 'ravi@example.com', name: 'Ravi', field: 'To' }], groupIds: [], contactIds: [] })))
  })

  it('edits a group without leaving the page', async () => {
    const del = vi.spyOn(api, 'del').mockResolvedValue(undefined as never)
    show({ groupIds: ['g1'], channel: 'Email' })
    fireEvent.click(await screen.findByRole('button', { name: 'Edit group Mail · Guntur' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Ann' }))
    await waitFor(() => expect(del).toHaveBeenCalledWith('/api/groups/g1/members/c1'))
  })

  it('opens ready for email from a mail group', async () => {
    show({ groupIds: ['g1'], channel: 'Email' })
    expect(await screen.findByLabelText('Field for Ann')).toHaveValue('Bcc')
  })

  it('cannot be chosen while the server has no email settings', async () => {
    configured = false
    show()
    expect(await screen.findByText(/Not set up/)).toBeInTheDocument()
    expect(screen.getByRole('radio', { name: /Email/ })).toBeDisabled()
  })
})
