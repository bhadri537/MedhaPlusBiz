import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { api } from '../api'
import CampaignDetailPage from './CampaignDetail'

vi.mock('../auth', () => ({ useAuth: () => ({ canWrite: true }) }))
afterEach(() => vi.restoreAllMocks())

const show = (provider: string) => {
  const stats = { total: 2, pending: 2, queued: 0, sent: 0, delivered: 0, read: 0, failed: 0, skipped: 0, awaitingManual: 0 }
  const campaign = { id: 'c', name: 'Test', status: 'Draft', provider, batchSize: 25, batchDelaySeconds: 60, createdAt: '2026-12-23T00:00:00Z', stats }
  vi.spyOn(api, 'get').mockImplementation(async (url) => (url.includes('/messages') ? { items: [], total: 0, page: 1, pageSize: 50 } : campaign) as never)
  render(
    <MemoryRouter initialEntries={['/campaigns/c']}>
      <Routes>
        <Route path="/campaigns/:id" element={<CampaignDetailPage />} />
      </Routes>
    </MemoryRouter>,
  )
  return { post: vi.spyOn(api, 'post').mockResolvedValue({} as never), ask: vi.spyOn(window, 'confirm').mockReturnValue(false) }
}

describe('Approve and send', () => {
  it('starts click-to-chat without another question', async () => {
    const { post, ask } = show('deeplink')
    fireEvent.click(await screen.findByRole('button', { name: 'Approve and send 2' }))
    await waitFor(() => expect(post).toHaveBeenCalledWith('/api/campaigns/c/approve'))
    expect(ask).not.toHaveBeenCalled()
  })

  it.each(['meta', 'email'])('still asks before %s sends by itself', async (provider) => {
    const { post, ask } = show(provider)
    fireEvent.click(await screen.findByRole('button', { name: 'Approve and send 2' }))
    expect(ask).toHaveBeenCalledOnce()
    expect(post).not.toHaveBeenCalled()
  })
})
