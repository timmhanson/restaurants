import { useEffect, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { CommentSource } from '../api/types'
import SourcesEditor from '../components/SourcesEditor'
import { Alert, Field, Spinner, fmtDateTime } from '../components/ui'

interface Defaults {
  assistantFreeUses: number
  mailFreeCards: number
  mail: 'on' | 'off'
  mailMode: 'live' | 'test'
  assistant: 'each' | 'on' | 'off'
  couponOffers: string[]
  reasonCategories: string[]
  commentSources: CommentSource[]
  couponValidityMonths: number
  followUpDays: number
  updatedAt?: string | null
  updatedBy?: string | null
}
interface DefaultsAnswer { defaults: Defaults; mailedCardCents: number; payMethodRequired: boolean }

const money = (cents: number) => `$${(cents / 100).toFixed(2)}`

function Words({ label, hint, items, onChange, placeholder }: { label: string; hint: string; items: string[]; onChange: (v: string[]) => void; placeholder: string }) {
  const [draft, setDraft] = useState('')
  const add = () => {
    const t = draft.trim()
    if (!t || items.some((i) => i.toLowerCase() === t.toLowerCase())) return
    onChange([...items, t])
    setDraft('')
  }
  return (
    <Field label={label} hint={hint}>
      <div className="chip-list">
        {items.map((i) => (
          <span key={i} className="chip">
            {i}
            <button type="button" aria-label={`Remove ${i}`} onClick={() => onChange(items.filter((x) => x !== i))}>×</button>
          </span>
        ))}
        {items.length === 0 && <span className="muted">none yet</span>}
      </div>
      <div className="chip-add">
        <input value={draft} placeholder={placeholder} maxLength={80} onChange={(e) => setDraft(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); add() } }} />
        <button type="button" className="btn btn-sm" onClick={add}>Add</button>
      </div>
    </Field>
  )
}

/**
 * System Administrator only: what an investment group starts with. It applies to every group created from now on,
 * whether it signs up by itself or the System Administrator creates it; groups that already exist are not changed.
 * Each change saves as it is made.
 */
