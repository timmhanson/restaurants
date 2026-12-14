import { useEffect, useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api, downloadBlob, qs } from '../api/client'
import type { MailHistoryPage, MailHistoryRow, SystemCatalog } from '../api/types'
import { Alert, Badge, Empty, Spinner, fmtDateTime, today } from '../components/ui'
import { TrackLine, trackWords } from './MailCardsPage'

type Kind = 'neutral' | 'warn' | 'danger' | 'ok' | 'accent'

/** Where a card stands, in the order it happens. "Refused" is a card the mailing platform would not take. */
const STATUSES: { value: MailHistoryRow['status']; label: string; kind: Kind }[] = [
  { value: 'ready', label: 'Waiting to print', kind: 'accent' },
  { value: 'printing', label: 'Printing', kind: 'accent' },
  { value: 'processed_for_delivery', label: 'Handed to USPS', kind: 'ok' },
  { value: 'completed', label: 'Mailed', kind: 'ok' },
  { value: 'delivered', label: 'Delivered', kind: 'ok' },
  { value: 'problem', label: 'Held up', kind: 'danger' },
  { value: 'cancelled', label: 'Cancelled', kind: 'neutral' },
  { value: 'refused', label: 'Refused', kind: 'danger' },
]
const statusOf = (value: string) => STATUSES.find((s) => s.value === value) ?? { value, label: value, kind: 'neutral' as Kind }

const PLATFORMS = [
  { value: 'postgrid', label: 'PostGrid' },
  { value: 'lob', label: 'Lob' },
  { value: 'click2mail', label: 'Click2Mail' },
]
const FILTERS = ['from', 'to', 'groupId', 'restaurantId', 'service', 'status', 'tracking', 'kind', 'search', 'page'] as const
const money = (cents: number) => `$${(cents / 100).toFixed(2)}`

/**
 * Every card the site sent to a mailing platform, newest first: the investment group, the restaurant, when it was
 * submitted, the guest, where it stands and which platform has it. System Administrators only: groups are never
 * told which company mails their cards. Filters live in the address so a view can be bookmarked.
 */
