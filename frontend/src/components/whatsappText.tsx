import { Fragment, type ReactNode } from 'react'
import { INLINE } from './whatsappFormat'

function inline(text: string): ReactNode {
  const m = INLINE.exec(text)
  if (!m) return text
  const Tag = { '*': 'strong', _: 'em', '~': 's' }[m[2]] as 'strong' | 'em' | 's' | undefined
  return (
    <>
      {text.slice(0, m.index)}
      {Tag ? <Tag>{inline(m[3])}</Tag> : <code>{m[1]}</code>}
      {inline(text.slice(m.index + m[0].length))}
    </>
  )
}

/** Shows text the way WhatsApp does: *bold*, _italic_, ~strike~, `code`, ```monospace```, lists and quotes. */
export function WhatsAppText({ text }: { text: string }) {
  return (
    <>
      {text.split(/```([\s\S]+?)```/).map((part, i) =>
        i % 2 ? (
          <code key={i}>{part}</code>
        ) : (
          part.split('\n').map((line, j) => {
            const quote = /^> (.*)/.exec(line)
            const bullet = /^[-*] (.*)/.exec(line)
            return (
              <Fragment key={`${i}-${j}`}>
                {j > 0 && '\n'}
                {quote ? <span className="wa-quote">{inline(quote[1])}</span> : bullet ? <>• {inline(bullet[1])}</> : inline(line)}
              </Fragment>
            )
          })
        ),
      )}
    </>
  )
}
