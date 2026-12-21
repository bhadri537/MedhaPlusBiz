import { useState } from 'react'

export interface BarDatum {
  label: string
  value: number
  detail?: string
}

/**
 * Single-series vertical bar chart (one hue, no legend) with a per-bar hover tooltip
 * and a table view for accessibility.
 */
export function BarChart({ data, title, valueLabel, height = 180 }: { data: BarDatum[]; title: string; valueLabel: string; height?: number }) {
  const [hover, setHover] = useState<number | null>(null)
  const [asTable, setAsTable] = useState(false)
  const max = Math.max(1, ...data.map((d) => d.value))
  const ticks = niceTicks(max)
  const top = ticks[ticks.length - 1]
  const width = 640
  const pad = { l: 36, r: 8, t: 8, b: 24 }
  const plotW = width - pad.l - pad.r
  const plotH = height - pad.t - pad.b
  const slot = plotW / Math.max(1, data.length)
  const barW = Math.max(4, Math.min(28, slot - 2))

  return (
    <figure className="chart">
      <figcaption className="chart-head">
        <span>{title}</span>
        <button className="btn-link" onClick={() => setAsTable((t) => !t)}>
          {asTable ? 'Show chart' : 'Show table'}
        </button>
      </figcaption>
      {asTable ? (
        <table className="table compact">
          <thead>
            <tr>
              <th>Day</th>
              <th className="num">{valueLabel}</th>
            </tr>
          </thead>
          <tbody>
            {data.map((d) => (
              <tr key={d.label}>
                <td>{d.label}</td>
                <td className="num">{d.value}</td>
              </tr>
            ))}
          </tbody>
        </table>
      ) : (
        <div className="chart-plot">
          <svg viewBox={`0 0 ${width} ${height}`} role="img" aria-label={`${title}: bar chart of ${valueLabel} per day`}>
            {ticks.map((t) => {
              const y = pad.t + plotH - (t / top) * plotH
              return (
                <g key={t}>
                  <line x1={pad.l} x2={width - pad.r} y1={y} y2={y} className={t === 0 ? 'axis' : 'grid'} />
                  <text x={pad.l - 6} y={y + 4} textAnchor="end" className="tick">
                    {t}
                  </text>
                </g>
              )
            })}
            {data.map((d, i) => {
              const h = (d.value / top) * plotH
              const x = pad.l + i * slot + (slot - barW) / 2
              const y = pad.t + plotH - h
              const r = Math.min(4, barW / 2, h)
              return (
                <g key={d.label} onMouseEnter={() => setHover(i)} onMouseLeave={() => setHover(null)}>
                  {/* hit target larger than the mark */}
                  <rect x={pad.l + i * slot} y={pad.t} width={slot} height={plotH} fill="transparent" />
                  {h > 0 && <path d={roundedTop(x, y, barW, h, r)} className={`bar ${hover === i ? 'bar-hover' : ''}`} />}
                  {(i % Math.ceil(data.length / 7) === 0 || i === data.length - 1) && (
                    <text x={x + barW / 2} y={height - 6} textAnchor="middle" className="tick">
                      {d.label}
                    </text>
                  )}
                </g>
              )
            })}
          </svg>
          {hover !== null && (
            <div className="tooltip" style={{ left: `${((pad.l + hover * slot + slot / 2) / width) * 100}%` }}>
              <strong>{data[hover].label}</strong>
              <span>
                {data[hover].value} {valueLabel}
              </span>
              {data[hover].detail && <span className="muted">{data[hover].detail}</span>}
            </div>
          )}
        </div>
      )}
    </figure>
  )
}

/** Horizontal bars for a short list of categories, each directly labelled with its value. */
export function HBarList({ items }: { items: { label: string; value: number }[] }) {
  const max = Math.max(1, ...items.map((i) => i.value))
  return (
    <ul className="hbar-list">
      {items.map((i) => (
        <li key={i.label} title={`${i.label}: ${i.value}`}>
          <span className="hbar-label">{i.label}</span>
          <span className="hbar-track">
            <span className="hbar-fill" style={{ width: `${(i.value / max) * 100}%` }} />
          </span>
          <span className="hbar-value">{i.value}</span>
        </li>
      ))}
    </ul>
  )
}

function roundedTop(x: number, y: number, w: number, h: number, r: number) {
  return `M${x},${y + h} V${y + r} Q${x},${y} ${x + r},${y} H${x + w - r} Q${x + w},${y} ${x + w},${y + r} V${y + h} Z`
}

function niceTicks(max: number): number[] {
  const step = Math.pow(10, Math.floor(Math.log10(max)))
  const unit = [1, 2, 5, 10].map((m) => m * step).find((u) => max / u <= 5) ?? step * 10
  const n = Math.ceil(max / unit)
  return Array.from({ length: n + 1 }, (_, i) => Math.round(i * unit))
}
