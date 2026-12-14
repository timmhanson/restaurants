import { useEffect, useState } from 'react'
import { api } from '../api/client'
import { Alert, Badge, Confirm, Field, Modal, fmtDateTime } from './ui'

interface GroupArchive {
  id: number; at: string; by: string; comments: boolean; billing: boolean; reason: string; commentCount: number; invoiceCount: number; setAsideCents: number
  freeMailCards: number; freeAssistantUses: number; creditCents: number; freeCardCreditCents: number; recalledAt?: string | null; recalledBy?: string | null
}
interface ArchivePlan {
  groupId: number; group: string; comments: number; bills: number; owedCents: number; notBilledCents: number; paymentOnItsWay: boolean
  freeMailCards: number; freeAssistantUses: number; creditCents: number; centsPerCard: number; maxCreditCents: number; archives: GroupArchive[]; message?: string | null
}

const WORD = 'ARCHIVE'
const money = (cents: number) => `$${(cents / 100).toFixed(2)}`
const plural = (n: number, one: string, many = `${one}s`) => `${n.toLocaleString()} ${n === 1 ? one : many}`
/** A whole number from 0 up, or null when what was typed is not one. Empty is 0. */
const whole = (s: string) => (!s.trim() ? 0 : /^\d+$/.test(s.trim()) ? Number(s.trim()) : null)
/** Dollars typed as 25 or 25.50, in cents; null when it is not an amount. Empty is 0. */
const cents = (s: string) => (!s.trim() ? 0 : /^\$?\d+(\.\d{1,2})?$/.test(s.trim()) ? Math.round(Number(s.trim().replace('$', '')) * 100) : null)

/** What an archive set aside and what was given with it, in one line. */
function said(a: GroupArchive) {
  const what = [
    a.comments ? plural(a.commentCount, 'comment') : null,
    a.billing ? `billing (${plural(a.invoiceCount, 'bill')}, ${money(a.setAsideCents)} set aside)` : null
  ].filter(Boolean).join(' and ')
  const given = [
    a.freeMailCards > 0 ? plural(a.freeMailCards, 'free mailed card') : null,
    a.freeAssistantUses > 0 ? `${plural(a.freeAssistantUses, 'free use')} of the assistant` : null,
    a.creditCents > 0 ? `a ${money(a.creditCents)} credit` : null
  ].filter(Boolean).join(', ')
  return { what, given }
}

/**
 * The System Administrator's way to let a group start clean once it has tried the site out: its comments, its
 * billing, or both are set aside (never deleted), with free mailed cards, free uses of the assistant and a credit
 * given in the same step if wanted. Going ahead needs the word ARCHIVE typed. Every archive is listed below and can
 * be recalled.
 */