export default function MailingHistoryPage() {
  const [params, setParams] = useSearchParams()
  const [catalog, setCatalog] = useState<SystemCatalog | null>(null)
  const [data, setData] = useState<MailHistoryPage | null>(null)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [note, setNote] = useState<string | null>(null)
  const [checking, setChecking] = useState(false)
  const [open, setOpen] = useState<number | null>(null)
  const [search, setSearch] = useState(params.get('search') ?? '')
  const [again, setAgain] = useState(0)

  const f = Object.fromEntries(FILTERS.map((k) => [k, params.get(k) ?? ''])) as Record<(typeof FILTERS)[number], string>
  const query = { ...f, pageSize: 50 }

  const set = (changes: Partial<Record<(typeof FILTERS)[number], string>>) => {
    const next = new URLSearchParams(params)
    for (const [k, v] of Object.entries(changes)) (v ? next.set(k, v) : next.delete(k))
    if (!('page' in changes)) next.delete('page')
    setParams(next, { replace: true })
  }

  useEffect(() => {
    api.get<SystemCatalog>('/system/catalog').then(setCatalog).catch((e) => setError((e as Error).message))
  }, [])

  const key = params.toString()
  useEffect(() => {
    setLoading(true)
    setError(null)
    api
      .get<MailHistoryPage>(`/system/mailing/history${qs(query)}`)
      .then(setData)
      .catch((e) => setError((e as Error).message))
      .finally(() => setLoading(false))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, again])

  // Wait until the typing stops before searching.
  useEffect(() => {
    if (search === f.search) return
    const t = window.setTimeout(() => set({ search }), 400)
    return () => window.clearTimeout(t)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [search])

  const restaurants = useMemo(() => (catalog?.restaurants ?? []).filter((r) => !f.groupId || String(r.groupId) === f.groupId), [catalog, f.groupId])
  const page = Number(f.page || 1)
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1
  const filtered = FILTERS.some((k) => k !== 'page' && f[k])

  const exportCsv = async () => {
    try {
      const blob = await api.blob(`/system/mailing/history/export${qs({ ...query, page: undefined, pageSize: undefined })}`)
      downloadBlob(blob, `mailing-history-${today()}.csv`)
    } catch (e) {
      setError((e as Error).message)
    }
  }

  const checkNow = async () => {
    setChecking(true)
    setError(null)
    setNote(null)
    try {
      const r = await api.post<{ changed: number }>('/system/mailing/history/refresh', {})
      setNote(r.changed === 0 ? 'Checked. Nothing has moved since the last check.' : `Checked. ${r.changed} card${r.changed === 1 ? ' has' : 's have'} moved on.`)
      setAgain((n) => n + 1)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setChecking(false)
    }
  }

  return (
    <>
      <div className="page-head">
        <h1>Mailing History</h1>
        <span className="grow" />
        <Link className="btn" to="/connected-systems">Connected Systems</Link>
        <button type="button" className="btn" onClick={checkNow} disabled={checking}>
          {checking ? 'Checking…' : 'Check statuses now'}
        </button>
        <button type="button" className="btn" onClick={exportCsv} disabled={!data?.total}>
          ⬇ Download CSV
        </button>
      </div>
      <p className="muted">
        Every card sent to a mailing platform to be printed and mailed, newest first. Statuses are checked with the platforms every half hour.
        Cards a restaurant printed itself are not here. Only System Administrators can see this: investment groups are never told which
        platform mails their cards.
      </p>
      <div className="filters">
        <label className="field">
          <span className="field-label">Investment group</span>
          <select value={f.groupId} onChange={(e) => set({ groupId: e.target.value, restaurantId: '' })}>
            <option value="">All groups</option>
            {catalog?.groups.map((g) => (
              <option key={g.id} value={g.id}>{g.name}</option>
            ))}
          </select>
        </label>
        <label className="field">
          <span className="field-label">Restaurant</span>
          <select value={f.restaurantId} onChange={(e) => set({ restaurantId: e.target.value })}>
            <option value="">All restaurants</option>
            {restaurants.map((r) => (
              <option key={r.id} value={r.id}>{r.name}</option>
            ))}
          </select>
        </label>
        <label className="field">
          <span className="field-label">Mailing platform</span>
          <select value={f.service} onChange={(e) => set({ service: e.target.value })}>
            <option value="">All platforms</option>
            {PLATFORMS.map((p) => (
              <option key={p.value} value={p.value}>{p.label}</option>
            ))}
          </select>
        </label>
        <label className="field">
          <span className="field-label">Current status</span>
          <select value={f.status} onChange={(e) => set({ status: e.target.value })}>
            <option value="">Any status</option>
            {STATUSES.map((s) => (
              <option key={s.value} value={s.value}>{s.label}</option>
            ))}
          </select>
        </label>
        <label className="field">
          <span className="field-label">USPS tracking</span>
          <select value={f.tracking} onChange={(e) => set({ tracking: e.target.value })}>
            <option value="">Any</option>
            <option value="any">USPS has scanned it</option>
            <option value="none">In the mail, no scan yet</option>
            <option value="trouble">Returned or re-routed</option>
          </select>
        </label>
        <label className="field">
          <span className="field-label">Orders</span>
          <select value={f.kind} onChange={(e) => set({ kind: e.target.value })}>
            <option value="">Real and test</option>
            <option value="real">Real orders only</option>
            <option value="test">Test orders only</option>
          </select>
        </label>
        <label className="field">
          <span className="field-label">Submitted from</span>
          <input type="date" value={f.from} max={f.to || undefined} onChange={(e) => set({ from: e.target.value })} />
        </label>
        <label className="field">
          <span className="field-label">to</span>
          <input type="date" value={f.to} min={f.from || undefined} onChange={(e) => set({ to: e.target.value })} />
        </label>
        <label className="field wide">
          <span className="field-label">Customer name or offer</span>
          <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Part of the customer’s name or the offer" />
        </label>
      </div>
      {error && <Alert kind="error">{error}</Alert>}
      {note && <Alert kind="success" onClose={() => setNote(null)}>{note}</Alert>}
      {!data ? (
        !error && <Spinner />
      ) : data.total === 0 ? (
        <Empty>
          {filtered ? (
            <>
              No cards were sent to be mailed for these filters.{' '}
              <button type="button" className="link-btn" onClick={() => { setSearch(''); setParams(new URLSearchParams(), { replace: true }) }}>
                Show everything
              </button>
            </>
          ) : (
            'No card has been sent to a mailing platform yet.'
          )}
        </Empty>
      ) : (
        <div style={{ opacity: loading ? 0.6 : 1 }}>
          <p className="muted small">
            {data.total.toLocaleString()} card{data.total === 1 ? '' : 's'} sent · newest first · click a row for details
            <br />
            By platform: {data.byPlatform.map((c) => `${c.name} ${c.count.toLocaleString()}`).join(' · ')}
            <br />
            By status: {data.byStatus.map((c) => `${statusOf(c.name).label} ${c.count.toLocaleString()}`).join(' · ')}
          </p>
          <div className="table-wrap">
            <table className="activity-table">
              <thead>
                <tr>
                  <th>Date submitted</th>
                  <th>Investment group</th>
                  <th>Restaurant</th>
                  <th>Customer</th>
                  <th>Offer</th>
                  <th>Current status</th>
                  <th>Mailing platform</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((r) => (
                  <HistoryRow key={r.id} r={r} open={open === r.id} onToggle={() => setOpen(open === r.id ? null : r.id)} />
                ))}
              </tbody>
            </table>
          </div>
          <div className="actions" style={{ justifyContent: 'center' }}>
            <button type="button" className="btn btn-sm" disabled={page <= 1} onClick={() => set({ page: String(page - 1) })}>
              ← Newer
            </button>
            <span className="muted" style={{ alignSelf: 'center' }}>Page {page} of {pages}</span>
            <button type="button" className="btn btn-sm" disabled={page >= pages} onClick={() => set({ page: String(page + 1) })}>
              Older →
            </button>
          </div>
        </div>
      )}
    </>
  )
}

