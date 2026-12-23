import { useEffect, useRef, useState } from 'react'

const EMOJI: Record<string, string> = {
  Faces: '😀 😃 😄 😁 😊 🙂 😉 😍 🥰 😘 😎 🤩 🥳 😇 🤗 🤔 😅 😂 🤣 😢 😭 😮 😴 😷',
  'Hands and people': '👍 👎 👌 🙏 👏 🙌 🤝 💪 👋 ✌️ 🤞 👉 👈 👆 👇 ✍️ 👨‍🏫 👩‍🏫 👨‍🎓 👩‍🎓 👨‍⚕️ 👩‍⚕️ 👨‍👩‍👧 🧒',
  'School and work': '📚 📖 📝 ✏️ 🎓 🏫 🔬 🧪 🧮 💻 📱 📞 📧 📅 ⏰ 📍 📌 📎 📊 📈 💼 🏢 🏥 💊',
  Celebration: '🎉 🎊 🎁 🎂 🏆 🥇 ⭐ 🌟 ✨ 🔥 💐 🌹 🪔 🎆 🎄 🎈',
  Symbols: '✅ ☑️ ✔️ ❌ ⚠️ ❗ ❓ ℹ️ ➡️ ⬅️ ⬆️ ⬇️ 🔴 🟢 🟡 🔵 ❤️ 💚 💙 💛 🔔 📣 💰 ₹ 🆕 🆓 1️⃣ 2️⃣ 3️⃣ 4️⃣ 5️⃣',
}

/** Button that opens a small set of emoji. It stays open, so that several can be added. */
export default function EmojiPicker({ onPick }: { onPick: (emoji: string) => void }) {
  const box = useRef<HTMLDivElement>(null)
  const [open, setOpen] = useState(false)

  useEffect(() => {
    if (!open) return
    const close = (e: Event) => {
      if (e instanceof KeyboardEvent ? e.key === 'Escape' : !box.current?.contains(e.target as Node)) setOpen(false)
    }
    document.addEventListener('mousedown', close)
    document.addEventListener('keydown', close)
    return () => {
      document.removeEventListener('mousedown', close)
      document.removeEventListener('keydown', close)
    }
  }, [open])

  return (
    <div className="emoji-anchor" ref={box}>
      <button type="button" aria-label="Emoji" aria-expanded={open} title="Emoji" onMouseDown={(e) => e.preventDefault()} onClick={() => setOpen(!open)}>
        😊 Emoji
      </button>
      {open && (
        <div className="emoji-picker" role="group" aria-label="Choose an emoji">
          {Object.entries(EMOJI).map(([group, list]) => (
            <div key={group}>
              <div className="muted small">{group}</div>
              <div className="emoji-grid">
                {list.split(' ').map((e) => (
                  <button key={e} type="button" aria-label={e} onMouseDown={(x) => x.preventDefault()} onClick={() => onPick(e)}>
                    {e}
                  </button>
                ))}
              </div>
            </div>
          ))}
          <div className="muted small">For every emoji, press Windows + . in the text.</div>
        </div>
      )}
    </div>
  )
}
