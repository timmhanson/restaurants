import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react'
import type { AiProcessResponse } from '../api/types'
import { AiCardPanel } from './AiAssistant'
import { api, ApiError } from '../api/client'
import { type CommentRequest, type CommentSummary, type DuplicateCheckResult } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import AddressCheckNote from './AddressCheckNote'
import AddressSuggestInput from './AddressSuggestInput'
import { Alert, Field, Modal, addMonths, fmtDate, today } from './ui'

export type CardFormValues = Omit<CommentRequest, 'force'>

export function emptyCard(restaurantId: number, offer = ''): CardFormValues {
  const t = today()
  return {
    restaurantId,
    source: '',
    guestFirstName: '',
    guestLastName: '',
    streetAddress: '',
    city: '',
    state: '',
    zip: '',
    phone: '',
    couponOffer: offer,
    dateIssued: t,
    authorizedBy: '',
    visitDate: t,
    reason: '',
    reasonDetails: '',
    notes: '',
    guestEmail: '',
    emailSubject: '',
    emailBody: '',
    mood: null,
  }
}

export function cardFromSummary(c: CommentSummary): CardFormValues {
  return {
    restaurantId: c.restaurantId,
    source: c.source ?? '',
    guestFirstName: c.guestFirstName,
    guestLastName: c.guestLastName,
    streetAddress: c.streetAddress ?? '',
    city: c.city ?? '',
    state: c.state ?? '',
    zip: c.zip ?? '',
    phone: c.phone ?? '',
    couponOffer: c.couponOffer ?? '',
    dateIssued: c.dateIssued,
    authorizedBy: c.authorizedBy ?? '',
    visitDate: c.visitDate,
    reason: c.reason,
    reasonDetails: c.reasonDetails ?? '',
    notes: c.notes ?? '',
    guestEmail: c.guestEmail ?? '',
    emailSubject: c.emailSubject ?? '',
    emailBody: c.emailBody ?? '',
    mood: c.mood ?? null,
  }
}

export function DuplicateAlert({ check, showDetails, onDismiss }: { check: DuplicateCheckResult; showDetails: boolean; onDismiss?: () => void }) {
  if (!check.exactDuplicate && !check.likelyDuplicate && !check.repeatGuest) return null
  const kind = check.exactDuplicate ? 'error' : 'warn'
  const title = check.exactDuplicate
    ? 'This card looks like it was already entered'
    : check.likelyDuplicate
      ? 'Possible duplicate: another card for this guest around the same visit'
      : `Repeat guest: ${check.priorCount} previous card${check.priorCount === 1 ? '' : 's'} on file`
  return (
    <Alert kind={kind} onClose={onDismiss}>
      <strong>{title}</strong>
      {check.message && <div>{check.message}</div>}
      {check.repeatGuest && !check.exactDuplicate && check.priorCount > 0 && (
        <div>
          This guest has received {check.priorCount + 1} card{check.priorCount + 1 === 1 ? '' : 's'} including this one (alert threshold is {check.threshold}).
        </div>
      )}
      {showDetails && check.priorComments.length > 0 && (
        <ul className="dup-prior">
          {check.priorComments.slice(0, 6).map((p) => (
            <li key={p.id}>
              {fmtDate(p.visitDate)} · {p.restaurantName} · {p.reason}
              {p.couponOffer ? ` · sent ${p.couponOffer}` : ''} · entered by {p.createdByName}
              {p.responded ? ' · responded' : ' · not responded'}
            </li>
          ))}
          {check.priorComments.length > 6 && <li>…and {check.priorComments.length - 6} more</li>}
        </ul>
      )}
    </Alert>
  )
}

/** The team login's signature for a restaurant, as changed from this form since the page loaded. */
const savedSigners = new Map<number, string>()

interface Props {
  initial: CardFormValues
  editingId?: number
  onSaved: (saved: CommentSummary) => void
  onCancel?: () => void
  submitLabel?: string
}

