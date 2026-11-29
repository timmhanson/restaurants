import { useCallback, useEffect, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { api, downloadBlob } from '../api/client'
import DataTable, { type Column } from '../components/DataTable'
import { Alert, Badge, Confirm, Empty, Field, Spinner, fmtDateTime } from '../components/ui'

interface Location {
  number: string; name: string; street: string; city: string; state: string; postalCode: string
  latitude?: number | null; longitude?: number | null; openDate: string; temporarilyClosed: boolean; url: string
  check?: string | null; checkSays?: string | null; checkedAddress?: string | null
}
interface Progress { runId: number; phase: 'starting' | 'searching' | 'checking'; searches: number; found: number; checked: number; toCheck: number; startedAt: string; stopping: boolean }
interface Run {
  id: number; startedAt: string; finishedAt?: string | null; startedBy: string; status: 'running' | 'done' | 'failed' | 'stopped' | 'interrupted'
  count: number; searches: number; verify: boolean; verified: number; verifiedWith?: string | null; note?: string | null; error?: string | null
}
interface Scrapes { running?: Progress | null; latest?: Run | null; rows: Location[]; earlier: Run[]; canVerify: boolean; verifyWith?: string | null }

const CHECKS: Record<string, { label: string; kind: 'ok' | 'warn' | 'danger' | 'neutral' }> = {
  Verified: { label: 'Verified', kind: 'ok' },
  Corrected: { label: 'Corrected', kind: 'warn' },
  NeedsUnit: { label: 'Needs a unit number', kind: 'warn' },
  UnitNotConfirmed: { label: 'Unit not confirmed', kind: 'warn' },
  NotFound: { label: 'Not found', kind: 'danger' },
  Incomplete: { label: 'Incomplete', kind: 'danger' },
  Unavailable: { label: 'Not checked', kind: 'neutral' },
}
const checkLabel = (c?: string | null) => (c ? CHECKS[c]?.label ?? c : '')
/** culvers.com writes the day a restaurant opened as 6/3/1997: turned round so the column sorts by date. */
const sortableDate = (d: string) => { const m = /^(\d{1,2})\/(\d{1,2})\/(\d{4})/.exec(d); return m ? `${m[3]}-${m[1].padStart(2, '0')}-${m[2].padStart(2, '0')}` : d }
const STATUS: Record<string, string> = { done: 'Finished', failed: 'Failed', stopped: 'Stopped', interrupted: 'Interrupted', running: 'Running' }

/**
 * System Administrator only, under Marketing: collects the address of every Culver's restaurant from culvers.com
 * (the same collecting as the console tool in tools/CulversAddresses), optionally checks each address with the
 * site's address service, shows the result in a grid that can be searched and sorted, and gives it as an Excel
 * workbook. A run takes a minute or two and goes on in the background: leaving the page does not stop it.
 */
export default function MarketingLocationsPage() {
  const [data, setData] = useState<Scrapes | null>(null)
  const [running, setRunning] = useState<Progress | null>(null)
  const [verify, setVerify] = useState(false)
  const [asking, setAsking] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [find, setFind] = useState('')
  const [state, setState] = useState('')
  const [check, setCheck] = useState('')

  const load = useCallback(async () => {
    try {
      const d = await api.get<Scrapes>('/system/marketing/culvers')
      setData(d)
      setRunning(d.running ?? null)
    } catch (e) {
      setError((e as Error).message)
    }
  }, [])
  useEffect(() => { void load() }, [load])

  // While a run is going on, ask how far it has got; when it ends, fetch what it found.
  const going = Boolean(running)
  useEffect(() => {
    if (!going) return
    const t = window.setInterval(() => {
      api.get<{ running: Progress | null }>('/system/marketing/culvers/progress')
        .then((p) => { if (p.running) setRunning(p.running); else { setRunning(null); void load() } })
        .catch(() => undefined)
    }, 1500)
    return () => window.clearInterval(t)
  }, [going, load])

  const start = async (confirmed: boolean) => {
    setBusy(true)
    setError(null)
    try {
      const res = await api.post<{ running: Progress | null }>('/system/marketing/culvers/run', { verify, confirmVerify: confirmed })
      setRunning(res.running ?? { runId: 0, phase: 'starting', searches: 0, found: 0, checked: 0, toCheck: 0, startedAt: new Date().toISOString(), stopping: false })
    } catch (e) {
      setError((e as Error).message)
      void load()
    } finally {
      setBusy(false)
      setAsking(false)
    }
  }
  const stop = async () => {
    setBusy(true)
    try {
      const res = await api.post<{ running: Progress | null }>('/system/marketing/culvers/stop')
      setRunning(res.running ?? null)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }
  const download = async (run: Run) => {
    setError(null)
    try {
      downloadBlob(await api.blob(`/system/marketing/culvers/${run.id}/excel`), `culvers-restaurants-${run.startedAt.slice(0, 10)}.xlsx`)
    } catch (e) {
      setError((e as Error).message)
    }
  }

  const latest = data?.latest ?? null
  const rows = data?.rows ?? []
  const states = useMemo(() => [...new Set(rows.map((r) => r.state).filter(Boolean))].sort(), [rows])
  const checks = useMemo(() => [...new Set(rows.map((r) => r.check).filter((c): c is string => Boolean(c)))], [rows])
  const shown = useMemo(() => {
    const words = find.trim().toLowerCase().split(/\s+/).filter(Boolean)
    return rows.filter((r) => {
      if (state && r.state !== state) return false
      if (check && r.check !== check) return false
      if (words.length === 0) return true
      const hay = `${r.number} ${r.name} ${r.street} ${r.city} ${r.state} ${r.postalCode} ${checkLabel(r.check)} ${r.checkedAddress ?? ''}`.toLowerCase()
      return words.every((w) => hay.includes(w))
    })
  }, [rows, find, state, check])

  const columns = useMemo<Column<Location>[]>(() => {
    const cols: Column<Location>[] = [
      { key: 'number', label: 'No.', value: (r) => Number(r.number) || r.number, num: true },
      { key: 'name', label: 'Restaurant', value: (r) => r.name, render: (r) => (r.url ? <a href={r.url} target="_blank" rel="noopener noreferrer">{r.name}</a> : r.name) },
      { key: 'street', label: 'Street', value: (r) => r.street },
      { key: 'city', label: 'City', value: (r) => r.city },
      { key: 'state', label: 'State', value: (r) => r.state },
      { key: 'zip', label: 'ZIP', value: (r) => r.postalCode },
      { key: 'open', label: 'Opened', value: (r) => sortableDate(r.openDate), render: (r) => r.openDate },
      { key: 'closed', label: 'Open now', value: (r) => (r.temporarilyClosed ? 'Temporarily closed' : 'Open'), render: (r) => (r.temporarilyClosed ? <Badge kind="warn">temporarily closed</Badge> : 'Yes') },
    ]
    if (latest?.verify)
      cols.push({
        key: 'check', label: 'Address check', value: (r) => checkLabel(r.check),
        render: (r) => (!r.check ? <span className="muted">not checked</span> : (
          <>
            <Badge kind={CHECKS[r.check]?.kind ?? 'neutral'} title={r.checkSays ?? undefined}>{checkLabel(r.check)}</Badge>
            {r.checkedAddress && r.check !== 'Verified' && <div className="muted small">{r.checkedAddress}</div>}
          </>
        )),
      })
    return cols
  }, [latest?.verify])

  if (!data) return error ? <Alert kind="error">{error}</Alert> : <Spinner />
  const verified = rows.filter((r) => r.check === 'Verified').length
  return (
    <>
      <h1>Culver’s Locations</h1>
      <p className="muted">
        Collects the address of every Culver’s restaurant from the “Find a Location” search on culvers.com, for your own marketing. A run takes a minute or two (longer when the addresses
        are checked) and goes on in the background, so you can leave this page and come back. Each run is kept here, with the newest shown below.
      </p>
      {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}

      <div className="panel">
        {running ? (
          <div role="status">
            <h2 style={{ marginTop: 0 }}>{running.stopping ? 'Stopping…' : running.phase === 'checking' ? 'Checking the addresses…' : 'Collecting the addresses…'}</h2>
            <p>
              {running.phase === 'checking'
                ? <>All <strong>{running.found.toLocaleString()}</strong> restaurants are in. Checked <strong>{running.checked.toLocaleString()}</strong> of {running.toCheck.toLocaleString()} addresses.</>
                : <><strong>{running.searches.toLocaleString()}</strong> searches of culvers.com so far, <strong>{running.found.toLocaleString()}</strong> restaurants found.</>}
            </p>
            {running.phase === 'checking' && running.toCheck > 0 && (
              <progress value={running.checked} max={running.toCheck} style={{ width: '100%', maxWidth: 480 }} aria-label="Addresses checked" />
            )}
            <div className="row-actions" style={{ marginTop: '0.75rem' }}>
              <button type="button" className="btn" disabled={busy || running.stopping} onClick={() => void stop()}>Stop</button>
              <span className="muted small">Started {fmtDateTime(running.startedAt)}. Stopping keeps nothing from this run; the last finished run stays.</span>
            </div>
          </div>
        ) : (
          <>
            <label className="check">
              <input type="checkbox" checked={verify && data.canVerify} disabled={!data.canVerify || busy} onChange={(e) => setVerify(e.target.checked)} />
              <span>
                Also verify each address{' '}
                <span className="muted">
                  {data.canVerify
                    ? `(checked with ${data.verifyWith}; adds an “Address check” column with what it said)`
                    : <>(not available: no address service is set up on <Link to="/connected-systems">Connected Systems</Link>)</>}
                </span>
              </span>
            </label>
            <div className="row-actions" style={{ marginTop: '0.75rem' }}>
              <button type="button" className="btn btn-primary" disabled={busy} onClick={() => (verify && data.canVerify ? setAsking(true) : void start(false))}>
                {busy ? 'Starting…' : 'Scrape all addresses'}
              </button>
              {latest && <span className="muted small">Last collected {fmtDateTime(latest.finishedAt ?? latest.startedAt)} by {latest.startedBy}.</span>}
            </div>
          </>
        )}
      </div>

      {!latest ? (
        !running && <Empty>Nothing has been collected yet. Press “Scrape all addresses” to begin.</Empty>
      ) : (
        <>
          <div className="panel">
            <div className="row-actions" style={{ justifyContent: 'space-between', alignItems: 'baseline', flexWrap: 'wrap' }}>
              <h2 style={{ margin: 0 }}>
                {latest.count.toLocaleString()} restaurants in {states.length} states
              </h2>
              <button type="button" className="btn btn-primary" onClick={() => void download(latest)}>⬇ Download Excel</button>
            </div>
            <p className="muted" style={{ margin: '0.4rem 0 0' }}>
              Collected {fmtDateTime(latest.finishedAt ?? latest.startedAt)} by {latest.startedBy}, in {latest.searches} searches.{' '}
              {latest.verify
                ? `${latest.verified.toLocaleString()} addresses checked with ${latest.verifiedWith ?? 'the address service'}: ${verified.toLocaleString()} verified as written, ${(latest.verified - verified).toLocaleString()} to look at.`
                : 'The addresses were not checked.'}
            </p>
            {latest.note && <p className="muted small" style={{ margin: '0.4rem 0 0' }}>{latest.note}</p>}
            <div className="form-row" style={{ marginTop: '0.9rem', alignItems: 'end' }}>
              <Field label="Search">
                <input type="search" value={find} onChange={(e) => setFind(e.target.value)} placeholder="Name, street, city, ZIP or number" aria-label="Search the restaurants" />
              </Field>
              <Field label="State">
                <select value={state} onChange={(e) => setState(e.target.value)}>
                  <option value="">All {states.length} states</option>
                  {states.map((s) => <option key={s} value={s}>{s}</option>)}
                </select>
              </Field>
              {latest.verify && (
                <Field label="Address check">
                  <select value={check} onChange={(e) => setCheck(e.target.value)}>
                    <option value="">Any result</option>
                    {checks.map((c) => <option key={c} value={c}>{checkLabel(c)}</option>)}
                  </select>
                </Field>
              )}
            </div>
          </div>
          <DataTable<Location>
            title={shown.length === rows.length ? `${rows.length.toLocaleString()} restaurants` : `${shown.length.toLocaleString()} of ${rows.length.toLocaleString()} restaurants`}
            help="Click a column’s heading to sort by it. The Excel download has every restaurant, whatever is searched for here."
            rows={shown}
            columns={columns}
            rowKey={(r) => `${r.number}|${r.url}|${r.street}`}
            filename="culvers-restaurants.csv"
            defaultSort={{ key: 'state', desc: false }}
            empty="No restaurant matches that search."
            download={false}
          />
        </>
      )}

      {data.earlier.length > 0 && (
        <>
          <h2 className="section-head">Earlier runs</h2>
          <div className="panel">
            <table className="compact">
              <tbody>
                {data.earlier.map((r) => (
                  <tr key={r.id}>
                    <td style={{ whiteSpace: 'nowrap', paddingRight: '0.75rem' }}>{fmtDateTime(r.startedAt)}</td>
                    <td style={{ paddingRight: '0.75rem' }}>
                      <Badge kind={r.status === 'done' ? 'ok' : r.status === 'failed' ? 'danger' : 'neutral'}>{STATUS[r.status] ?? r.status}</Badge>{' '}
                      {r.status === 'done' ? `${r.count.toLocaleString()} restaurants${r.verify ? `, ${r.verified.toLocaleString()} addresses checked` : ''}` : r.error}
                      <span className="muted small"> by {r.startedBy}</span>
                    </td>
                    <td style={{ textAlign: 'right' }}>
                      {r.status === 'done' && <button type="button" className="btn btn-sm" aria-label={`Download the Excel file from ${fmtDateTime(r.startedAt)}`} onClick={() => void download(r)}>Excel</button>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p className="muted small" style={{ margin: '0.6rem 0 0' }}>The last ten runs are kept.</p>
          </div>
        </>
      )}

      {asking && (
        <Confirm
          title="Check every address?"
          message={`Each restaurant’s address (about 1,000 of them) will be checked once with ${data.verifyWith}. That service may charge for each check or count it against a daily allowance, and the run takes several minutes longer. Collect the addresses and check them all?`}
          confirmLabel="Collect and check"
          busy={busy}
          onConfirm={() => void start(true)}
          onCancel={() => setAsking(false)}
        />
      )}
    </>
  )
}
