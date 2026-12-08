import { useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import { usePrintKit } from '../api/printKit'
import type { CardElement, GroupSettings, PostcardFieldKey, PostcardSettings, PrintLayoutSuggestion } from '../api/types'
import CardLayoutEditor from './CardLayoutEditor'
import PostcardFace, { FIELD_LABELS, type CardContent } from './PostcardFace'
import { Alert, Field, Spinner, addMonths, today } from './ui'
import { OWN_POSTAGE } from '../features'

export function sampleCard(settings: Pick<GroupSettings, 'couponOffers' | 'couponValidityMonths'>): CardContent {
  return {
    guestFirstName: 'Pat', guestLastName: 'Sample', streetAddress: '123 Main Street', city: 'Joliet', state: 'IL', zip: '60431',
    couponOffer: settings.couponOffers[0] ?? 'Free Value Basket', dateIssued: today(), expiresOn: addMonths(today(), settings.couponValidityMonths), authorizedBy: 'A. Manager',
  }
}

/**
 * How coupon cards print: which card stock, its size, where each blank lands on pre-printed cards, and whether
 * postage may be bought. The preview is the card at its real size.
 */
export default function PostcardSettingsEditor({ settings, onChange, dirty }: { settings: GroupSettings; onChange: (p: PostcardSettings) => void; dirty: boolean }) {
  const p = settings.postcard
  const set = <K extends keyof PostcardSettings>(k: K, v: PostcardSettings[K]) => onChange({ ...p, [k]: v })
  const num = (v: string) => (v === '' || Number.isNaN(Number(v)) ? 0 : Number(v))
  const setField = (k: PostcardFieldKey, change: Partial<PostcardSettings['fields'][PostcardFieldKey]>) => onChange({ ...p, fields: { ...p.fields, [k]: { ...p.fields[k], ...change } } })
  const designed = p.layout === 'designed'
  const preprinted = p.stock === 'Preprinted'
  const { kit, error: kitError, reload } = usePrintKit(designed)
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [note, setNote] = useState<string | null>(null)
  const [tries, setTries] = useState<{ used: number; allowed: number } | null>(null)
  const [photo, setPhoto] = useState<File | null>(null)
  const [about, setAbout] = useState('')
  const photoInput = useRef<HTMLInputElement>(null)
  // One key for each press of "Find the blanks", so a press that arrives twice is one try.
  const pressKey = useRef('')

  /** The card as it is mailed, with the guest's address and a place for the stamp: what a layout starts from. */
  const fromDesign = async () => {
    setBusy('start')
    setError(null)
    try {
      const items = await api.get<CardElement[]>('/print-layout/start')
      onChange({ ...p, layout: 'designed', items })
      setNote('Started from your card design.')
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(null)
    }
  }
  const chooseDesigned = () => (p.items?.length ? onChange({ ...p, layout: 'designed' }) : void fromDesign())

  const findBlanks = async () => {
    if (!photo) return
    setBusy('find')
    setError(null)
    setNote(null)
    pressKey.current ||= crypto.randomUUID()
    try {
      const form = new FormData()
      form.append('picture', photo)
      form.append('requestKey', pressKey.current)
      if (about.trim()) form.append('notes', about.trim())
      const found = await api.post<PrintLayoutSuggestion>('/print-layout/suggest', form)
      pressKey.current = ''
      setTries({ used: found.used, allowed: found.allowed })
      onChange({ ...p, layout: 'designed', items: found.items })
      reload()
      setPhoto(null)
      setAbout('')
      setNote('The assistant placed each blank it found over a picture of your card. Check each one, move any that is off, then print a test card.')
    } catch (e) {
      pressKey.current = ''
      setError((e as Error).message)
    } finally {
      setBusy(null)
    }
  }

  const uploadPicture = async (kind: string, file: File) => {
    setBusy('picture')
    setError(null)
    try {
      await api.upload(`/card-designs/group/images/${kind}`, file)
      reload()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(null)
    }
  }
  const help = tries ?? kit?.help
  const left = help ? Math.max(0, help.allowed - help.used) : 0

  return (
    <div className="panel">
      <h2>Printing coupon cards onto postcards</h2>
      <fieldset className="role-choice" style={{ marginBottom: '0.75rem' }}>
        <legend>Card stock</legend>
        <div className="source-choice two" role="radiogroup">
          <label className={p.stock === 'Preprinted' ? 'selected' : ''}>
            <input type="radio" name="stock" checked={p.stock === 'Preprinted'} onChange={() => set('stock', 'Preprinted')} />
            <span className="source-label">Pre-printed cards</span>
            <span className="source-hint">Your cards already carry the wording. Only what is filled in for each card is printed.</span>
          </label>
          <label className={p.stock === 'Blank' ? 'selected' : ''}>
            <input type="radio" name="stock" checked={p.stock === 'Blank'} onChange={() => set('stock', 'Blank')} />
            <span className="source-label">Blank postcards</span>
            <span className="source-hint">The whole card is printed: wording, coupon details, return address and the guest's address.</span>
          </label>
        </div>
      </fieldset>
      <fieldset className="role-choice" style={{ marginBottom: '0.75rem' }}>
        <legend>How the card is laid out</legend>
        <div className="source-choice two" role="radiogroup">
          <label className={!designed ? 'selected' : ''}>
            <input type="radio" name="print-layout" checked={!designed} onChange={() => onChange({ ...p, layout: 'positions' })} />
            <span className="source-label">{preprinted ? 'A table of positions' : 'The site’s own card'}</span>
            <span className="source-hint">
              {preprinted ? 'Type how far from the card’s corner each blank is. One text size for everything.' : 'A plain coupon card with the wording, the return address and the guest’s address. Nothing to set up.'}
            </span>
          </label>
          <label className={designed ? 'selected' : ''}>
            <input type="radio" name="print-layout" checked={designed} onChange={chooseDesigned} disabled={busy !== null} />
            <span className="source-label">Laid out in the card designer</span>
            <span className="source-hint">
              Starts from your card design, so it matches the cards that are mailed for you. Move, resize and restyle anything, add words and pictures
              {preprinted ? ', or have the assistant find the blanks on a picture of your card, free.' : '.'}
            </span>
          </label>
        </div>
      </fieldset>
      {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
      {note && <Alert kind="success" onClose={() => setNote(null)}>{note}</Alert>}
      <div className="form-row">
        <Field label="Card width (inches)" hint="Measured the way the card feeds through the printer.">
          <input type="number" step="0.01" min={3} max={11} value={p.widthIn} onChange={(e) => set('widthIn', num(e.target.value))} />
        </Field>
        <Field label="Card height (inches)">
          <input type="number" step="0.01" min={3} max={9} value={p.heightIn} onChange={(e) => set('heightIn', num(e.target.value))} />
        </Field>
        {!designed && (
          <Field label="Text size (points)">
            <input type="number" step="0.5" min={7} max={18} value={p.fontPt} onChange={(e) => set('fontPt', num(e.target.value))} />
          </Field>
        )}
        <Field label="Move everything right (inches)" hint="Negative moves left. Use it to line up with your printer.">
          <input type="number" step="0.01" min={-1} max={1} value={p.nudgeXIn} onChange={(e) => set('nudgeXIn', num(e.target.value))} />
        </Field>
        <Field label="Move everything down (inches)" hint="Negative moves up.">
          <input type="number" step="0.01" min={-1} max={1} value={p.nudgeYIn} onChange={(e) => set('nudgeYIn', num(e.target.value))} />
        </Field>
      </div>
      <p className="legend-note">
        USPS charges the postcard rate for cards up to 6 × 4.25 inches; larger cards need letter postage.
      </p>

      {designed && (
        <>
          <h3 style={{ marginTop: '1rem' }}>The card, laid out</h3>
          <p className="legend-note">
            {preprinted
              ? 'Your cards already carry the wording, so only what is filled in for each card is printed: the offer, the dates, the signature, the guest’s name and address, and the QR code, each exactly where it sits below. Everything faint is on your card already; it is there to line things up with and is never printed.'
              : 'Everything below is printed on the blank card. Leave the top right corner clear for the stamp.'}{' '}
            The designer works on a 6 × 4 inch card, measured from its top-left corner.
          </p>
          {preprinted && kit?.help.available && help && (
            <div style={{ border: '1px solid var(--border)', borderRadius: 6, padding: '0.9rem', marginBottom: '0.75rem' }}>
              <strong>Have the blanks found for you</strong> <span className="muted">(free)</span>
              <p className="legend-note" style={{ marginTop: 4 }}>
                Upload a scan or a straight-on photo of the side of your card that gets filled in, cropped to the card’s edges. The assistant finds each
                blank and places the items over your picture, replacing the layout below. You then adjust and save as usual.{' '}
                {left > 0 ? `${left} of your group’s ${help.allowed} free tries left.` : `Your group has used its ${help.allowed} free tries.`}
              </p>
              <div className="form-row" style={{ alignItems: 'flex-end' }}>
                <div className="field">
                  <span className="field-label">Picture of your card</span>
                  <input ref={photoInput} type="file" accept="image/png,image/jpeg" hidden aria-label="Choose a picture of your pre-printed card"
                    onChange={(e) => { setPhoto(e.target.files?.[0] ?? null); e.target.value = '' }} />
                  <button type="button" className="btn" onClick={() => photoInput.current?.click()} disabled={busy !== null || left === 0}>{photo ? `Chosen: ${photo.name.length > 28 ? `${photo.name.slice(0, 28)}…` : photo.name}` : 'Choose a picture'}</button>
                </div>
                <Field label="Anything to know about it (optional)">
                  <input value={about} maxLength={300} onChange={(e) => setAbout(e.target.value)} placeholder="For example: we sign by hand" />
                </Field>
                <div className="field">
                  <button type="button" className="btn btn-primary" onClick={findBlanks} disabled={!photo || busy !== null || left === 0}>
                    {busy === 'find' ? 'Looking at your card…' : 'Find the blanks for me'}
                  </button>
                </div>
              </div>
            </div>
          )}
          {kitError && <Alert kind="error">The designer could not be loaded: {kitError}</Alert>}
          {!kit ? (
            !kitError && <Spinner />
          ) : (
            <CardLayoutEditor side="print" preprinted={preprinted} elements={p.items ?? []} onChange={(items) => onChange({ ...p, items })} ink={kit.ink} background="#ffffff"
              images={kit.pictures} mergeFields={kit.fields} sampleQr={kit.sampleQr} canEdit={kit.canEdit} busy={busy !== null}
              onUploadPicture={uploadPicture} onStartAgain={fromDesign} startAgainLabel="Start again from your card design" />
          )}
        </>
      )}

      {!designed && p.stock === 'Preprinted' && (
        <>
          <h3 style={{ marginTop: '1rem' }}>Where each blank is printed</h3>
          <p className="legend-note">
            Measure on one of your cards from its top-left corner to where the writing should start: inches across, then inches down. Print a test onto
            plain paper, hold it against a card up to the light, and adjust.
          </p>
          <div className="table-wrap" style={{ boxShadow: 'none' }}>
            <table>
              <thead>
                <tr><th>Print</th><th>Blank</th><th>Inches from the left</th><th>Inches from the top</th></tr>
              </thead>
              <tbody>
                {(Object.keys(FIELD_LABELS) as PostcardFieldKey[]).map((k) => (
                  <tr key={k}>
                    <td><input type="checkbox" aria-label={`Print ${FIELD_LABELS[k]}`} checked={p.fields[k].show} onChange={(e) => setField(k, { show: e.target.checked })} /></td>
                    <td>{FIELD_LABELS[k]}</td>
                    <td><input type="number" step="0.01" min={0} max={p.widthIn} aria-label={`${FIELD_LABELS[k]}: inches from the left`} value={p.fields[k].x} onChange={(e) => setField(k, { x: num(e.target.value) })} disabled={!p.fields[k].show} /></td>
                    <td><input type="number" step="0.01" min={0} max={p.heightIn} aria-label={`${FIELD_LABELS[k]}: inches from the top`} value={p.fields[k].y} onChange={(e) => setField(k, { y: num(e.target.value) })} disabled={!p.fields[k].show} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}

      <h3 style={{ marginTop: '1rem' }}>Preview (real size)</h3>
      <div className="print-scroll" style={{ padding: '0.25rem' }}>
        <PostcardFace card={sampleCard(settings)} settings={p} validityMonths={settings.couponValidityMonths} outline qr="sample" kit={kit} />
      </div>
      <p className="legend-note">
        {dirty ? 'Saving your change…' : <Link to="/print-test">Print a test card</Link>}
      </p>

      {OWN_POSTAGE && (
        <>
      <h3 style={{ marginTop: '1rem' }}>Postage</h3>
      <label className="check">
        <input type="checkbox" checked={p.allowBoughtPostage} onChange={(e) => set('allowBoughtPostage', e.target.checked)} />
        <span>
          Allow postage to be bought when printing <span className="muted">(only people given the "buy postage" permission can, and only once this group's EasyPost account is added
          under Postage account below). Stamps by hand always work.</span>
        </span>
      </label>
        </>
      )}
    </div>
  )
}
