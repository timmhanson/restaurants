import type { CSSProperties, ReactNode } from 'react'
import type { CardElement, CardFont } from '../api/types'

/**
 * How one item of a card laid out in the card designer is drawn in the browser: by the designer itself, and by the
 * cards a group prints in the restaurant. It mirrors what the server sends a mail house (CardElements.Render):
 * same positions, same typefaces. Change them together.
 */
export const FONTS: Record<CardFont, { label: string; css: string }> = {
  sans: { label: 'Plain (like Arial)', css: "'Arimo',Arial,Helvetica,sans-serif" },
  geometric: { label: 'Round and wide (good for names and headings)', css: "'Montserrat','Helvetica Neue',Arial,sans-serif" },
  narrow: { label: 'Narrow (good for small print)', css: "'Roboto Condensed','Arial Narrow',Arial,sans-serif" },
  script: { label: 'Signature (a flowing hand)', css: "'Great Vibes','Snell Roundhand','Brush Script MT',cursive" },
}

/** The same typeface files the mailed card carries, so the designer, the print and the mail match. */
export const FONT_FACES = (
  [
    ['Arimo', 'arimo-latin-400-normal', 400, 'normal'], ['Arimo', 'arimo-latin-700-normal', 700, 'normal'],
    ['Arimo', 'arimo-latin-400-italic', 400, 'italic'], ['Arimo', 'arimo-latin-700-italic', 700, 'italic'],
    ['Montserrat', 'montserrat-latin-500-normal', 400, 'normal'], ['Montserrat', 'montserrat-latin-700-normal', 700, 'normal'],
    ['Montserrat', 'montserrat-latin-500-italic', 400, 'italic'],
    ['Roboto Condensed', 'roboto-condensed-latin-400-normal', 400, 'normal'], ['Roboto Condensed', 'roboto-condensed-latin-700-normal', 700, 'normal'],
    ['Great Vibes', 'great-vibes-latin-400-normal', 400, 'normal'],
  ] as const
).map(([family, file, weight, style]) => `@font-face{font-family:'${family}';font-style:${style};font-weight:${weight};src:url('/card-fonts/${file}.woff2') format('woff2')}`).join('')

export const QR_CAPTION = 'Staff: scan to check'

/** A run of words: live when it came from a field that differs from card to card. */
export interface Segment { text: string; live: boolean }

/**
 * The words with their fields filled in, line by line, as the server does it: a line that held only fields and
 * comes out empty is dropped (so an address block leaves no gap for a web address that was never set).
 */
export function fillSegments(text: string | null | undefined, values: Record<string, string>, perCard?: ReadonlySet<string>): Segment[][] {
  if (!text) return []
  const lines: Segment[][] = []
  for (const line of text.replace(/\r/g, '').split('\n')) {
    const parts: Segment[] = []
    let hadField = false
    let at = 0
    for (const m of line.matchAll(/\{([A-Za-z]+)\}/g)) {
      const key = m[1]
      if (!(key in values)) continue
      if (m.index > at) parts.push({ text: line.slice(at, m.index), live: false })
      parts.push({ text: values[key], live: perCard?.has(key) ?? false })
      hadField = true
      at = m.index + m[0].length
    }
    if (at < line.length) parts.push({ text: line.slice(at), live: false })
    if (hadField && !parts.map((p) => p.text).join('').trim()) continue
    lines.push(parts)
  }
  return lines
}

export function fillFields(text: string | null | undefined, values: Record<string, string>): string {
  return fillSegments(text, values).map((line) => line.map((p) => p.text).join('')).join('\n')
}

export interface DrawWith {
  /** What each field prints on this card. */
  values: Record<string, string>
  /** What "the card's ink colour" is. */
  ink: string
  /** The address of an uploaded picture, by its kind. */
  picture: (kind?: string | null) => string | undefined
  /** This card's QR code as a picture address. Without one the code and its caption are left off. */
  qr?: string
  /**
   * "guide" is for pre-printed stock: the card's wording is on the card already, so only what is filled in for each
   * card is printed. Everything else is drawn faintly, to line things up with on the screen, and is hidden when the
   * page is printed (class print-guide).
   */
  mode?: 'all' | 'guide'
  /** The fields that differ from card to card. */
  perCard?: ReadonlySet<string>
  /** In the designer: empty items and missing pictures get a stand-in so they can still be picked up. */
  designing?: boolean
  /** In the designer: whether the card has a QR code at all (its caption is left off a card without one). */
  hasQr?: boolean
}

