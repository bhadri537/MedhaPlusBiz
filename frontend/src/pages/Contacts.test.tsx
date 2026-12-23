import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { api } from '../api'
import ContactsPage from './Contacts'

const auth = vi.hoisted(() => ({ canWrite: true, isAdmin: true }))
vi.mock('../auth', () => ({ useAuth: () => auth }))

const contact = {
  id: 'c1', name: 'Test Person', phone: '+919840000001', email: 'test@gmial.com', city: 'Guntur', state: 'Andhra Pradesh', degreeClass: 'B.Com', subject: 'Commerce',
  status: 'InReview', emailIssue: '"gmial.com" looks like a typing mistake', emailSuggestion: 'test@gmail.com',
  attributes: { KeySkills: 'Tally' }, tags: [], consentGiven: false, createdAt: '', updatedAt: '', groupIds: [],
}
const fields = { cities: ['Guntur'], states: ['Andhra Pradesh'], subjects: ['Commerce'], classes: ['B.Com'], customFields: ['KeySkills'], inReview: 1, withIssues: 1 }

beforeEach(() => {
  localStorage.clear()
  auth.isAdmin = true
  vi.spyOn(api, 'get').mockImplementation((url: string) =>
    Promise.resolve(url.includes('/fields') ? fields : url.includes('/groups') ? [] : { items: [contact], total: 1, page: 1, pageSize: 25 }) as never)
})
afterEach(() => vi.restoreAllMocks())

const show = () => render(<MemoryRouter><ContactsPage /></MemoryRouter>)

describe('ContactsPage', () => {
  it('shows why a contact could not be verified', async () => {
    const post = vi.spyOn(api, 'post').mockResolvedValue({ verified: 0, failed: [{ id: 'c1', name: 'Test Person', reason: 'Email: typing mistake' }] } as never)
    show()
    fireEvent.click(await screen.findByRole('button', { name: 'Verify' }))
    expect(await screen.findByText('Test Person: Email: typing mistake')).toBeInTheDocument()
    expect(post).toHaveBeenCalledWith('/api/contacts/verify', { ids: ['c1'] })
    expect(screen.getByText(/Did you mean test@gmail.com/)).toBeInTheDocument()
  })

  it('hides verification from people who are not admins', async () => {
    auth.isAdmin = false
    show()
    await screen.findByText('Test Person')
    expect(screen.queryByRole('button', { name: 'Verify' })).not.toBeInTheDocument()
  })

  it('adds custom fields as columns and remembers them', async () => {
    show()
    fireEvent.click(await screen.findByLabelText('Key Skills'))
    await waitFor(() => expect(screen.getByRole('table')).toHaveTextContent('Tally'))
    expect(localStorage.getItem('medhaplus.contactColumns')).toContain('custom:KeySkills')
  })

  it('ticks consent for new contacts but keeps what is recorded for existing ones', async () => {
    show()
    fireEvent.click(await screen.findByRole('button', { name: 'Edit' }))
    expect(screen.getByLabelText(/has agreed to receive messages/)).not.toBeChecked()
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }))
    fireEvent.click(screen.getByRole('button', { name: /Add contact/ }))
    expect(screen.getByLabelText(/has agreed to receive messages/)).toBeChecked()
  })

  it('filters by status and city', async () => {
    show()
    await screen.findByText('Test Person')
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'InReview' } })
    fireEvent.change(screen.getByRole('combobox', { name: 'City' }), { target: { value: 'Guntur' } })
    await waitFor(() => expect(api.get).toHaveBeenLastCalledWith(expect.stringMatching(/city=Guntur.*status=InReview/)))
  })
})
