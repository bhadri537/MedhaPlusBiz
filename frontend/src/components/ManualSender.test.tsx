import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { api } from '../api'
import ManualSender from './ManualSender'
import * as picture from './picture'

const message = (id: string, name: string) => ({ id, recipientName: name, recipient: '+91' + id, body: `Hi ${name}`, status: 'AwaitingManualSend', deepLink: `https://wa.me/91${id}?text=Hi` })

afterEach(() => vi.restoreAllMocks())

const show = () => {
  vi.spyOn(api, 'get').mockResolvedValue({ items: [message('1', 'Ann'), message('2', 'Bob')], total: 2, page: 1, pageSize: 200 } as never)
  const open = vi.spyOn(window, 'open').mockReturnValue({} as Window)
  const onChanged = vi.fn()
  render(<ManualSender campaignId="c" waiting={2} onChanged={onChanged} />)
  return { open, onChanged }
}

describe('ManualSender', () => {
  it('records each result and opens the next person', async () => {
    const post = vi.spyOn(api, 'post').mockResolvedValue({} as never)
    const { open, onChanged } = show()
    fireEvent.click(await screen.findByRole('button', { name: 'Start sending (2)' }))
    expect(open).toHaveBeenLastCalledWith('https://wa.me/911?text=Hi', 'medhaplus-whatsapp')

    fireEvent.click(screen.getByRole('button', { name: 'Sent, open next' }))
    expect(open).toHaveBeenLastCalledWith('https://wa.me/912?text=Hi', 'medhaplus-whatsapp')
    await waitFor(() => expect(post).toHaveBeenCalledWith('/api/messages/1/manual-confirm', { sent: true, failed: false }))

    fireEvent.click(screen.getByRole('button', { name: 'Not on WhatsApp' }))
    await waitFor(() => expect(post).toHaveBeenCalledWith('/api/messages/2/manual-confirm', { sent: false, failed: true }))
    await waitFor(() => expect(onChanged).toHaveBeenCalledTimes(2))
    expect(open).toHaveBeenCalledTimes(2)
  })

  it('copies the picture before WhatsApp opens', async () => {
    const steps: string[] = []
    vi.spyOn(api, 'get').mockResolvedValue({ items: [{ ...message('1', 'Ann'), mediaUrl: '/media/a.png' }], total: 1, page: 1, pageSize: 200 } as never)
    vi.spyOn(picture, 'loadPng').mockResolvedValue(new Blob())
    vi.spyOn(picture, 'copyPicture').mockImplementation(async () => void steps.push('copy'))
    vi.spyOn(window, 'open').mockImplementation(() => (steps.push('open'), {} as Window))
    render(<ManualSender campaignId="c" waiting={1} onChanged={vi.fn()} />)
    await waitFor(() => expect(picture.loadPng).toHaveBeenCalled())
    fireEvent.click(await screen.findByRole('button', { name: 'Start sending (1)' }))
    expect(await screen.findByText(/The picture is copied/)).toBeInTheDocument()
    expect(steps).toEqual(['copy', 'open'])
  })

  it('keeps a person in the list when the result was not saved', async () => {
    vi.spyOn(api, 'post').mockRejectedValue(new Error('Offline'))
    show()
    fireEvent.click(await screen.findByRole('button', { name: 'Start sending (2)' }))
    fireEvent.click(screen.getByRole('button', { name: 'Skip' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Ann: the result was not saved. Offline')
    expect(screen.getByText(/2 left/)).toBeInTheDocument()
  })
})