/**
 * The postcard entry form, shared by "Enter card" and "Edit comment".
 * Runs /comments/check as the guest fields are filled in, and again on submit.
 */
export default function CardForm({ initial, editingId, onSaved, onCancel, submitLabel }: Props) {
  const { restaurants, settings, has, isTeamMember, user } = useAuth()
  const [v, setV] = useState<CardFormValues>(initial)
  // The optional email to the guest, and the AI assistant's requests made while this card is filled in.
  const [emailOpen, setEmailOpen] = useState(Boolean(initial.guestEmail || initial.emailBody))
  const [aiKeys, setAiKeys] = useState<string[]>([])
  /** What the assistant read is put into the card, leaving alone anything it was not told. The person checks it all. */
  const fillFromAssistant = (a: AiProcessResponse) => {
    const f = a.fields
    setAiKeys((keys) => [...keys, a.requestKey])
    setNeedsForce(false)
    setV((s) => ({
      ...s,
      guestFirstName: f.guestFirstName ?? s.guestFirstName, guestLastName: f.guestLastName ?? s.guestLastName, phone: f.phone ?? s.phone,
      streetAddress: f.streetAddress ?? s.streetAddress, city: f.city ?? s.city, state: f.state ?? s.state, zip: f.zip ?? s.zip,
      visitDate: f.visitDate ?? s.visitDate, source: f.source ?? s.source, reason: f.reason ?? s.reason, reasonDetails: f.details ?? s.reasonDetails,
      couponOffer: a.couponOffer ?? s.couponOffer, mood: f.mood,
      guestEmail: f.email ?? s.guestEmail, emailSubject: f.emailSubject ?? s.emailSubject, emailBody: f.emailBody ?? s.emailBody,
    }))
    if (f.email || f.emailBody) setEmailOpen(true)
  }
  // Who signs a new card unless another name is typed: a manager, owner or administrator signs with their own
  // name; a card entered with the shared team login takes the name set for its restaurant.
  const signsOwn = user?.role === 'Manager' || user?.role === 'Owner' || user?.role === 'GroupAdmin'
  const signerRestaurant = restaurants.find((r) => r.id === v.restaurantId)
  const [, signerSaved] = useState(0)
  // One name can be set for all restaurants in the group; otherwise it is the restaurant's own.
  const signerForAll = signerRestaurant?.applies?.signatureSetBy === 'group'
  const restaurantSigner = (signerForAll ? signerRestaurant?.applies?.signature
    : signerRestaurant && savedSigners.has(signerRestaurant.id) ? savedSigners.get(signerRestaurant.id) : signerRestaurant?.signatureName) ?? ''
  const defaultSigner = signsOwn ? user?.displayName ?? '' : restaurantSigner
  const signerTyped = useRef(false)
  const [changingSigner, setChangingSigner] = useState<string | null>(null)
  const [signerBusy, setSignerBusy] = useState(false)
  const [check, setCheck] = useState<DuplicateCheckResult | null>(null)
  const [checking, setChecking] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [needsForce, setNeedsForce] = useState(false)
  // Whether the person took USPS's version of the address or kept their own, for the audit log. It only counts
  // while the address is still the one they chose about.
  const [addressChoice, setAddressChoice] = useState<{ choice: 'UsedUsps' | 'KeptOwn'; address: string; typed?: string } | null>(null)
  const addressLine = (x: Pick<CardFormValues, 'streetAddress' | 'city' | 'state' | 'zip'>) => [x.streetAddress, x.city, x.state, x.zip].map((p) => (p ?? '').trim()).join(', ')
  const timer = useRef<number | null>(null)
  const formRef = useRef<HTMLFormElement>(null)
  const canSeeDetails = has('ViewComments')

  useEffect(() => setV(initial), [initial])
  // A new card starts with its signer filled in, and follows the restaurant chosen until someone types a name.
  useEffect(() => { signerTyped.current = false }, [initial])
  useEffect(() => {
    if (editingId || signerTyped.current) return
    setV((s) => (s.authorizedBy === defaultSigner ? s : { ...s, authorizedBy: defaultSigner }))
  }, [editingId, defaultSigner, initial])

  const saveSigner = async () => {
    if (!signerRestaurant || changingSigner === null) return
    setSignerBusy(true)
    setError(null)
    try {
      const saved = await api.put<{ signatureName?: string | null }>(`/restaurants/${signerRestaurant.id}/signature`, { name: changingSigner.trim() })
      // Kept here rather than reloading the restaurants, which would clear a card that is half filled in.
      savedSigners.set(signerRestaurant.id, saved.signatureName ?? '')
      signerSaved((n) => n + 1)
      setChangingSigner(null)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setSignerBusy(false)
    }
  }

  const set = <K extends keyof CardFormValues>(k: K, val: CardFormValues[K]) => {
    setV((s) => ({ ...s, [k]: val }))
    setNeedsForce(false)
  }

  const validity = settings?.couponValidityMonths ?? 3
  const expires = useMemo(() => (v.dateIssued ? addMonths(v.dateIssued, validity) : ''), [v.dateIssued, validity])
  const reasons = settings?.reasonCategories ?? []
  const offers = settings?.couponOffers ?? []
  // The group's own ways a comment comes in. A card being changed keeps the way it came in, even one since taken off the list.
  const listed = settings?.commentSources ?? []
  const sources = initial.source && !listed.some((s) => s.name === initial.source) ? [...listed, { name: initial.source, hint: 'No longer on your list', needsPhone: false }] : listed
  const byPhone = Boolean(sources.find((s) => s.name === v.source)?.needsPhone)
  // Cards entered before "how it came in" was asked may be edited without choosing one.
  const hadSource = Boolean(initial.source)

  const canCheck = v.guestFirstName.trim() && v.guestLastName.trim() && (v.phone?.trim() || v.streetAddress?.trim()) && v.visitDate && v.restaurantId

  const runCheck = useCallback(async (values: CardFormValues) => {
    setChecking(true)
    try {
      const path = editingId ? `/comments/check?excludeId=${editingId}` : '/comments/check'
      const res = await api.post<DuplicateCheckResult>(path, { ...values, reason: values.reason || '-', force: false })
      setCheck(res)
      return res
    } catch {
      setCheck(null)
      return null
    } finally {
      setChecking(false)
    }
  }, [editingId])

  // Debounced live check once the identifying fields are present.
  useEffect(() => {
    if (!canCheck) {
      setCheck(null)
      return
    }
    if (timer.current) window.clearTimeout(timer.current)
    timer.current = window.setTimeout(() => void runCheck(v), 500)
    return () => {
      if (timer.current) window.clearTimeout(timer.current)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [v.guestFirstName, v.guestLastName, v.phone, v.streetAddress, v.zip, v.visitDate, v.reason, v.restaurantId, canCheck])

  // When a card cannot be saved, the reason is shown at the top of the form, so bring the top into view:
  // the top of the page on Enter card, or the top of the form when it is open in a dialog.
  const toTop = () =>
    window.requestAnimationFrame(() => {
      const form = formRef.current
      if (form?.closest('.modal')) form.scrollIntoView({ block: 'start', behavior: 'smooth' })
      else window.scrollTo({ top: 0, behavior: 'smooth' })
    })
  const fail = (message: string) => {
    setError(message)
    toTop()
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)
    if (!v.restaurantId) return fail('Pick a restaurant.')
    if (!v.source && sources.length > 0 && (!editingId || hadSource)) return fail('Choose how the comment came in.')
    if (byPhone && !v.phone?.trim()) return fail(`The comment came in by “${v.source}”, so enter the guest’s phone number.`)
    if (!v.reason) return fail('Pick a reason.')
    if (settings?.requirePhoneOrAddress && !v.phone?.trim() && !v.streetAddress?.trim())
      return fail("Enter the guest's phone number or street address so repeat guests can be recognised.")
    setBusy(true)
    try {
      const chose = addressChoice && addressChoice.address === addressLine(v) ? addressChoice : null
      const email = emailOpen
        ? { guestEmail: v.guestEmail?.trim() || null, emailSubject: v.emailSubject?.trim() || null, emailBody: v.emailBody?.trim() || null }
        : { guestEmail: null, emailSubject: null, emailBody: null }
      const body: CommentRequest = { ...v, ...email, source: v.source || null, force: needsForce, addressChoice: chose?.choice ?? null, addressAsTyped: chose?.typed ?? null, aiRequestKeys: aiKeys }
      const saved = editingId ? await api.put<CommentSummary>(`/comments/${editingId}`, body) : await api.post<CommentSummary>('/comments', body)
      onSaved(saved)
    } catch (err) {
      const dup = err instanceof ApiError ? err.duplicate : null
      if (dup) {
        setCheck(dup)
        setNeedsForce(true)
        setError(null)
        toTop() // the duplicate warning is at the top too
      } else {
        fail((err as Error).message)
      }
    } finally {
      setBusy(false)
    }
  }

  const blocking = check && (check.exactDuplicate || check.likelyDuplicate)
  const phoneInput = (autoFocus: boolean) => (
    <input
      value={v.phone ?? ''}
      onChange={(e) => set('phone', e.target.value)}
      inputMode="tel"
      autoComplete="off"
      placeholder="(815) 555-1234"
      required={byPhone}
      autoFocus={autoFocus}
    />
  )

  return (
    <form onSubmit={submit} ref={formRef}>
      {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
      {check && <DuplicateAlert check={check} showDetails={canSeeDetails} />}

      {!editingId && (
        <AiCardPanel
          restaurantId={v.restaurantId}
          mood={v.mood ?? null}
          onFilled={fillFromAssistant}
          onMood={(face) => setV((s) => ({ ...s, mood: face.level, couponOffer: face.reward ?? s.couponOffer }))}
        />
      )}

      {sources.length > 0 && (
        <fieldset className="panel source-panel">
          <legend>How did this comment come in?</legend>
          <div className="source-choice" role="radiogroup">
            {sources.map((s) => (
              <label key={s.name} className={v.source === s.name ? 'selected' : ''}>
                <input type="radio" name="source" value={s.name} checked={v.source === s.name} onChange={() => set('source', s.name)} />
                <span className="source-label">{s.name}</span>
                {s.hint && <span className="source-hint">{s.hint}</span>}
              </label>
            ))}
          </div>
          {byPhone && (
            <Field label="Guest's phone number" hint="Required for this one so a manager can call back.">
              {phoneInput(!editingId)}
            </Field>
          )}
        </fieldset>
      )}

      <div className="postcard">
        <div className="postcard-left">
          <h2>Coupon card</h2>
          <div className="enjoy">
            Please enjoy
            <select value={v.couponOffer ?? ''} onChange={(e) => set('couponOffer', e.target.value)}>
              <option value="">— choose an offer —</option>
              {offers.map((o) => (
                <option key={o} value={o}>
                  {o}
                </option>
              ))}
              {v.couponOffer && !offers.includes(v.couponOffer) && <option value={v.couponOffer}>{v.couponOffer}</option>}
            </select>
            the next time you visit us.
          </div>
          <div className="form-row">
            <Field label="Date issued">
              <input type="date" value={v.dateIssued ?? ''} onChange={(e) => set('dateIssued', e.target.value)} required />
            </Field>
            <Field label="Good until" hint={`${validity} month${validity === 1 ? '' : 's'} from date of issue`}>
              <input value={expires ? fmtDate(expires) : ''} readOnly tabIndex={-1} />
            </Field>
          </div>
          <Field
            label="Authorized signature (who signed the card)"
            hint={editingId ? undefined : isTeamMember
              ? restaurantSigner ? 'Filled in with the name your manager chose. Change it only if someone else signed this card.' : 'Type the name of the manager who authorized this card.'
              : signsOwn ? 'Filled in with your name. Change it if someone else signed this card.' : undefined}
          >
            <input value={v.authorizedBy ?? ''} maxLength={100} onChange={(e) => { signerTyped.current = true; set('authorizedBy', e.target.value) }} placeholder="Manager name" />
          </Field>
          {!editingId && !isTeamMember && signerRestaurant && (
            <p className="muted small" style={{ margin: '0.35rem 0 0.6rem' }}>
              {restaurantSigner
                ? <>Cards entered with the team login at {signerRestaurant.name} are signed “{restaurantSigner}”. </>
                : <>Cards entered with the team login at {signerRestaurant.name} have no name to sign with yet. </>}
              {signerForAll
                ? <>That name is set for all restaurants in your investment group.</>
                : <button type="button" className="btn btn-sm" onClick={() => setChangingSigner(restaurantSigner)}>{restaurantSigner ? 'Change the team login’s signature' : 'Choose the team login’s signature'}</button>}
            </p>
          )}
          {changingSigner !== null && signerRestaurant && (
            <Modal title={`Signature for the team login at ${signerRestaurant.name}`} onClose={() => setChangingSigner(null)}>
              <div className="grid">
                <Field label="Name that signs the card" hint="Used when the shared team login enters a card, unless another name is typed on that card. Managers, owners and administrators sign with their own name. Leave empty for no name.">
                  <input value={changingSigner} maxLength={60} autoFocus placeholder="For example: Michael Smith"
                    onChange={(e) => setChangingSigner(e.target.value)}
                    onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); void saveSigner() } }} />
                </Field>
                <div className="actions">
                  <button type="button" className="btn" onClick={() => setChangingSigner(null)} disabled={signerBusy}>Cancel</button>
                  <button type="button" className="btn btn-primary" onClick={() => void saveSigner()} disabled={signerBusy}>{signerBusy ? 'Saving…' : 'Save the signature'}</button>
                </div>
              </div>
            </Modal>
          )}
          <div className="postcard-legal">
            Please present this card prior to ordering. One order per card. Cannot be exchanged for gift certificates or cash in whole or part and has no
            cash value. Not valid with other promotion or discounts. Valid only with authorized signature.
          </div>
        </div>
        <div className="postcard-right">
          <h2>Guest</h2>
          <div className="row" style={{ gridTemplateColumns: '1fr 1fr' }}>
            <Field label="First name">
              <input value={v.guestFirstName} onChange={(e) => set('guestFirstName', e.target.value)} required autoComplete="off" />
            </Field>
            <Field label="Last name">
              <input value={v.guestLastName} onChange={(e) => set('guestLastName', e.target.value)} required autoComplete="off" />
            </Field>
          </div>
          <Field label="Street address">
            <AddressSuggestInput
              value={v.streetAddress ?? ''}
              city={v.city ?? ''}
              state={v.state ?? ''}
              zip={v.zip ?? ''}
              restaurantId={v.restaurantId}
              onChange={(street) => set('streetAddress', street)}
              // What the picked address does not say (a state or zip now and then) is left as it was typed.
              onPick={(a) => setV((s) => ({ ...s, streetAddress: a.streetAddress, city: a.city ?? s.city, state: a.state ?? s.state, zip: a.zip ?? s.zip }))}
            />
          </Field>
          <div className="row">
            <Field label="City">
              <input value={v.city ?? ''} onChange={(e) => set('city', e.target.value)} autoComplete="off" />
            </Field>
            <Field label="State">
              <input value={v.state ?? ''} onChange={(e) => set('state', e.target.value)} maxLength={20} autoComplete="off" />
            </Field>
            <Field label="Zip">
              <input value={v.zip ?? ''} onChange={(e) => set('zip', e.target.value)} inputMode="numeric" autoComplete="off" />
            </Field>
          </div>
          <AddressCheckNote
            street={v.streetAddress ?? ''}
            city={v.city ?? ''}
            state={v.state ?? ''}
            zip={v.zip ?? ''}
            onUse={(a) => {
              setAddressChoice({ choice: 'UsedUsps', address: addressLine(a), typed: addressLine(v) })
              setV((s) => ({ ...s, streetAddress: a.streetAddress, city: a.city, state: a.state, zip: a.zip }))
            }}
            onKeep={() => setAddressChoice({ choice: 'KeptOwn', address: addressLine(v) })}
          />
          {!byPhone && (
            <Field label="Guest's phone number" hint={settings?.requirePhoneOrAddress ? 'Phone or street address is required to spot repeat guests.' : undefined}>
              {phoneInput(false)}
            </Field>
          )}
        </div>
      </div>

      <div className="panel" style={{ marginTop: '1rem' }}>
        <h2>What happened</h2>
        <div className="visit-panel">
          <Field label="Restaurant">
            <select value={v.restaurantId || ''} onChange={(e) => set('restaurantId', Number(e.target.value))} required disabled={restaurants.length === 1}>
              <option value="">— choose —</option>
              {restaurants.map((r) => (
                <option key={r.id} value={r.id}>
                  {r.name}
                </option>
              ))}
            </select>
          </Field>
          <Field label="Visit date" hint={v.visitDate ? new Date(v.visitDate + 'T12:00:00').toLocaleDateString(undefined, { weekday: 'long' }) : undefined}>
            <input type="date" value={v.visitDate} max={today()} onChange={(e) => set('visitDate', e.target.value)} required />
          </Field>
          <Field label="Reason for the card">
            <select value={v.reason} onChange={(e) => set('reason', e.target.value)} required>
              <option value="">— choose —</option>
              {reasons.map((r) => (
                <option key={r} value={r}>
                  {r}
                </option>
              ))}
              {v.reason && !reasons.includes(v.reason) && <option value={v.reason}>{v.reason}</option>}
            </select>
          </Field>
          <Field label="Details of the mistake / comment" className="span2">
            <textarea value={v.reasonDetails ?? ''} onChange={(e) => set('reasonDetails', e.target.value)} placeholder="What went wrong, what the guest said…" />
          </Field>
          {!isTeamMember && (
            <Field label="Internal notes" className="span2">
              <textarea value={v.notes ?? ''} onChange={(e) => set('notes', e.target.value)} placeholder="Not shown on the card; for managers and owners." />
            </Field>
          )}
        </div>
        <label className="check" style={{ marginTop: '0.75rem' }}>
          <input type="checkbox" checked={emailOpen} onChange={(e) => setEmailOpen(e.target.checked)} />
          <span>Also email the guest <span className="muted">(optional, as well as the coupon card)</span></span>
        </label>
        {emailOpen && (
          <div className="visit-panel" style={{ marginTop: '0.5rem' }}>
            <Field label="Guest’s email address">
              <input type="email" value={v.guestEmail ?? ''} onChange={(e) => set('guestEmail', e.target.value)} autoComplete="off" maxLength={200} placeholder="name@example.com" />
            </Field>
            <Field label="Subject">
              <input value={v.emailSubject ?? ''} onChange={(e) => set('emailSubject', e.target.value)} maxLength={200} />
            </Field>
            <Field label="Email to the guest" className="span2" hint="Kept with the card. Sending it from this site is coming; until then, copy it into your own email.">
              <textarea rows={7} value={v.emailBody ?? ''} onChange={(e) => set('emailBody', e.target.value)} maxLength={4000} />
            </Field>
          </div>
        )}
        <div className="actions">
          {checking && <span className="muted">Checking for duplicates…</span>}
          {onCancel && (
            <button type="button" className="btn" onClick={onCancel} disabled={busy}>
              Cancel
            </button>
          )}
          {blocking && needsForce ? (
            <button type="submit" className="btn btn-warn" disabled={busy}>
              {busy ? 'Saving…' : 'Submit anyway'}
            </button>
          ) : (
            <button type="submit" className="btn btn-primary" disabled={busy}>
              {busy ? 'Saving…' : submitLabel ?? (editingId ? 'Save changes' : 'Save card')}
            </button>
          )}
        </div>
      </div>
    </form>
  )
}
