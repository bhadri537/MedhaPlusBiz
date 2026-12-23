export const isPicture = (url?: string | null): boolean => !!url && /\.(png|jpe?g|webp)$/i.test(url)

/** Loads a picture as PNG, the only picture format that browsers can put on the clipboard. */
export async function loadPng(url: string): Promise<Blob> {
  const res = await fetch(url)
  if (!res.ok) throw new Error('The picture could not be loaded.')
  const bitmap = await createImageBitmap(await res.blob())
  const canvas = document.createElement('canvas')
  canvas.width = bitmap.width
  canvas.height = bitmap.height
  canvas.getContext('2d')!.drawImage(bitmap, 0, 0)
  return new Promise((done, fail) => canvas.toBlob((b) => (b ? done(b) : fail(new Error('The picture could not be converted.'))), 'image/png'))
}

export const copyPicture = (png: Blob) => navigator.clipboard.write([new ClipboardItem({ 'image/png': png })])
