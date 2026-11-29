import { useEffect, useState } from 'react'
import type { CommentSource } from '../api/types'

const MAX = 12

/**
 * The investment group's own list of ways a guest comment comes in ("Phone call", "Online survey"), for "How did this
 * comment come in?" on Enter Card. The group's administrators decide it for all their restaurants. A change is handed
 * on when a box is left, a tick is changed or a row is added or removed, so the screen using it can save as it goes.
 */
export default function SourcesEditor({ items, onChange, disabled = false }: { items: CommentSource[]; onChange: (v: CommentSource[]) => void; disabled?: boolean }) {
  const [rows, setRows] = useState<CommentSource[]>(items)
  const [draft, setDraft] = useState('')
  const [problem, setProblem] = useState<string | null>(null)
  // What was saved comes back tidied (trimmed, repeats dropped): show that.
  useEffect(() => setRows(items), [items])

  const same = (a: string, b: string) => a.trim().toLowerCase() === b.trim().toLowerCase()
  const push = (next: CommentSource[]) => {
    setRows(next)
    onChange(next.map((r) => ({ name: r.name.trim(), hint: r.hint?.trim() || null, needsPhone: r.needsPhone })).filter((r) => r.name))
  }
  const edit = (i: number, change: Partial<CommentSource>) => setRows((rs) => rs.map((r, n) => (n === i ? { ...r, ...change } : r)))
  const leave = (i: number) => {
    const r = rows[i]
    setProblem(null)
    if (!r.name.trim()) return setProblem('A way needs a name. Remove the row if you do not want it.')
    if (rows.some((x, n) => n !== i && same(x.name, r.name))) return setProblem(`“${r.name.trim()}” is on the list twice.`)
    const before = items[i]
    if (before && before.name === r.name.trim() && (before.hint ?? '') === (r.hint ?? '').trim()) return
    push(rows)
  }
  const add = () => {
    const name = draft.trim()
    setProblem(null)
    if (!name) return
    if (rows.some((r) => same(r.name, name))) return setProblem(`“${name}” is already on the list.`)
    push([...rows, { name, hint: null, needsPhone: /phone|call/i.test(name) }])
    setDraft('')
  }

  return (
    <div className="sources-editor">
      {rows.length === 0 && <p className="muted" style={{ margin: '0 0 0.5rem' }}>None: people entering a card are not asked how the comment came in.</p>}
      {rows.map((r, i) => (
        <div className="sources-row" key={i}>
          <input value={r.name} maxLength={60} disabled={disabled} aria-label={`Name of way ${i + 1}`} placeholder="Phone call"
            onChange={(e) => edit(i, { name: e.target.value })} onBlur={() => leave(i)} />
          <input value={r.hint ?? ''} maxLength={80} disabled={disabled} aria-label={`A few words about ${r.name || `way ${i + 1}`}`} placeholder="A few words shown under it (optional)"
            onChange={(e) => edit(i, { hint: e.target.value })} onBlur={() => leave(i)} />
          <label className="check" title="The guest's phone number must be entered with it, so a manager can call back">
            <input type="checkbox" checked={r.needsPhone} disabled={disabled} aria-label={`${r.name || `Way ${i + 1}`} needs the guest's phone number`}
              onChange={(e) => push(rows.map((x, n) => (n === i ? { ...x, needsPhone: e.target.checked } : x)))} />
            <span>Needs phone number</span>
          </label>
          <button type="button" className="btn btn-sm" disabled={disabled} aria-label={`Remove ${r.name || `way ${i + 1}`}`} onClick={() => push(rows.filter((_, n) => n !== i))}>Remove</button>
        </div>
      ))}
      {rows.length < MAX && (
        <div className="chip-add">
          <input value={draft} maxLength={60} disabled={disabled} placeholder="Add a way, such as Online survey" aria-label="A new way a comment comes in"
            onChange={(e) => setDraft(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); add() } }} />
          <button type="button" className="btn btn-sm" disabled={disabled} onClick={add}>Add</button>
        </div>
      )}
      {problem && <p className="small" style={{ color: 'var(--danger)', margin: '0.4rem 0 0' }}>{problem}</p>}
    </div>
  )
}