const GUIDE = 'print-guide'
const faint: CSSProperties = { opacity: 0.38 }

/** Whether an item puts any ink on a pre-printed card. */
export function printsOnPreprinted(el: CardElement, perCard: ReadonlySet<string>): boolean {
  if (el.always || el.type === 'qr') return true
  if (el.type !== 'text' && el.type !== 'fill') return false
  return [...`${el.type === 'fill' ? el.value ?? '' : el.text ?? ''}`.matchAll(/\{([A-Za-z]+)\}/g)].some((m) => perCard.has(m[1]))
}

/** One item, without its place on the card: the caller puts it at (x, y) and gives it its width. Null when it prints nothing. */
export function drawItem(el: CardElement, w: DrawWith): ReactNode {
  const colour = el.color === 'ink' ? w.ink : el.color
  const perCard = w.perCard ?? new Set<string>()
  // On pre-printed stock an item is on the card already unless it is marked to print all the same.
  const guide = w.mode === 'guide' && !el.always
  const type: CSSProperties = { fontFamily: FONTS[el.font]?.css ?? FONTS.sans.css, fontSize: `${el.size}pt`, lineHeight: el.lineHeight, color: colour }

  if (el.type === 'text') {
    const lines = fillSegments(el.text, w.values, perCard)
    const words = lines.map((l) => l.map((p) => p.text).join('')).join('\n')
    if (!words || (words === QR_CAPTION && (!w.qr || w.hasQr === false))) {
      if (!w.designing) return null
      return <div style={{ ...type, fontStyle: 'italic', opacity: 0.55, minHeight: '0.14in' }}>{el.text?.trim() ? `${el.text} (nothing to print on the sample card)` : 'Empty: type some words'}</div>
    }
    const look: CSSProperties = { ...type, whiteSpace: 'pre-wrap', overflowWrap: 'break-word', textAlign: el.align, fontWeight: el.bold ? 700 : 400, fontStyle: el.italic ? 'italic' : 'normal' }
    if (!guide) return <div style={look}>{words}</div>
    // Words already on the card keep their room, so what is filled in lands exactly where it does on the mailed card.
    const anyLive = lines.some((l) => l.some((p) => p.live && p.text.trim()))
    return (
      <div style={look} className={anyLive ? undefined : GUIDE}>
        {lines.map((line, i) => (
          <span key={i}>
            {i > 0 && '\n'}
            {line.map((p, j) => (p.live ? <span key={j}>{p.text}</span> : <span key={j} className={GUIDE} style={faint}>{p.text}</span>))}
          </span>
        ))}
      </div>
    )
  }

  if (el.type === 'fill') {
    const rule = `${el.thickness}pt solid ${colour}`
    // What is filled in can have a typeface and size of its own: a signature in the signature hand, say.
    const script = el.valueFont === 'script' || (!el.valueFont && el.font === 'script')
    const valueType: CSSProperties = {
      ...(el.valueFont && FONTS[el.valueFont] ? { fontFamily: FONTS[el.valueFont].css } : {}),
      fontSize: el.valueSize ? `${el.valueSize}pt` : '1.1em',
      fontWeight: el.italic || script ? 400 : 700,
      fontStyle: el.italic && !script ? 'italic' : 'normal',
      ...(script ? { overflow: 'visible', lineHeight: 1, marginBottom: '-0.03in' } : {}),
    }
    const label = fillFields(el.text, w.values)
    const value = fillSegments(el.value, w.values, perCard)[0] ?? []
    const valueStyle: CSSProperties = { flex: 1, minWidth: 0, padding: '0 0.04in', whiteSpace: 'nowrap', overflow: 'hidden', color: '#1d1d1f', ...valueType }
    if (!guide)
      return (
        <div style={{ ...type, display: 'flex', alignItems: 'flex-end', ...(el.lineUnderLabel ? { paddingBottom: '0.01in', borderBottom: rule } : {}) }}>
          <span style={{ flex: 'none', paddingRight: '0.05in', fontWeight: el.bold ? 700 : 400 }}>{label}</span>
          <span style={{ ...valueStyle, borderBottom: el.lineUnderLabel ? undefined : rule }}>
            {value.map((p) => p.text).join('')}&nbsp;
          </span>
        </div>
      )
    // The label and the line are on the card: they are drawn faintly, as a separate layer, so hiding them at print moves nothing.
    return (
      <div style={{ position: 'relative' }}>
        <div className={GUIDE} aria-hidden="true" style={{ ...type, ...faint, position: 'absolute', inset: 0, display: 'flex', alignItems: 'flex-end', ...(el.lineUnderLabel ? { paddingBottom: '0.01in', borderBottom: rule } : {}) }}>
          <span style={{ flex: 'none', paddingRight: '0.05in', fontWeight: el.bold ? 700 : 400 }}>{label}</span>
          <span style={{ ...valueStyle, borderBottom: el.lineUnderLabel ? undefined : rule }}>&nbsp;</span>
        </div>
        <div style={{ ...type, display: 'flex', alignItems: 'flex-end', ...(el.lineUnderLabel ? { paddingBottom: '0.01in', borderBottom: `${el.thickness}pt solid transparent` } : {}) }}>
          <span style={{ flex: 'none', paddingRight: '0.05in', fontWeight: el.bold ? 700 : 400, visibility: 'hidden' }}>{label}</span>
          <span style={{ ...valueStyle, borderBottom: el.lineUnderLabel ? undefined : `${el.thickness}pt solid transparent` }}>
            {value.map((p, j) => (p.live ? <span key={j}>{p.text}</span> : <span key={j} className={GUIDE} style={faint}>{p.text}</span>))}&nbsp;
          </span>
        </div>
      </div>
    )
  }

  const hide = guide ? { className: GUIDE, style: faint } : {}
  if (el.type === 'line') {
    const line = <div style={{ borderTop: `${el.thickness}pt solid ${colour}` }} />
    // In the designer a thin line gets a taller invisible strip around it, so it is easy to pick up.
    return <div {...hide}>{w.designing ? <div style={{ padding: '0.04in 0', margin: '-0.04in 0' }}>{line}</div> : line}</div>
  }
  if (el.type === 'box') return <div {...hide}><div style={{ height: `${Math.max(el.h, 0.05)}in`, border: `${el.thickness}pt solid ${colour}`, boxSizing: 'border-box' }} /></div>
  if (el.type === 'image') {
    const url = w.picture(el.image)
    const size: CSSProperties = { width: '100%', height: `${Math.max(el.h, 0.05)}in`, display: 'block' }
    if (url) return <div {...hide}><img src={url} alt="" draggable={false} style={{ ...size, objectFit: 'contain', objectPosition: `${el.align} center` }} /></div>
    if (!w.designing) return null
    return <div style={{ ...size, boxSizing: 'border-box', border: '1px dashed #8a93a3', background: 'rgba(120,130,150,.08)', color: '#5b6474', font: '7pt/1.1 Arial, sans-serif', display: 'flex', alignItems: 'center', justifyContent: 'center', textAlign: 'center' }}>Picture: upload one below</div>
  }
  if (!w.qr) return null
  if (w.qr === 'sample')
    return (
      <div style={{ width: '100%', height: `${el.w}in`, boxSizing: 'border-box', border: '1px dashed #555', display: 'flex', alignItems: 'center', justifyContent: 'center', font: '7pt/1.1 Arial, sans-serif', textAlign: 'center', color: '#333' }}>
        QR code
      </div>
    )
  return <img src={w.qr} alt="" draggable={false} style={{ width: '100%', height: `${el.w}in`, display: 'block' }} />
}
