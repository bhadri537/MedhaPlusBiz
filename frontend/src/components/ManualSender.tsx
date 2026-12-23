import { useState } from 'react'
import { api, qs } from '../api'
import type { Message, Paged } from '../types'
import { copyPicture, isPicture, loadPng } from './picture'
import { ErrorBanner, Notice, useLoad } from './ui'
import { WhatsAppText } from './whatsappText'

type Result = 'sent' | 'failed' | 'skipped'

interface Props {
  campaignId: string
  /** How many messages wait to be sent by hand. The list is loaded again when it changes. */
  waiting: number
  /** Called after a result is saved, to update the summary. */
  onChanged: () => void
}

/**
 * Goes through the messages one person at a time. A web page can't press Send in WhatsApp or see what happened there,
 * so one click records the result, updates the summary and opens the next person.
 */
export default function ManualSender({ campaignId, waiting, onChanged }: Props) {
  const queue = useLoad(() => api.get<Paged<Message>>(`/api/campaigns/${campaignId}/messages${qs({ status: 'AwaitingManualSend', pageSize: 200 })}`), [campaignId, waiting])
  const [done, setDone] = useState<string[]>([])
  const [current, setCurrent] = useState<Message | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [blocked, setBlocked] = useState(false)
  const [copied, setCopied] = useState(false)

  const left = queue.data?.items.filter((m) => !done.includes(m.id)) ?? []

  // Everyone in a campaign gets the same picture. It is loaded early, because copying only works directly after a click.
  const pictureUrl = queue.data?.items.map((m) => m.mediaUrl).find(isPicture)
  const png = useLoad(async () => (pictureUrl ? await loadPng(pictureUrl) : null), [pictureUrl])

  const open = async (m: Message | null) => {
    if (m && png.data) {
      // Copied before WhatsApp opens: a page in the background may not use the clipboard.
      setCopied(await copyPicture(png.data).then(() => true, () => false))
    }
    setCurrent(m)
    // The same window is used for everyone where the browser allows it.
    if (m) setBlocked(!window.open(m.deepLink ?? '', 'medhaplus-whatsapp'))
  }

  const finish = async (m: Message, result: Result) => {
    setError(null)
    setDone((d) => [...d, m.id])
    // Opened before saving, because browsers only allow a new window directly after a click.
    if (current?.id === m.id) void open(left.find((x) => x.id !== m.id) ?? null)
    try {
      await api.post(`/api/messages/${m.id}/manual-confirm`, { sent: result === 'sent', failed: result === 'failed' })
    } catch (e) {
      setDone((d) => d.filter((id) => id !== m.id))
      setError(`${m.recipientName || m.recipient}: the result was not saved. ${(e as Error).message}`)
    }
    onChanged()
  }

  if (left.length === 0 && !error && !queue.error) return null
  const next = left.length > 1 ? ', open next' : ''
  return (
    <div className="card manual-sender">
      <h3>Send from WhatsApp</h3>
      <ErrorBanner error={error || queue.error} />
      {blocked && <Notice kind="warn">Your browser blocked the WhatsApp window. Allow pop-ups for this site, then press Open again.</Notice>}
      {current ? (
        <>
          <p>
            <strong>{current.recipientName || current.recipient}</strong> <span className="mono small muted">{current.recipient}</span> <span className="muted small">· {left.length} left</span>
          </p>
          <pre className="preview-bubble">
            {pictureUrl && <img className="wa-bubble-picture" src={pictureUrl} alt="Picture for this message" />}
            <WhatsAppText text={current.body} />
          </pre>
          {pictureUrl && (
            <Notice kind={copied ? 'info' : 'warn'}>
              {copied ? 'The picture is copied. In WhatsApp, click the message box and press Ctrl+V, then Send.' : 'The picture could not be copied. Right-click it above, choose Copy image, and paste it in WhatsApp with Ctrl+V.'}
            </Notice>
          )}
          <p className="muted small">Press Send in WhatsApp, come back here and choose what happened.</p>
          <div className="inline">
            <button className="btn btn-primary" onClick={() => finish(current, 'sent')}>
              Sent{next}
            </button>
            <button className="btn btn-danger" onClick={() => finish(current, 'failed')}>
              Not on WhatsApp{next}
            </button>
            <button className="btn" onClick={() => finish(current, 'skipped')}>
              Skip
            </button>
            <button className="btn" onClick={() => open(current)}>
              Open again
            </button>
            <button className="btn" onClick={() => open(null)}>
              Pause
            </button>
          </div>
        </>
      ) : (
        left.length > 0 && (
          <>
            <p className="muted small">WhatsApp opens for one person at a time with the message filled in. You press Send there, and one click here saves the result and opens the next person.</p>
            <button className="btn btn-primary" disabled={png.loading} onClick={() => open(left[0])}>
              Start sending ({waiting})
            </button>
          </>
        )
      )}
    </div>
  )
}
