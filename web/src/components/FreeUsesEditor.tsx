import { useEffect, useState } from 'react'
import { api } from '../api/client'
import { Alert, Confirm, Field, Spinner, fmtDateTime } from './ui'

interface FreeUseLine { id: number; at: string; kind: 'assistant' | 'mail'; amount: number; why: string; reason: string; about?: string | null; by: string }
interface GroupFreeUses { groupId: number; assistantLeft: number; mailLeft: number; mailedCardCents: number; lines: FreeUseLine[] }

const WHAT = { assistant: 'the assistant', mail: 'mailed cards' } as const
const WHY: Record<string, string> = { trial: 'Trial', given: 'Given', takenback: 'Taken back', used: 'Used', returned: 'Returned' }
const many = (n: number, kind: 'assistant' | 'mail') => (kind === 'mail' ? `${n} free mailed card${n === 1 ? '' : 's'}` : `${n} free use${n === 1 ? '' : 's'} of the assistant`)

/**
 * In the System Administrator's Edit group dialog: how many free uses the group has left, a way to give more or take
 * some back with a reason, and every line of the account. Nothing here is changed or removed: a mistake is put right
 * with another line. Recording asks first, naming the group and the number.
 */
export default function FreeUsesEditor({ groupId, groupName }: { groupId: number; groupName: string }) {
  const [data, setData] = useState<GroupFreeUses | null>(null)
  const [kind, setKind] = useState<'assistant' | 'mail'>('assistant')
  const [change, setChange] = useState('')
  const [reason, setReason] = useState('')
  const [asking, setAsking] = useState<{ key: string; n: number } | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [note, setNote] = useState<string | null>(null)
  const [all, setAll] = useState(false)

  useEffect(() => {
    api.get<GroupFreeUses>(`/system/groups/${groupId}/free-uses`).then(setData).catch((e) => setError((e as Error).message))
  }, [groupId])

  const n = Math.trunc(Number(change))
  const left = data ? (kind === 'mail' ? data.mailLeft : data.assistantLeft) : 0
  const problem = !change.trim() ? null : !Number.isFinite(n) || n === 0 ? 'Enter a number: 5 gives five more, -2 takes two back.' : left + n < 0 ? `Only ${left} left to take back.` : null
  const ready = Boolean(change.trim()) && !problem && reason.trim().length >= 5

  const record = async () => {
    if (!asking) return
    setBusy(true)
    setError(null)
    setNote(null)
    try {
      setData(await api.post<GroupFreeUses>(`/system/groups/${groupId}/free-uses`, { kind, change: asking.n, reason: reason.trim(), key: asking.key }))
      setNote(asking.n > 0 ? `Recorded: ${many(asking.n, kind)} given.` : `Recorded: ${many(-asking.n, kind)} taken back.`)
      setChange('')
      setReason('')
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
      setAsking(null)
    }
  }

  if (!data) return error ? <Alert kind="error">{error}</Alert> : <Spinner />
  const lines = all ? data.lines : data.lines.slice(0, 6)
  return (
    <div>
      <p className="muted">
        What this group can still use without being charged: a trial when it was created, plus anything you have given. Give more as a goodwill credit, or take some back; each change needs a
        reason and is kept, with your name, here and in the audit log. The group sees how many it has left, never the reasons.
      </p>
      {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
      <div className="grid grid-2" style={{ marginBottom: '0.75rem' }}>
        <div className="stat"><div className="stat-value">{data.assistantLeft}</div><div className="stat-label">free presses of the assistant left</div></div>
        <div className="stat">
          <div className="stat-value">{data.mailLeft}</div>
          <div className="stat-label">free mailed cards left{data.mailLeft > 0 ? ` (worth $${((data.mailLeft * data.mailedCardCents) / 100).toFixed(2)})` : ''}</div>
        </div>
      </div>
      <div className="form-row" style={{ alignItems: 'end' }}>
        <Field label="Free uses of">
          <select value={kind} onChange={(e) => setKind(e.target.value as 'assistant' | 'mail')} disabled={busy}>
            <option value="assistant">The assistant</option>
            <option value="mail">Mailed cards</option>
          </select>
        </Field>
        <Field label="Give or take back" hint="5 gives five more; -2 takes two back.">
          <input type="number" value={change} onChange={(e) => setChange(e.target.value)} disabled={busy} placeholder="5" aria-label="How many to give, or with a minus to take back" />
        </Field>
      </div>
      <Field label="Reason" hint="In a few words. Kept with the change; only System Administrators see it.">
        <input value={reason} maxLength={300} onChange={(e) => setReason(e.target.value)} disabled={busy} placeholder="e.g. A card went to the wrong address through our mistake" />
      </Field>
      <div className="row-actions" style={{ marginTop: '0.5rem' }}>
        <button type="button" className="btn btn-sm btn-primary" disabled={busy || !ready} onClick={() => setAsking({ key: crypto.randomUUID(), n })}>
          {n < 0 ? 'Take back…' : 'Give…'}
        </button>
        {problem && <span className="small" style={{ color: 'var(--danger)' }}>{problem}</span>}
        {!problem && change.trim() && reason.trim().length < 5 && <span className="muted small">Say why first.</span>}
        {note && <span className="muted small">{note}</span>}
      </div>

      <h3 style={{ margin: '1rem 0 0.4rem' }}>The account</h3>
      {data.lines.length === 0 ? <p className="muted">Nothing yet: this group was created before free uses, and has been given none.</p> : (
        <table className="compact">
          <tbody>
            {lines.map((l) => (
              <tr key={l.id}>
                <td className="muted small" style={{ whiteSpace: 'nowrap', paddingRight: '0.75rem' }}>{fmtDateTime(l.at)}</td>
                <td style={{ whiteSpace: 'nowrap', paddingRight: '0.75rem' }}><strong>{l.amount > 0 ? `+${l.amount}` : l.amount}</strong> {WHAT[l.kind]}</td>
                <td>{WHY[l.why] ?? l.why}: {l.reason}{l.about ? ` (${l.about})` : ''} <span className="muted small">by {l.by}</span></td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {data.lines.length > 6 && <button type="button" className="btn-link small" onClick={() => setAll((a) => !a)}>{all ? 'Show the latest only' : `Show all ${data.lines.length} lines`}</button>}
      {asking && (
        <Confirm
          title={asking.n > 0 ? 'Give free uses?' : 'Take back free uses?'}
          message={asking.n > 0
            ? `Give ${groupName} ${many(asking.n, kind)}? It will then have ${left + asking.n}.${kind === 'mail' ? ` Each free card is still printed and posted at the site’s cost.` : ''} Reason: ${reason.trim()}`
            : `Take back ${many(-asking.n, kind)} from ${groupName}? It will then have ${left + asking.n}. Reason: ${reason.trim()}`}
          confirmLabel={asking.n > 0 ? `Give ${asking.n}` : `Take back ${-asking.n}`}
          busy={busy}
          onConfirm={() => void record()}
          onCancel={() => setAsking(null)}
        />
      )}
    </div>
  )
}
