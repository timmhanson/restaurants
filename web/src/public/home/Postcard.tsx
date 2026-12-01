import { Link } from 'react-router-dom'
import { useEffect, useMemo, useRef, useState } from 'react'

/** A picture that looks like a QR code. It is drawn from a fixed pattern and leads nowhere. */
function PretendQr() {
  const cells = useMemo(() => {
    const n = 21
    let seed = 20261129
    const rnd = () => ((seed = (seed * 1103515245 + 12345) & 0x7fffffff) / 0x7fffffff)
    const finder = (x: number, y: number) => [[0, 0], [n - 7, 0], [0, n - 7]].some(([fx, fy]) => x >= fx && x < fx + 7 && y >= fy && y < fy + 7)
    const out: string[] = []
    for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) if (!finder(x, y) && rnd() > 0.52) out.push(`M${x} ${y}h1v1h-1z`)
    return out.join('')
  }, [])
  const eye = (x: number, y: number) => (
    <g key={`${x}-${y}`}>
      <rect x={x} y={y} width="7" height="7" fill="#111" />
      <rect x={x + 1} y={y + 1} width="5" height="5" fill="#fff" />
      <rect x={x + 2} y={y + 2} width="3" height="3" fill="#111" />
    </g>
  )
  return (
    <svg className="qr" viewBox="-1 -1 23 23" shapeRendering="crispEdges" aria-hidden="true">
      <rect x="-1" y="-1" width="23" height="23" fill="#fff" />
      <path d={cells} fill="#111" />
      {eye(0, 0)}{eye(14, 0)}{eye(0, 14)}
    </svg>
  )
}

/**
 * The coupon postcard, to pick up and turn over: it leans toward the pointer, and a click (or Enter) flips it between
 * the designed front and the side with the apology, the reward and the guest's address. It turns over once by itself
 * so nobody misses the other side.
 */
export default function Postcard({ offer, small = false }: { offer: string; small?: boolean }) {
  const [flipped, setFlipped] = useState(false)
  const [tilt, setTilt] = useState<{ x: number; y: number } | null>(null)
  const touched = useRef(false)

  useEffect(() => {
    if (window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) return
    const t = window.setTimeout(() => { if (!touched.current) setFlipped(true) }, 3200)
    return () => window.clearTimeout(t)
  }, [])

  const move = (e: React.PointerEvent<HTMLButtonElement>) => {
    if (e.pointerType !== 'mouse') return
    const r = e.currentTarget.getBoundingClientRect()
    setTilt({ x: ((e.clientY - r.top) / r.height - 0.5) * -10, y: ((e.clientX - r.left) / r.width - 0.5) * 12 })
  }
  const turn = `rotateX(${tilt?.x ?? 4}deg) rotateY(${(flipped ? 180 : 0) + (tilt?.y ?? -9)}deg)`

  return (
    <div className={`mk-stage ${small ? 'small' : ''}`}>
      <div className="mk-chip-float one">
        <span className="dot">✓</span>
        <span>Mailed for you<small>Nothing printed at your end</small></span>
      </div>
      <div className="mk-chip-float two">
        <span className="dot">⏱</span>
        <span>Entered in about a minute<small>The assistant filled it in</small></span>
      </div>
      <button
        type="button"
        className={`mk-card3d ${tilt ? 'tilting' : ''}`}
        style={{ transform: turn }}
        aria-label={flipped ? 'The coupon card, message side. Turn it over to see the front.' : 'The coupon card, front. Turn it over to see the message.'}
        onClick={() => { touched.current = true; setFlipped((f) => !f) }}
        onPointerMove={move}
        onPointerLeave={() => setTilt(null)}
      >
        <span className="mk-face mk-face-design">
          <span className="plate"><i>★</i> Your restaurant</span>
          <span className="big">The next one's<br /><span>on us.</span></span>
          <span className="small">Thank you for telling us. We would love to see you again. Your logo, colours and photo go here.</span>
        </span>
        <span className="mk-face back mk-face-address">
          <span className="msg">
            <span className="from">Your restaurant · 100 Main Street</span>
            <span>Dear Jordan, thank you for letting us know about the fries. We would love the chance to make it right.</span>
            <span className="enjoy">Please enjoy <b>{offer}</b> the next time you visit us.</span>
            <span className="sign">
              <span>
                <span className="sig">Maria Lopez</span>
                <span className="until">General Manager · Good until Feb 28, 2027</span>
              </span>
              <PretendQr />
            </span>
          </span>
          <span className="to">
            <svg className="mk-postmark" viewBox="0 0 120 40" aria-hidden="true">
              {[6, 14, 22, 30].map((y) => <path key={y} d={`M2 ${y}q10 -6 20 0t20 0t20 0t20 0t20 0t16 0`} fill="none" stroke="#3b3a36" strokeWidth="1.6" />)}
            </svg>
            <span className="mk-stamp">POSTAGE<br />PAID</span>
            <span className="addr">Jordan Avery<br />742 Maple Street<br />Springfield, IL 62704</span>
          </span>
        </span>
      </button>
      {small ? (
        <div className="mk-flip-say">
          <span>What lands in their mailbox. Click to turn it over.</span>
          <Link to="/#assistant" className="mk-card-yours">
            <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><path d="M12 2l2.2 6.3L20.5 10.5l-6.3 2.2L12 19l-2.2-6.3L3.5 10.500l6.300-2.200L12 2zM19 15l.9 2.600L22.500 18.500l-2.600.900L19 22l-.900-2.600L15.500 18.500l2.600-.900L19 15z" /></svg>
            <span><b>Make it yours.</b> An AI assistant designs your card around your restaurant, free.</span>
          </Link>
        </div>
      ) : <div className="mk-flip-say">Click the card to turn it over</div>}
    </div>
  )
}
