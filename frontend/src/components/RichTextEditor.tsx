import Image from '@tiptap/extension-image'
import TextAlign from '@tiptap/extension-text-align'
import { EditorContent, useEditor, type Editor } from '@tiptap/react'
import StarterKit from '@tiptap/starter-kit'
import { useRef, useState, type DragEvent } from 'react'
import { prepareImage } from './emailText'
import { ErrorBanner } from './ui'

interface Props {
  label: string
  /** Read once. Give the component a new key to replace the text. */
  initialHtml: string
  onChange: (html: string, text: string) => void
  /** Stores a picture and returns its address. */
  uploadImage: (file: File) => Promise<string>
  onBusy?: (busy: boolean) => void
}

/** Text box with formatting. Pictures can be dropped, pasted or chosen, and are resized by dragging their corner. */
export default function RichTextEditor({ label, initialHtml, onChange, uploadImage, onBusy }: Props) {
  const [start] = useState(initialHtml)
  const [error, setError] = useState<string | null>(null)
  const [uploading, setUploading] = useState(0)
  const [over, setOver] = useState(false)
  const picker = useRef<HTMLInputElement>(null)

  const editor = useEditor({
    extensions: [
      StarterKit.configure({ heading: { levels: [1, 2, 3] }, codeBlock: false, code: false, link: { openOnClick: false, defaultProtocol: 'https' } }),
      TextAlign.configure({ types: ['heading', 'paragraph'] }),
      Image.configure({ resize: { enabled: true, minWidth: 40, minHeight: 20, alwaysPreserveAspectRatio: true } }),
    ],
    content: start,
    shouldRerenderOnTransaction: true,
    editorProps: { attributes: { 'aria-label': label, role: 'textbox', 'aria-multiline': 'true', class: 'rich-text' } },
    onUpdate: ({ editor: e }) => onChange(e.isEmpty ? '' : e.getHTML(), e.getText()),
  })

  const addFiles = async (e: Editor, files: File[], at?: number) => {
    const images = files.filter((f) => f.type.startsWith('image/'))
    setError(images.length < files.length ? 'Only pictures can go into the text. Use Attachment for other files.' : null)
    if (images.length === 0) return
    setUploading((n) => n + images.length)
    onBusy?.(true)
    let pos = at
    for (const file of images) {
      try {
        const src = await uploadImage(await prepareImage(file))
        if (e.isDestroyed) return
        const target = Math.min(pos ?? e.state.selection.to, e.state.doc.content.size)
        e.chain().insertContentAt(target, { type: 'image', attrs: { src, alt: file.name.replace(/\.[^.]+$/, '') } }).run()
        if (pos !== undefined) pos = target + 1
      } catch (x) {
        setError(`${file.name}: ${(x as Error).message}`)
      } finally {
        setUploading((n) => n - 1)
      }
    }
    onBusy?.(false)
  }

  if (!editor) return null

  const onDrop = (e: DragEvent) => {
    setOver(false)
    const files = [...e.dataTransfer.files]
    // Without files, something inside the text is being moved. The editor handles that itself.
    if (files.length === 0) return
    e.preventDefault()
    e.stopPropagation()
    void addFiles(editor, files, editor.view.posAtCoords({ left: e.clientX, top: e.clientY })?.pos ?? editor.state.doc.content.size)
  }

  const setLink = () => {
    const url = prompt('Link address (leave empty to remove the link)', editor.getAttributes('link').href ?? 'https://')
    if (url === null) return
    const href = url.trim()
    const chain = editor.chain().focus().extendMarkRange('link')
    if (!href || href === 'https://') chain.unsetLink().run()
    else {
      const full = /^(https?:|mailto:|tel:)/i.test(href) ? href : `https://${href}`
      if (editor.state.selection.empty && !editor.isActive('link')) editor.chain().focus().insertContent({ type: 'text', text: href, marks: [{ type: 'link', attrs: { href: full } }] }).run()
      else chain.setLink({ href: full }).run()
    }
  }

  const button = (name: string, face: string, active: boolean, run: () => void, disabled = false, style?: object) => (
    // The mouse press would otherwise take the selection away from the text.
    <button type="button" title={name} aria-label={name} aria-pressed={active} className={active ? 'active' : ''} disabled={disabled} style={style} onMouseDown={(e) => e.preventDefault()} onClick={run}>
      {face}
    </button>
  )
  const c = () => editor.chain().focus()

  return (
    <div
      className={`rich-editor ${over ? 'dropping' : ''}`}
      onDragOver={(e) => {
        if (!e.dataTransfer.types.includes('Files')) return
        e.preventDefault()
        setOver(true)
      }}
      onDragLeave={(e) => !e.currentTarget.contains(e.relatedTarget as globalThis.Node | null) && setOver(false)}
      onDropCapture={onDrop}
      onPasteCapture={(e) => {
        const files = [...e.clipboardData.files]
        // Word and Excel put a picture of the text next to the text itself. The text is what people want.
        if (files.length === 0 || e.clipboardData.types.includes('text/html') && e.clipboardData.getData('text/plain').trim()) return
        e.preventDefault()
        e.stopPropagation()
        void addFiles(editor, files)
      }}
    >
      <div className="rich-toolbar" role="toolbar" aria-label="Formatting">
        <select
          aria-label="Text style"
          value={[1, 2, 3].find((level) => editor.isActive('heading', { level })) ?? 0}
          onChange={(e) => {
            const level = Number(e.target.value)
            if (level) c().setHeading({ level: level as 1 | 2 | 3 }).run()
            else c().setParagraph().run()
          }}
        >
          <option value={0}>Normal text</option>
          <option value={1}>Heading 1</option>
          <option value={2}>Heading 2</option>
          <option value={3}>Heading 3</option>
        </select>
        {button('Bold', 'B', editor.isActive('bold'), () => c().toggleBold().run(), false, { fontWeight: 700 })}
        {button('Italic', 'I', editor.isActive('italic'), () => c().toggleItalic().run(), false, { fontStyle: 'italic' })}
        {button('Underline', 'U', editor.isActive('underline'), () => c().toggleUnderline().run(), false, { textDecoration: 'underline' })}
        {button('Strikethrough', 'S', editor.isActive('strike'), () => c().toggleStrike().run(), false, { textDecoration: 'line-through' })}
        {button('Bulleted list', '• List', editor.isActive('bulletList'), () => c().toggleBulletList().run())}
        {button('Numbered list', '1. List', editor.isActive('orderedList'), () => c().toggleOrderedList().run())}
        {button('Quote', '❝', editor.isActive('blockquote'), () => c().toggleBlockquote().run())}
        {button('Align left', 'Left', editor.isActive({ textAlign: 'left' }), () => c().setTextAlign('left').run())}
        {button('Align center', 'Center', editor.isActive({ textAlign: 'center' }), () => c().setTextAlign('center').run())}
        {button('Align right', 'Right', editor.isActive({ textAlign: 'right' }), () => c().setTextAlign('right').run())}
        {button('Link', 'Link', editor.isActive('link'), setLink)}
        <button type="button" title="Insert picture" aria-label="Insert picture" onClick={() => picker.current?.click()}>
          Picture
        </button>
        {button('Undo', '↶', false, () => c().undo().run(), !editor.can().undo())}
        {button('Redo', '↷', false, () => c().redo().run(), !editor.can().redo())}
        <input
          ref={picker}
          type="file"
          accept="image/*"
          multiple
          hidden
          aria-label="Choose pictures"
          onChange={(e) => {
            void addFiles(editor, [...(e.target.files ?? [])])
            e.target.value = ''
          }}
        />
      </div>
      <EditorContent editor={editor} />
      <div className="rich-status muted small">{uploading > 0 ? 'Adding picture…' : 'Drop or paste pictures into the text. Click a picture to resize it.'}</div>
      <ErrorBanner error={error} />
    </div>
  )
}
