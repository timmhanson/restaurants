import { useCallback, useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import DataTable from '../components/DataTable'
import { Alert, Badge, Empty, Spinner, fmtDateTime } from '../components/ui'

interface ContactRequest {
  id: number; at: string; name: string; email: string; company?: string; phone?: string; restaurants?: string; topic?: string; message: string
  status: 'new' | 'handled'; handledAt?: string; handledBy?: string; note?: string; emailed: boolean; emailError?: string
}
interface SignUp { id: number; at: string; email: string; displayName: string; groupName: string; status: 'finished' | 'waiting' | 'left'; completedAt?: string; groupId?: number }
interface Requests { contact: ContactRequest[]; signUps: SignUp[]; waiting: number; signUpSwitchedOn: boolean; signUpOpen: boolean; emailWorks: boolean; salesEmail: string }

const TOPICS: Record<string, string> = { demo: 'A walk-through', pricing: 'Prices', question: 'A question', support: 'Help with an account' }
const HOW_MANY: Record<string, string> = { '1': '1 restaurant', '2-5': '2 to 5 restaurants', '6-20': '6 to 20 restaurants', '21+': 'More than 20 restaurants' }
const changed = () => window.dispatchEvent(new Event('gf:requests'))

/**
 * System Administrator only: what people sent from the public Contact Us page, to answer and mark handled, and who
 * created an account by themselves. Each change saves as it is made.
 */
export default function RequestsPage() {
  const [data, setData] = useState<Requests | null>(null)
  const [show, setShow] = useState<'new' | 'handled' | 'all'>('new')
  const [error, setError] = useState<string | null>(null)
  const [saved, setSaved] = useState<number | 'switch' | null>(null)
  const [busy, setBusy] = useState(false)

  const load = useCallback(() => {
    api.get<Requests>('/system/requests').then(setData).catch((e) => setError((e as Error).message))
  }, [])
  useEffect(load, [load])

  const update = async (r: ContactRequest, handled: boolean, note: string | undefined) => {
    setBusy(true)
    setError(null)
    setSaved(null)
    try {
      const next = await api.put<ContactRequest>(`/system/requests/${r.id}`, { handled, note: note ?? null })
      setData((d) => (d ? { ...d, contact: d.contact.map((c) => (c.id === next.id ? next : c)), waiting: d.waiting + (next.status === 'new' ? 1 : 0) - (r.status === 'new' ? 1 : 0) } : d))
      setSaved(r.id)
      changed()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }
  const switchSignUp = async (on: boolean) => {
    setBusy(true)
    setError(null)
    setSaved(null)
    try {
      const res = await api.put<{ on: boolean; open: boolean }>('/system/requests/sign-up', { on })
      setData((d) => (d ? { ...d, signUpSwitchedOn: res.on, signUpOpen: res.open } : d))
      setSaved('switch')
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  if (!data) return error ? <Alert kind="error">{error}</Alert> : <Spinner />
  const rows = data.contact.filter((c) => show === 'all' || c.status === show)
  return (
    <>
      <h1>Requests</h1>
      <p className="muted">
        What people send from the public Contact Us page, and who has created an account by themselves. Each new request is also emailed to <strong>{data.salesEmail}</strong>.
      </p>
      {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
      {!data.emailWorks && <Alert kind="warn">Email is not set up on this site, so requests are kept here but not emailed, and nobody can create an account by themselves (the code cannot be sent).</Alert>}

      <h2 className="section-head">Contact requests</h2>
      <div className="row-actions" style={{ marginBottom: '0.75rem' }}>
        <div className="toggle" role="group" aria-label="Which requests">
          <button type="button" className={show === 'new' ? 'on' : ''} onClick={() => setShow('new')}>Waiting ({data.waiting})</button>
          <button type="button" className={show === 'handled' ? 'on' : ''} onClick={() => setShow('handled')}>Handled ({data.contact.length - data.waiting})</button>
          <button type="button" className={show === 'all' ? 'on' : ''} onClick={() => setShow('all')}>All ({data.contact.length})</button>
        </div>
      </div>
      {rows.length === 0 && <Empty>{show === 'new' ? 'Nothing is waiting for an answer.' : show === 'handled' ? 'Nothing has been marked handled yet.' : 'Nobody has sent a request yet.'}</Empty>}
      {rows.map((r) => (
        <div className="panel" key={r.id}>
          <div className="row-actions" style={{ justifyContent: 'space-between', alignItems: 'baseline', flexWrap: 'wrap' }}>
            <h2 style={{ margin: 0 }}>
              {r.name} {r.status === 'new' ? <Badge kind="warn">waiting</Badge> : <Badge kind="ok">handled</Badge>}
            </h2>
            <span className="muted small">{fmtDateTime(r.at)}</span>
          </div>
          <p className="muted" style={{ margin: '0.25rem 0 0.6rem' }}>
            <a href={`mailto:${r.email}`} aria-label={`Email ${r.name}`}>{r.email}</a>
            {r.phone ? ` · ${r.phone}` : ''}{r.company ? ` · ${r.company}` : ''}{r.restaurants ? ` · ${HOW_MANY[r.restaurants] ?? r.restaurants}` : ''}{r.topic ? ` · ${TOPICS[r.topic] ?? r.topic}` : ''}
          </p>
          <p style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{r.message}</p>
          {!r.emailed && <p className="muted small">Not emailed to {data.salesEmail}{r.emailError ? `: ${r.emailError}` : '.'}</p>}
          <label className="field" style={{ display: 'block', marginTop: '0.5rem' }}>
            <span className="muted small">Your note (only System Administrators see it; saves when you leave the box)</span>
            <textarea rows={2} defaultValue={r.note ?? ''} maxLength={2000} disabled={busy} aria-label={`Note about the request from ${r.name}`}
              onBlur={(e) => { if (e.target.value.trim() !== (r.note ?? '')) void update(r, r.status === 'handled', e.target.value) }} />
          </label>
          <div className="row-actions" style={{ marginTop: '0.5rem' }}>
            {r.status === 'new'
              ? <button type="button" className="btn btn-sm btn-primary" disabled={busy} onClick={() => void update(r, true, r.note)}>Mark as handled</button>
              : <button type="button" className="btn btn-sm" disabled={busy} onClick={() => void update(r, false, r.note)}>Put back to waiting</button>}
            {r.status === 'handled' && r.handledBy && <span className="muted small">Handled {r.handledAt ? fmtDateTime(r.handledAt) : ''} by {r.handledBy}</span>}
            {saved === r.id && <span className="muted small">Saved.</span>}
          </div>
        </div>
      ))}

      <h2 className="section-head">Accounts people create themselves</h2>
      <div className="panel">
        <p style={{ marginTop: 0 }}>
          Anyone can create an account from the public site once the 6-digit code emailed to them proves their address. They get an investment group of their own, with themselves as its
          administrator, and are taken to Getting Started. What they can do from the start, and their free uses, are set on{' '}
          <Link to="/defaults">New Group Defaults</Link>; one group’s are changed on <Link to="/groups">Investment Groups</Link>, Edit.
        </p>
        <div className="row-actions">
          <div className="toggle" role="group" aria-label="Let people create an account themselves">
            <button type="button" className={data.signUpSwitchedOn ? 'on' : ''} disabled={busy} onClick={() => void switchSignUp(true)}>People can sign up themselves</button>
            <button type="button" className={!data.signUpSwitchedOn ? 'on' : ''} disabled={busy} onClick={() => void switchSignUp(false)}>Only you create accounts</button>
          </div>
          {saved === 'switch' && <span className="muted small">Saved.</span>}
        </div>
        {!data.signUpSwitchedOn && <p className="muted small" style={{ margin: '0.6rem 0 0' }}>The public site sends people who want an account to the Contact Us page instead.</p>}
      </div>
      <DataTable<SignUp>
        title="Sign-ups"
        help="“Finished” created a group. “Waiting” has not entered the code yet. “Left” never did: their password is not kept, but you may want to write to them."
        rows={data.signUps}
        rowKey={(s) => s.id}
        filename="sign-ups.csv"
        defaultSort={{ key: 'at', desc: true }}
        empty="Nobody has started creating an account yet."
        columns={[
          { key: 'at', label: 'Started', value: (s) => s.at, render: (s) => fmtDateTime(s.at) },
          { key: 'name', label: 'Name', value: (s) => s.displayName },
          { key: 'email', label: 'Email', value: (s) => s.email, render: (s) => <a href={`mailto:${s.email}`} aria-label={`Email ${s.displayName}`}>{s.email}</a> },
          { key: 'group', label: 'Company', value: (s) => s.groupName },
          { key: 'status', label: 'Status', value: (s) => s.status, render: (s) => <Badge kind={s.status === 'finished' ? 'ok' : s.status === 'waiting' ? 'warn' : 'neutral'}>{s.status}</Badge> },
          { key: 'done', label: 'Finished', value: (s) => s.completedAt ?? '', render: (s) => (s.completedAt ? fmtDateTime(s.completedAt) : '') },
        ]}
      />
    </>
  )
}
