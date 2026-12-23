import { fireEvent, render, screen } from '@testing-library/react'
import { parsePhones } from './phones'
import WhatsAppEditor from './WhatsAppEditor'
import { toWhatsApp, whatsAppToHtml } from './whatsappFormat'
import { WhatsAppText } from './whatsappText'

describe('WhatsAppEditor', () => {
  const show = (text: string) => {
    const onChange = vi.fn()
    const onFile = vi.fn()
    render(<WhatsAppEditor label="Message text" initialText={text} onChange={onChange} onFile={onFile} />)
    return { onChange, onFile, box: screen.getByRole('textbox', { name: 'Message text' }) }
  }

  it('shows formatting instead of the marks, and gives them back', () => {
    const text = 'Hi *Ann _B_*  {Name|friend}\n\n- one\n- ~two~\n3. three\n> `note`\n*typed 2*3 <b>'
    const { onChange, box } = show(text)
    expect(box.querySelector('strong')).toHaveTextContent('Ann B')
    expect(box.querySelectorAll('li')).toHaveLength(3)
    fireEvent.click(screen.getByRole('button', { name: 'Emoji' }))
    fireEvent.click(screen.getByRole('button', { name: '🎉' }))
    const sent = onChange.mock.lastCall![0] as string
    expect(sent.replace('🎉', '')).toBe(text)
  })

  it('hands a dropped picture over as the attachment', () => {
    const { onFile, box } = show('')
    const file = new File(['x'], 'a.png', { type: 'image/png' })
    fireEvent.drop(box, { dataTransfer: { files: [file], types: ['Files'] } })
    expect(onFile).toHaveBeenCalledWith(file)
  })
})

describe('WhatsAppEditor picture', () => {
  it('shows the picture in the box and can remove it', () => {
    const onRemove = vi.fn()
    render(<WhatsAppEditor label="Message text" initialText="" onChange={vi.fn()} picture="/media/a.png" onRemovePicture={onRemove} />)
    expect(screen.getByRole('img', { name: 'In this message' })).toHaveAttribute('src', '/media/a.png')
    fireEvent.click(screen.getByRole('button', { name: 'Remove picture' }))
    expect(onRemove).toHaveBeenCalled()
  })
})

describe('WhatsApp text', () => {
  const text = (value: string, ...marks: string[]) => ({ type: 'text', text: value, marks: marks.map((type) => ({ type })) })
  const paragraph = (...content: object[]) => toWhatsApp({ type: 'doc', content: [{ type: 'paragraph', content }] })

  it('puts the marks where WhatsApp reads them', () => {
    expect(paragraph(text('a '), text('b ', 'bold'), text('c', 'bold', 'italic'), text(' d '))).toBe('a *b _c_* d ' .trimEnd())
    expect(paragraph(text('one', 'bold'), { type: 'hardBreak', marks: [{ type: 'bold' }] }, text(' two ', 'bold'), text('x'))).toBe('*one*\n *two* x')
  })

  it('escapes text for the editor', () => {
    expect(whatsAppToHtml('*<i>*\n```a\nb```')).toBe('<p><strong>&lt;i&gt;</strong></p><p><code>a</code></p><p><code>b</code></p>')
  })

  it('shows formatting like WhatsApp does', () => {
    const { container } = render(<WhatsAppText text={'*Hi _you_* ~old~ snake_case_x 2*3*4 <b>\n> note\n- item\n```a *b*```'} />)
    expect(container.innerHTML).toBe('<strong>Hi <em>you</em></strong> <s>old</s> snake_case_x 2*3*4 &lt;b&gt;\n<span class="wa-quote">note</span>\n• item\n<code>a *b*</code>')
  })

  it('reads typed numbers', () => {
    expect(parsePhones('+91 98400-00001, Ravi K <9840000002>; 123\nabc')).toEqual({
      found: [{ phone: '+919840000001', name: undefined }, { phone: '9840000002', name: 'Ravi K' }], wrong: ['123', 'abc'],
    })
  })
})
