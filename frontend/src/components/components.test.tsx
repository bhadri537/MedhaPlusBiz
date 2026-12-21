import { fireEvent, render, screen } from '@testing-library/react'
import { qs } from '../api'
import { BarChart } from './BarChart'
import { Pager, StatusBadge } from './ui'

describe('qs', () => {
  it('skips empty values and encodes the rest', () => {
    expect(qs({ a: 'x y', b: '', c: undefined, d: 0, e: false })).toBe('?a=x+y&d=0&e=false')
    expect(qs({})).toBe('')
  })
})

describe('StatusBadge', () => {
  it('shows a readable label for manual sends', () => {
    render(<StatusBadge status="AwaitingManualSend" />)
    expect(screen.getByText('Awaiting manual send')).toHaveClass('badge-warn')
  })
})

describe('Pager', () => {
  it('disables navigation at the edges', () => {
    const onPage = vi.fn()
    render(<Pager page={1} pageSize={10} total={25} onPage={onPage} />)
    expect(screen.getByText('Previous')).toBeDisabled()
    fireEvent.click(screen.getByText('Next'))
    expect(onPage).toHaveBeenCalledWith(2)
  })
})

describe('BarChart', () => {
  it('offers a table view of the same data', () => {
    render(<BarChart title="Sent" valueLabel="sent" data={[{ label: 'Mon', value: 3 }, { label: 'Tue', value: 5 }]} />)
    fireEvent.click(screen.getByText('Show table'))
    expect(screen.getByRole('table')).toHaveTextContent('Tue5')
  })
})
