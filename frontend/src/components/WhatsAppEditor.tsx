import { EditorContent, useEditor } from '@tiptap/react'
import StarterKit from '@tiptap/starter-kit'
import { useRef, useState, type CSSProperties } from 'react'
import EmojiPicker from './EmojiPicker'
import { toWhatsApp, whatsAppToHtml } from './whatsappFormat'

interface Props {
  label: string
  /** WhatsApp text. Read once. Give the component a new key to replace the text. */
  initialText: string
  /** Gets the text with WhatsApp's own marks, such as *bold*. */
  onChange: (text: string) => void
  /** A dropped, pasted or chosen file. A WhatsApp message has one picture or file, so it replaces the one before. */
  onFile?: (file: File) => void
  /** Address of the picture to show. WhatsApp always puts it above the text. */
  picture?: string
  onRemovePicture?: () => void
  uploading?: boolean
}

function Tool({ name, face, active, run, disabled, style }: { name: string; face: string; active?: boolean; run: () => void; disabled?: boolean; style?: CSSProperties }) {
  return (
    // The mouse press would otherwise take the selection away from the text.
    <button type="button" title={name} aria-label={name} aria-pressed={active} className={active ? 'active' : ''} disabled={disabled} style={style} onMouseDown={(e) => e.preventDefault()} onClick={run}>
      {face}
    </button>
  )
}

/** Text box that shows formatting as it will look, limited to what WhatsApp supports. */
export default function WhatsAppEditor({ label, initialText, onChange, onFile, picture, onRemovePicture, uploading }: Props) {
  const picker = useRef<HTMLInputElement>(null)
  const [start] = useState(() => whatsAppToHtml(initialText))
  const [over, setOver] = useState(false)
  const editor = useEditor({
    extensions: [StarterKit.configure({ heading: false, codeBlock: false, horizontalRule: false, link: false, underline: false })],
    content: start,
    parseOptions: { preserveWhitespace: 'full' },
    // In WhatsApp *text* is bold, but the editor would read it as italic. Typed marks stay as they are and work in WhatsApp.
    enableInputRules: ['bulletList', 'orderedList', 'blockquote'],
    enablePasteRules: false,
    shouldRerenderOnTransaction: true,
    editorProps: { attributes: { 'aria-label': label, role: 'textbox', 'aria-multiline': 'true', class: 'rich-text' } },
    onUpdate: ({ editor: e }) => onChange(toWhatsApp(e.getJSON())),
  })
  if (!editor) return null
  const c = () => editor.chain().focus()

  return (
    <div
      className={`rich-editor wa-editor ${over ? 'dropping' : ''}`}
      onDragOver={(e) => {
        if (!e.dataTransfer.types.includes('Files')) return
        e.preventDefault()
        setOver(true)
      }}
      onDragLeave={(e) => !e.currentTarget.contains(e.relatedTarget as Node | null) && setOver(false)}
      onDropCapture={(e) => {
        setOver(false)
        const file = e.dataTransfer.files[0]
        if (!file) return
        e.preventDefault()
        e.stopPropagation()
        onFile?.(file)
      }}
      onPasteCapture={(e) => {
        const file = e.clipboardData.files[0]
        // Word and Excel put a picture of the text next to the text itself. The text is what people want.
        if (!file || e.clipboardData.getData('text/plain').trim()) return
        e.preventDefault()
        e.stopPropagation()
        onFile?.(file)
      }}
    >
      <div className="rich-toolbar" role="toolbar" aria-label="WhatsApp formatting">
        <Tool name="Bold" face="B" active={editor.isActive('bold')} run={() => c().toggleBold().run()} style={{ fontWeight: 700 }} />
        <Tool name="Italic" face="I" active={editor.isActive('italic')} run={() => c().toggleItalic().run()} style={{ fontStyle: 'italic' }} />
        <Tool name="Strikethrough" face="S" active={editor.isActive('strike')} run={() => c().toggleStrike().run()} style={{ textDecoration: 'line-through' }} />
        <Tool name="Monospace" face="</>" active={editor.isActive('code')} run={() => c().toggleCode().run()} />
        <Tool name="Bulleted list" face="• List" active={editor.isActive('bulletList')} run={() => c().toggleBulletList().run()} />
        <Tool name="Numbered list" face="1. List" active={editor.isActive('orderedList')} run={() => c().toggleOrderedList().run()} />
        <Tool name="Quote" face="❝" active={editor.isActive('blockquote')} run={() => c().toggleBlockquote().run()} />
        <EmojiPicker onPick={(e) => c().insertContent({ type: 'text', text: e, marks: editor.state.selection.$from.marks().map((m) => m.toJSON()) }).run()} />
        <button type="button" title="Insert picture" aria-label="Insert picture" onClick={() => picker.current?.click()}>
          🖼 Picture
        </button>
        <input
          ref={picker}
          type="file"
          accept="image/*"
          hidden
          aria-label="Choose picture"
          onChange={(e) => {
            const file = e.target.files?.[0]
            if (file) onFile?.(file)
            e.target.value = ''
          }}
        />
        <Tool name="Undo" face="↶" disabled={!editor.can().undo()} run={() => c().undo().run()} />
        <Tool name="Redo" face="↷" disabled={!editor.can().redo()} run={() => c().redo().run()} />
      </div>
      {picture && (
        <div className="wa-picture">
          <img src={picture} alt="In this message" />
          <button type="button" className="btn btn-sm" onClick={onRemovePicture}>
            Remove picture
          </button>
        </div>
      )}
      <EditorContent editor={editor} />
      <div className="rich-status muted small">{uploading ? 'Adding picture…' : picture ? 'WhatsApp shows the picture above the text. A new picture replaces this one.' : 'Drop or paste a picture here. A WhatsApp message can have one.'}</div>
    </div>
  )
}