function HistoryRow({ r, open, onToggle }: { r: MailHistoryRow; open: boolean; onToggle: () => void }) {
  const s = statusOf(r.status)
  return (
    <>
      <tr className={`clickable ${open ? 'open' : ''}`} onClick={onToggle}>
        <td style={{ whiteSpace: 'nowrap' }}>{fmtDateTime(r.at)}</td>
        <td>{r.group}</td>
        <td>{r.restaurant}</td>
        <td>
          {r.guest || <span className="muted">no name</span>}
          {r.removed && <div className="muted small">comment since removed</div>}
          {r.archived && !r.removed && <div className="muted small">comment archived</div>}
        </td>
        <td>{r.offer || <span className="muted">none</span>}</td>
        <td>
          <Badge kind={s.kind}>{s.label}</Badge>
          {r.test && <> <Badge kind="warn" title="A test order: not printed, mailed or charged">test order</Badge></>}
          {r.resend && <> <Badge kind="neutral" title="This card had been sent before">sent again</Badge></>}
          <TrackLine track={r.track} />
        </td>
        <td>{r.platform}</td>
      </tr>
      {open && (
        <tr className="detail-row">
          <td colSpan={7}>
            <dl className="kv">
              <dt>Attempt</dt>
              <dd>
                Number {r.number} for this card{r.resend ? ' (sent again)' : ''}
              </dd>
              <dt>Sent by</dt>
              <dd>{r.sentBy ?? '—'}</dd>
              <dt>Mailed to</dt>
              <dd>{r.address ?? '—'}</dd>
              <dt>In the mail</dt>
              <dd>{r.inMailAt ? fmtDateTime(r.inMailAt) : r.test ? 'A test order is never mailed' : 'Not yet'}</dd>
              <dt>USPS tracking</dt>
              <dd style={r.track?.trouble ? { color: 'var(--danger)' } : undefined}>
                {r.track
                  ? `${trackWords(r.track)}${r.track.trouble ? '. The guest did not get the card where it was addressed.' : ''}`
                  : r.test ? 'A test order is never mailed' : r.inMailAt ? 'No scan by the post office yet' : 'Not in the mail yet'}
              </dd>
              <dt>Status checked</dt>
              <dd>{r.statusCheckedAt ? fmtDateTime(r.statusCheckedAt) : 'Not yet'}</dd>
              <dt>{r.platform} reference</dt>
              <dd>{r.reference ? <code>{r.reference}</code> : '—'}</dd>
              <dt>Billed to the group</dt>
              <dd>{r.billedCents > 0 ? money(r.billedCents) : 'Nothing'}</dd>
              {r.error && (
                <>
                  <dt>Problem</dt>
                  <dd>{r.error}</dd>
                </>
              )}
            </dl>
          </td>
        </tr>
      )}
    </>
  )
}
