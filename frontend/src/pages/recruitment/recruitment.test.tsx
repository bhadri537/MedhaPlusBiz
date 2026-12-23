import { fireEvent, render, screen } from '@testing-library/react'
import { Address } from './Contacts'
import { PlanView } from './SendDialog'
import { QueueProgress } from './WhatsAppBatches'

describe('Address', () => {
  it('offers the suggested correction of an invalid address', () => {
    const onFix = vi.fn()
    render(<Address value="asha@gmial.com" status="Invalid" issue="Looks like a typing mistake" suggestion="asha@gmail.com" onFix={onFix} />)
    fireEvent.click(screen.getByText('Change to asha@gmail.com'))
    expect(onFix).toHaveBeenCalledWith('asha@gmail.com')
  })
})

describe('PlanView', () => {
  it('groups the people left out by reason', () => {
    const skipped = ['Asha', 'Bala'].map((name) => ({ contactId: name, name, reason: 'No consent recorded' }))
    render(<PlanView title="Email" plan={{ ready: 3, skipped, missingVariables: [], samples: [] }} />)
    expect(screen.getByText('Email: 3 ready, 2 left out')).toBeInTheDocument()
    expect(screen.getByText('No consent recorded: Asha, Bala')).toBeInTheDocument()
  })
})

describe('QueueProgress', () => {
  it('keeps opened and confirmed apart', () => {
    render(
      <QueueProgress
        queue={{
          runId: 'r', createdAt: '', createdBy: '', batchSize: 10, batchDelayMinutes: 5, currentBatch: 2, batchCount: 3, current: [], awaitingConfirmation: [],
          counts: { total: 30, pending: 15, linkOpened: 4, sent: 11, failed: 0, invalid: 0, cancelled: 0 },
        }}
      />,
    )
    expect(screen.getByText(/4 opened, not confirmed · 11 confirmed sent/)).toBeInTheDocument()
    expect(screen.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '15')
  })
})