export default function DefaultsPage() {
  const [data, setData] = useState<DefaultsAnswer | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [status, setStatus] = useState<'idle' | 'saving' | 'saved' | 'failed'>('idle')
  const latest = useRef(0)

  useEffect(() => {
    api.get<DefaultsAnswer>('/system/new-groups').then(setData).catch((e) => setError((e as Error).message))
  }, [])

  const change = (part: Partial<Defaults>) => {
    if (!data) return
    const next = { ...data.defaults, ...part }
    setData({ ...data, defaults: next })
    setStatus('saving')
    setError(null)
    const mine = ++latest.current
    api.put<DefaultsAnswer>('/system/new-groups', next)
      .then((saved) => { if (mine === latest.current) { setData(saved); setStatus('saved') } })
      .catch((e) => { if (mine === latest.current) { setError((e as Error).message); setStatus('failed') } })
  }
  const number = (v: string, most: number) => Math.max(0, Math.min(most, Math.round(Number(v) || 0)))

  if (!data) return error ? <Alert kind="error">{error}</Alert> : <Spinner />
  const d = data.defaults
  return (
    <>
      <h1>New Group Defaults</h1>
      <p className="muted">
        What an investment group starts with. It applies to every group created from now on, whether it <Link to="/requests">signs up by itself</Link> or you create it on{' '}
        <Link to="/groups">Investment Groups</Link>. Groups that already exist are not changed: Edit a group to change what it may do, or its free uses.
      </p>
      {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
      <p className="muted small" role="status" style={{ marginTop: 0 }}>
        Changes are saved as you make them.{' '}
        {status === 'saving' ? 'Saving…' : status === 'saved' ? <strong>Saved.</strong>
          : status === 'failed' ? <strong style={{ color: 'var(--danger)' }}>The last change was not saved; see the message above and change it again.</strong>
            : d.updatedAt ? `Last saved ${fmtDateTime(d.updatedAt)} by ${d.updatedBy}.` : 'These are the starting values; nothing has been changed yet.'}
      </p>

      <h2 className="section-head">Free to try</h2>
      <div className="grid grid-2">
        <div className="panel">
          <h2>Cards mailed for them</h2>
          <Field label="Free mailed cards" hint="How many cards a new group can have printed and mailed before it is charged. 0 gives none.">
            <input type="number" min={0} max={100} value={d.mailFreeCards} onChange={(e) => change({ mailFreeCards: number(e.target.value, 100) })} />
          </Field>
          <p className="muted small" style={{ margin: '0.6rem 0 0' }}>
            A free card is still printed and posted, and the mailing service still charges the site for it. At today’s price for a group ({money(data.mailedCardCents)} a card),{' '}
            {d.mailFreeCards} free card{d.mailFreeCards === 1 ? '' : 's'} are worth {money(d.mailFreeCards * data.mailedCardCents)} to each new group. On the group’s bill each one shows at its price,
            with a credit of the same amount.{' '}
            {data.payMethodRequired
              ? 'After its free cards, a group must save a payment method before more are mailed.'
              : 'A payment method is not required on this site (Billing), so a group can keep mailing after its free cards and is billed for them.'}
          </p>
        </div>
        <div className="panel">
          <h2>The assistant</h2>
          <Field label="Free presses of Process" hint="How many times a new group can use the assistant before it is charged. 0 gives none.">
            <input type="number" min={0} max={1000} value={d.assistantFreeUses} onChange={(e) => change({ assistantFreeUses: number(e.target.value, 1000) })} />
          </Field>
          <p className="muted small" style={{ margin: '0.6rem 0 0' }}>
            A press that fails is never counted. {data.payMethodRequired
              ? 'After its free presses, a group must save a payment method before the assistant can be used again; each press then goes on its monthly bill.'
              : 'After its free presses, each press goes on the group’s monthly bill.'}{' '}
            The site pays its own provider for every press, free or not.
          </p>
        </div>
      </div>

      <h2 className="section-head">What a new group can do from the start</h2>
      <div className="grid grid-2">
        <div className="panel">
          <h2>Having cards mailed</h2>
          <div className="toggle" role="group" aria-label="Having cards mailed for a new group">
            <button type="button" className={d.mail === 'on' ? 'on' : ''} onClick={() => change({ mail: 'on' })}>On</button>
            <button type="button" className={d.mail === 'off' ? 'on' : ''} onClick={() => change({ mail: 'off' })}>Off until you switch it on</button>
          </div>
          <div style={{ marginTop: '0.75rem' }}>
            <div className="toggle" role="group" aria-label="Real or test mailing for a new group">
              <button type="button" className={d.mailMode === 'live' ? 'on' : ''} disabled={d.mail === 'off'} onClick={() => change({ mailMode: 'live' })}>Real mail</button>
              <button type="button" className={d.mailMode === 'test' ? 'on' : ''} disabled={d.mail === 'off'} onClick={() => change({ mailMode: 'test' })}>Test mode</button>
            </div>
          </div>
          <p className="muted small" style={{ margin: '0.6rem 0 0' }}>
            {d.mail === 'off' ? 'A new group prints its own cards until you switch mailing on for it. Its free cards wait until then.'
              : d.mailMode === 'live' ? 'A new group’s cards really go in the mail from its first day. The group can switch itself to test mode.'
                : 'A new group’s cards are proofs only (nothing printed, posted or charged, and no free card used) until it switches itself to real mail.'}
          </p>
        </div>
        <div className="panel">
          <h2>The assistant</h2>
          <div className="toggle" role="group" aria-label="The assistant for a new group">
            <button type="button" className={d.assistant === 'each' ? 'on' : ''} onClick={() => change({ assistant: 'each' })}>The group decides</button>
            <button type="button" className={d.assistant === 'on' ? 'on' : ''} onClick={() => change({ assistant: 'on' })}>On</button>
            <button type="button" className={d.assistant === 'off' ? 'on' : ''} onClick={() => change({ assistant: 'off' })}>Off</button>
          </div>
          <p className="muted small" style={{ margin: '0.6rem 0 0' }}>
            {d.assistant === 'each' ? 'Off to begin with, and the group’s own administrators switch it on (Getting Started offers it, and it is on their Billing page).'
              : d.assistant === 'on' ? 'On for a new group from the start. The group cannot switch it off; you can, on Investment Groups.'
                : 'Off for a new group, and the group cannot switch it on. Its free presses wait until you do.'}
          </p>
        </div>
      </div>

      <h2 className="section-head">A new group’s starting settings</h2>
      <p className="muted">The group’s administrators see these in Getting Started and can change every one of them for themselves afterwards.</p>
      <div className="grid grid-2">
        <div className="panel">
          <h2>The card</h2>
          <Words label="Coupon offers" hint='Choices for the "Please enjoy ___" line, from the smallest to the largest.' items={d.couponOffers} onChange={(couponOffers) => change({ couponOffers })} placeholder="A free dessert" />
          <br />
          <Field label="Coupon good for (months)">
            <input type="number" min={1} max={24} value={d.couponValidityMonths} onChange={(e) => change({ couponValidityMonths: Math.max(1, number(e.target.value, 24)) })} />
          </Field>
          <br />
          <Field label="Follow up with the guest after (days)" hint="0 turns the reminders off.">
            <input type="number" min={0} max={90} value={d.followUpDays} onChange={(e) => change({ followUpDays: number(e.target.value, 90) })} />
          </Field>
        </div>
        <div className="panel">
          <h2>Reasons, and how comments come in</h2>
          <Words label="Reason categories" hint="Why a guest gets a card. At least one." items={d.reasonCategories} onChange={(reasonCategories) => change({ reasonCategories })} placeholder="Order mistake" />
          <br />
          <Field label="How comments come in" hint="The choices for “How did this comment come in?” on Enter Card.">
            <SourcesEditor items={d.commentSources} onChange={(commentSources) => change({ commentSources })} />
          </Field>
        </div>
      </div>
    </>
  )
}
