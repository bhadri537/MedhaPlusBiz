import type { JSONContent } from '@tiptap/react'

// WhatsApp only reads a mark as formatting at the edge of a word, so snake_case and 2*3*4 stay as they are.
export const INLINE = /`([^`\n]+)`|(?<![\p{L}\p{N}])([*_~])(?=\S)(.+?)(?<=\S)\2(?![\p{L}\p{N}])/u

const MARKS: [string, string][] = [['bold', '*'], ['italic', '_'], ['strike', '~'], ['code', '`']]

/** Marks must touch the words and can't go over the end of a line. */
const wrap = (text: string, mark: string) =>
  text
    .split('\n')
    .map((line) => line.replace(/^(\s*)(\S.*?)(\s*)$/u, (_, before, core, after) => before + mark + core + mark + after))
    .join('\n')

function inline(nodes: JSONContent[], marks = MARKS): string {
  if (marks.length === 0) return nodes.map((n) => (n.type === 'hardBreak' ? '\n' : (n.text ?? ''))).join('')
  const [[type, mark], ...rest] = marks
  const has = (n: JSONContent) => !!n.marks?.some((m) => m.type === type)
  // Neighbours with the same mark share one pair of signs: *a _b_*, not *a**_b_*.
  let out = ''
  for (let i = 0; i < nodes.length; ) {
    let end = i + 1
    while (end < nodes.length && has(nodes[end]) === has(nodes[i])) end++
    const text = inline(nodes.slice(i, end), rest)
    out += has(nodes[i]) ? wrap(text, mark) : text
    i = end
  }
  return out
}

function lines(node: JSONContent): string[] {
  const inside = () => (node.content ?? []).flatMap(lines)
  switch (node.type) {
    case 'bulletList':
      return (node.content ?? []).flatMap((item) => lines(item).map((l, i) => (i ? l : `- ${l}`)))
    case 'orderedList':
      return (node.content ?? []).flatMap((item, n) => lines(item).map((l, i) => (i ? l : `${(node.attrs?.start ?? 1) + n}. ${l}`)))
    case 'blockquote':
      return inside().map((l) => `> ${l}`)
    case 'paragraph':
      return inline(node.content ?? []).split('\n')
    default:
      return inside()
  }
}

/** Turns the editor's document into the text that WhatsApp formats. */
export const toWhatsApp = (doc: JSONContent) => lines(doc).join('\n').trimEnd()

const escapeHtml = (s: string) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')

function inlineHtml(text: string): string {
  const m = INLINE.exec(text)
  if (!m) return escapeHtml(text)
  const tag = m[2] ? { '*': 'strong', _: 'em', '~': 's' }[m[2]] : 'code'
  return `${escapeHtml(text.slice(0, m.index))}<${tag}>${m[2] ? inlineHtml(m[3]) : escapeHtml(m[1])}</${tag}>${inlineHtml(text.slice(m.index + m[0].length))}`
}

/** Turns WhatsApp text, for example from a template, into HTML for an editor. */
export function whatsAppToHtml(text: string): string {
  if (!text) return ''
  let html = ''
  let list = ''
  const close = () => {
    if (list) html += `</${list}>`
    list = ''
  }
  // Each line of a monospace block becomes monospace by itself.
  const plain = text.replace(/\r/g, '').replace(/```([\s\S]+?)```/g, (_, code: string) => code.split('\n').map((l) => (l.trim() ? `\`${l}\`` : l)).join('\n'))
  for (const line of plain.split('\n')) {
    const bullet = /^[-*] (.*)/.exec(line)
    const number = /^(\d{1,3})\. (.*)/.exec(line)
    const quote = /^> (.*)/.exec(line)
    const wanted = bullet ? 'ul' : number ? 'ol' : quote ? 'blockquote' : ''
    if (wanted !== list) {
      close()
      if (wanted) html += number ? `<ol start="${number[1]}">` : `<${wanted}>`
      list = wanted
    }
    const p = `<p>${inlineHtml(bullet?.[1] ?? number?.[2] ?? quote?.[1] ?? line)}</p>`
    html += bullet || number ? `<li>${p}</li>` : p
  }
  close()
  return html
}
