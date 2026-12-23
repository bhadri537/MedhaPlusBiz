import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { parseAddresses, textToHtml } from './emailText'
import RichTextEditor from './RichTextEditor'

const picture = new File(['x'], 'logo.png', { type: 'image/png' })

const show = (uploadImage = vi.fn(() => Promise.resolve('/media/a.png'))) => {
  const onChange = vi.fn()
  render(<RichTextEditor label="Message text" initialHtml="<p>Hello</p>" onChange={onChange} uploadImage={uploadImage} />)
  return { onChange, uploadImage, box: screen.getByRole('textbox', { name: 'Message text' }) }
}

// jsdom does no layout, which the editor needs to find the drop position.
beforeEach(() => {
  document.elementFromPoint = () => null
})

describe('RichTextEditor', () => {
  it('puts a dropped picture into the text', async () => {
    const { onChange, uploadImage, box } = show()
    fireEvent.drop(box, { dataTransfer: { files: [picture], types: ['Files'] } })
    await waitFor(() => expect(onChange).toHaveBeenCalledWith(expect.stringMatching(/<img[^>]+src="\/media\/a\.png"[^>]*alt="logo"/), expect.anything()))
    expect(uploadImage).toHaveBeenCalledOnce()
  })

  it('refuses other files and shows upload errors', async () => {
    const { box, uploadImage } = show(vi.fn(() => Promise.reject(new Error('File exceeds 16 MB.'))))
    fireEvent.drop(box, { dataTransfer: { files: [new File(['x'], 'a.pdf', { type: 'application/pdf' })], types: ['Files'] } })
    expect(await screen.findByRole('alert')).toHaveTextContent('Use Attachment')
    expect(uploadImage).not.toHaveBeenCalled()
    fireEvent.drop(box, { dataTransfer: { files: [picture], types: ['Files'] } })
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('logo.png: File exceeds 16 MB.'))
  })
})

describe('email text', () => {
  it('reads typed addresses', () => {
    expect(parseAddresses('a@b.com, "Ravi K" <ravi@b.co.in>\nbad@, x')).toEqual({
      found: [{ email: 'a@b.com', name: undefined }, { email: 'ravi@b.co.in', name: 'Ravi K' }], wrong: ['bad@', 'x'],
    })
  })

  it('turns plain text into safe paragraphs', () => {
    expect(textToHtml('Hi <b>\nyou\n\nBye')).toBe('<p>Hi &lt;b&gt;<br>you</p><p>Bye</p>')
  })
})
