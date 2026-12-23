const MAX_WIDTH = 1200

const escapeHtml = (s: string) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')

/** Turns plain text, for example from a template, into paragraphs for the editor. */
export const textToHtml = (text: string) =>
  text
    ? text
        .replace(/\r/g, '')
        .split(/\n{2,}/)
        .map((p) => `<p>${escapeHtml(p).replace(/\n/g, '<br>')}</p>`)
        .join('')
    : ''

export interface TypedAddress {
  email: string
  name?: string
}

/** Reads "a@b.com", "Name <a@b.com>" and lists separated by commas, semicolons or new lines. */
export function parseAddresses(text: string): { found: TypedAddress[]; wrong: string[] } {
  const found: TypedAddress[] = []
  const wrong: string[] = []
  for (const part of text.split(/[,;\n]+/).map((p) => p.trim()).filter(Boolean)) {
    const m = /^(?:"?([^"<>]*?)"?\s*)<([^<>]+)>$/.exec(part)
    const email = (m ? m[2] : part).trim()
    if (/^[^\s@<>"]+@[^\s@<>"]+\.[^\s@<>".]{2,}$/.test(email)) found.push({ email, name: m?.[1].trim() || undefined })
    else wrong.push(part)
  }
  return { found, wrong }
}

/**
 * Makes large photos smaller, and turns formats that some mail apps cannot show into JPEG or PNG.
 * The original is used when the browser cannot read the picture.
 */
export async function prepareImage(file: File): Promise<File> {
  const common = file.type === 'image/jpeg' || file.type === 'image/png'
  try {
    const bitmap = await createImageBitmap(file)
    if (common && bitmap.width <= MAX_WIDTH) return file
    const scale = Math.min(1, MAX_WIDTH / bitmap.width)
    const canvas = document.createElement('canvas')
    canvas.width = Math.round(bitmap.width * scale)
    canvas.height = Math.round(bitmap.height * scale)
    canvas.getContext('2d')!.drawImage(bitmap, 0, 0, canvas.width, canvas.height)
    // PNG keeps transparent areas; photos become JPEG.
    const type = file.type === 'image/jpeg' ? 'image/jpeg' : 'image/png'
    const blob = await new Promise<Blob | null>((done) => canvas.toBlob(done, type, 0.85))
    if (!blob) return file
    return new File([blob], file.name.replace(/\.[^.]*$/, '') + (type === 'image/png' ? '.png' : '.jpg'), { type })
  } catch {
    return file
  }
}