export default function ArchiveGroupModal({ groupId, groupName, onClose, onChanged }: { groupId: number; groupName: string; onClose: () => void; onChanged: () => void }) {
  const [plan, setPlan] = useState<ArchivePlan | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [note, setNote] = useState<string | null>(null)
  const [comments, setComments] = useState(false)
  const [billing, setBilling] = useState(false)
  const [cards, setCards] = useState('')
  const [uses, setUses] = useState('')
  const [credit, setCredit] = useState('')
  const [reason, setReason] = useState('')
  const [word, setWord] = useState('')
  const [key, setKey] = useState(() => crypto.randomUUID())
  const [busy, setBusy] = useState(false)
  const [recalling, setRecalling] = useState<GroupArchive | null>(null)

  useEffect(() => {
    api.get<ArchivePlan>(`/system/groups/${groupId}/archive`).then(setPlan).catch((e) => setError((e as Error).message))
  }, [groupId])

  const [nCards, nUses, nCredit] = [whole(cards), whole(uses), cents(credit)]
  const problem = nCards === null || nUses === null ? 'Free mailed cards and free uses are whole numbers, 0 or more.'
    : nCards > 10000 || nUses > 10000 ? 'Up to 10,000 of each.'
    : nCredit === null ? 'Enter the credit in dollars, like 25 or 25.50.'
    : plan && nCredit > plan.maxCreditCents ? `The credit can be up to ${money(plan.maxCreditCents)}.`
    : null
  const chosen = comments || billing
  const ready = chosen && !problem && reason.trim().length >= 5 && word.trim() === WORD

  const archive = async () => {
    if (!ready || !plan) return
    setBusy(true)
    setError(null)
    setNote(null)
    try {
      const after = await api.post<ArchivePlan>(`/system/groups/${groupId}/archive`, {
        comments, billing, confirm: word.trim(), reason: reason.trim(), freeMailCards: nCards ?? 0, freeAssistantUses: nUses ?? 0, creditCents: nCredit ?? 0, key
      })
      setPlan(after)
      setNote(after.message ?? 'Archived.')
      setComments(false); setBilling(false); setCards(''); setUses(''); setCredit(''); setReason(''); setWord('')
      setKey(crypto.randomUUID())
      onChanged()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  const recall = async () => {
    if (!recalling) return
    setBusy(true)
    setError(null)
    setNote(null)
    try {
      const after = await api.post<ArchivePlan>(`/system/groups/${groupId}/archive/${recalling.id}/recall`, {})
      setPlan(after)
      setNote(after.message ?? 'Recalled.')
      onChanged()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
      setRecalling(null)
    }
  }

  const summary = !plan || !chosen ? null : [
    `This sets aside ${groupName}’s `
      + [comments ? plural(plan.comments, 'comment') : null, billing ? `billing (${plural(plan.bills, 'bill')}, ${money(plan.owedCents + plan.notBilledCents)} owed or not billed yet)` : null].filter(Boolean).join(' and ') + '.',
    (nCards ?? 0) + (nUses ?? 0) + (nCredit ?? 0) > 0
      ? 'It gives the group ' + [
        nCards ? plural(nCards, 'free mailed card') : null,
        nUses ? `${plural(nUses, 'free use')} of the assistant` : null,
        nCredit ? `a credit of ${money(nCredit)}` : null
      ].filter(Boolean).join(', ') + '.'
      : 'Nothing is given with it.'
  ].join(' ')

  return (
    <Modal title={`Archive ${groupName}`} onClose={onClose} wide>
      {!plan ? (error ? <Alert kind="error">{error}</Alert> : <p className="muted">Loading…</p>) : (
        <div className="grid">
          <p className="muted" style={{ margin: 0 }}>
            For a group that has finished trying the site out and should start clean. Its comments, its billing, or both are set aside: the group no longer sees
            them, nothing is deleted, and you can recall an archive below at any time. It is recorded in the audit log with your name.
          </p>
          {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
          {note && <Alert kind="success" onClose={() => setNote(null)}>{note}</Alert>}

          <div className="check-list">
            <label className="check">
              <input type="checkbox" checked={comments} disabled={busy || plan.comments === 0} onChange={(e) => setComments(e.target.checked)} aria-label="Archive its comments" />
              <span>
                <strong>Its comments</strong> ({plural(plan.comments, 'card')} now)
                <span className="muted small" style={{ display: 'block' }}>
                  They leave Comments, Follow Up, the Print Center and the group’s reports. A card already in a guest’s hand still scans as genuine. What the
                  cards cost stays on the bill unless you archive the billing too.
                </span>
              </span>
            </label>
            <label className="check">
              <input type="checkbox" checked={billing} disabled={busy || plan.paymentOnItsWay} onChange={(e) => setBilling(e.target.checked)} aria-label="Archive its billing" />
              <span>
                <strong>Its billing</strong> ({plural(plan.bills, 'bill')}, {money(plan.owedCents)} owed, {money(plan.notBilledCents)} not billed yet)
                <span className="muted small" style={{ display: 'block' }}>
                  Its bills and everything charged up to now are set aside: none of it is billed, sent or collected, and the group’s Billing page and monthly
                  limits start from zero. Its payment method and unused credit stay.
                  {plan.paymentOnItsWay && ' A bank payment for one of its bills is still on its way, so the billing can be archived once that has arrived.'}
                </span>
              </span>
            </label>
          </div>

          <h3 style={{ margin: '0.25rem 0 0' }}>Give at the same time</h3>
          <p className="muted small" style={{ margin: 0 }}>Leave any of these empty to give none. Each is recorded in its own account with the reason below.</p>
          <div className="form-row">
            <Field label="Free mailed cards" hint={`Has ${plan.freeMailCards} left${plan.centsPerCard > 0 ? `; each is worth ${money(plan.centsPerCard)}` : ''}.`}>
              <input inputMode="numeric" value={cards} onChange={(e) => setCards(e.target.value)} disabled={busy} placeholder="0" aria-label="Free mailed cards to give" />
            </Field>
            <Field label="Free uses of the assistant" hint={`Has ${plan.freeAssistantUses} left.`}>
              <input inputMode="numeric" value={uses} onChange={(e) => setUses(e.target.value)} disabled={busy} placeholder="0" aria-label="Free uses of the assistant to give" />
            </Field>
            <Field label="Credit, in dollars" hint={`Has ${money(plan.creditCents)} of credit now.`}>
              <input inputMode="decimal" value={credit} onChange={(e) => setCredit(e.target.value)} disabled={busy} placeholder="0.00" aria-label="Credit to give, in dollars" />
            </Field>
          </div>
          {problem && <span className="small" style={{ color: 'var(--danger)' }}>{problem}</span>}

          <Field label="Reason" hint="In a few words. Kept with the archive and with anything given; only System Administrators see it.">
            <input value={reason} maxLength={300} onChange={(e) => setReason(e.target.value)} disabled={busy} placeholder="e.g. Trial finished; starting for real on the 1st" />
          </Field>

          {summary && <Alert kind="warn">{summary}</Alert>}
          <Field label={`Type ${WORD} to go ahead`} hint="In capitals. This is the confirmation.">
            <input value={word} onChange={(e) => setWord(e.target.value)} disabled={busy} autoComplete="off" autoCapitalize="characters" spellCheck={false} placeholder={WORD} aria-label={`Type ${WORD} to confirm`} />
          </Field>
          <div className="actions">
            <button type="button" className="btn" onClick={onClose} disabled={busy}>Close</button>
            <button type="button" className="btn btn-danger" disabled={busy || !ready} onClick={() => void archive()}>{busy ? 'Archiving…' : 'Archive'}</button>
          </div>
          {!ready && (
            <span className="muted small">
              {!chosen ? 'Choose the comments, the billing, or both.' : problem ? '' : reason.trim().length < 5 ? 'Say why first.' : `Type ${WORD} to go ahead.`}
            </span>
          )}

          <h3 style={{ margin: '0.5rem 0 0' }}>Archives of this group</h3>
          {plan.archives.length === 0 ? <p className="muted" style={{ margin: 0 }}>None yet.</p> : (
            <div className="grid" style={{ gap: '0.5rem' }}>
              {plan.archives.map((a) => {
                const { what, given } = said(a)
                return (
                  <div key={a.id} className="stat">
                    <div style={{ display: 'flex', gap: '0.5rem', flexWrap: 'wrap', alignItems: 'center' }}>
                      <strong>{fmtDateTime(a.at)}</strong>
                      {a.recalledAt ? <Badge kind="neutral">Recalled</Badge> : <Badge kind="warn">Set aside</Badge>}
                      <span className="muted small">by {a.by}</span>
                    </div>
                    <div>{what || 'Nothing'}</div>
                    {given && <div className="small">Given with it: {given}</div>}
                    {a.freeCardCreditCents > 0 && <div className="muted small">{money(a.freeCardCreditCents)} of credit for free cards went aside with the cards it paid for.</div>}
                    <div className="muted small">Reason: {a.reason}</div>
                    {a.recalledAt
                      ? <div className="muted small">Recalled {fmtDateTime(a.recalledAt)}{a.recalledBy ? ` by ${a.recalledBy}` : ''}.</div>
                      : (
                        <div className="row-actions" style={{ marginTop: '0.4rem' }}>
                          <button type="button" className="btn btn-sm" disabled={busy} onClick={() => setRecalling(a)} aria-label={`Recall the archive of ${fmtDateTime(a.at)}`}>Recall…</button>
                        </div>
                      )}
                  </div>
                )
              })}
            </div>
          )}
        </div>
      )}
      {recalling && (
        <Confirm
          title="Recall this archive?"
          message={`Put back what was set aside for ${groupName} on ${fmtDateTime(recalling.at)}: ${said(recalling).what}. The group sees it again${recalling.billing ? ', and what was charged before the archive is owed again' : ''}.${said(recalling).given ? ` What was given with it (${said(recalling).given}) stays.` : ''}`}
          confirmLabel="Recall"
          busy={busy}
          onConfirm={() => void recall()}
          onCancel={() => setRecalling(null)}
        />
      )}
    </Modal>
  )
}
