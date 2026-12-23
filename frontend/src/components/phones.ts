export interface TypedPhone {
  phone: string
  name?: string
}

/** Reads "+91 98400 00001", "Name <98400 00001>" and lists separated by commas, semicolons or new lines. */
export function parsePhones(text: string): { found: TypedPhone[]; wrong: string[] } {
  const found: TypedPhone[] = []
  const wrong: string[] = []
  for (const part of text.split(/[,;\n]+/).map((p) => p.trim()).filter(Boolean)) {
    const m = /^"?([^"<>]*?)"?\s*<([^<>]+)>$/.exec(part)
    const raw = (m ? m[2] : part).trim()
    const phone = raw.replace(/[\s().-]/g, '')
    // The server does the full check for the country.
    if (/^\+?\d{8,15}$/.test(phone)) found.push({ phone, name: m?.[1].trim() || undefined })
    else wrong.push(part)
  }
  return { found, wrong }
}
