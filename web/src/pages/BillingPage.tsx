import BillSplitPanel from '../components/BillSplitPanel'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api } from '../api/client'
import type { BillPayer, BillingActionResult, BillingContact, GroupBilling, Invoice } from '../api/types'
import Stat from '../components/Stat'
import { Alert, Badge, Confirm, Empty, Field, Spinner, fmtDate, fmtDateTime, fmtDay } from '../components/ui'
import { INVOICE_STATUS, money } from './SystemBillingPage'

/**
 * Billing, for an investment group: what having cards printed and mailed costs, this month's use against the
 * group's limit, each month by restaurant, the monthly bills, and the payment methods they are paid with: the
 * group's, and one of its own for any restaurant's (or set's) bill when the month is split into several. Owners see
 * the use of their own restaurants; the group's administrators also see the bills, save payment methods and pay.
 */
export default function BillingPage() {
  const [params, setParams] = useSearchParams()
  const [data, setData] = useState<GroupBilling | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<{ ok: boolean; message: string } | null>(null)
  const [busy, setBusy] = useState<string | null>(null)
  const [paying, setPaying] = useState<Invoice | null>(null)
  const [removing, setRemoving] = useState(false)
  const [autoPayAsk, setAutoPayAsk] = useState(false)
  // The same two questions for one bill's own method.
  const [removingOwn, setRemovingOwn] = useState<BillPayer | null>(null)
  const [autoPayOwn, setAutoPayOwn] = useState<BillPayer | null>(null)
  const [open, setOpen] = useState<number | null>(null)
  const finished = useRef(false)

  useEffect(() => {
    // Back from the payment service's page: read what was saved there, once, and tidy the address.
    const session = params.get('session_id')
    const saved = params.get('saved')
    // Which bill's own method it was, when it was not the group's.
    const payer = params.get('payer')
    if (saved && !finished.current) {
      finished.current = true
      setParams({}, { replace: true })
      if (saved === '1' && session) {
        setBusy('finish')
        api.post<BillingActionResult>(payer && /^\d+$/.test(payer) ? `/billing/payers/${payer}/finish` : '/billing/payment-method/finish', { sessionId: session })
          .then((r) => { setData(r.billing); setNotice({ ok: r.ok, message: r.message }) })
          .catch((e) => setError((e as Error).message))
          .finally(() => setBusy(null))
        return
      }
      setNotice({ ok: false, message: 'No payment method was saved. Nothing has changed.' })
    }
    api.get<GroupBilling>('/billing').then(setData).catch((e) => setError((e as Error).message))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const run = async (what: string, work: () => Promise<void>) => {
    setBusy(what)
    setError(null)
    setNotice(null)
    try {
      await work()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(null)
    }
  }

  const addMethod = () => run('start', async () => {
    const { url } = await api.post<{ url: string }>('/billing/payment-method/start')
    // The bank account or card is typed on the payment service's own page, never on this site.
    window.location.assign(url)
  })

  const addOwn = (p: BillPayer) => run(`start-${p.unit}`, async () => {
    const { url } = await api.post<{ url: string }>('/billing/payers/start', { unit: p.unit })
    window.location.assign(url)
  })

  if (!data) return error ? <Alert kind="error">{error}</Alert> : <Spinner label={busy === 'finish' ? 'Saving your payment method…' : 'Loading…'} />
  const d = data
  const left = Math.max(0, d.limitCents - d.usedCents)
  const pct = (n: number) => `${n}%`
  // What the saved payment method adds to each bill: the card fee for a credit card, the bank fee for a bank account.
  const feePercent = d.method?.kind === 'bank' ? d.bankFeePercent : d.method?.kind === 'card' && d.method.funding === 'credit' ? d.cardFeePercent : 0
  const feeName = d.method?.kind === 'bank' ? 'bank account fee' : 'credit card fee'
  const amount = (i: Invoice) => i.dueCents + i.payFeeCents
  const feeWord = (kind?: string | null) => (kind === 'bank' ? 'bank account fee' : 'credit card fee')
  const ownMethods = d.payers.filter((p) => p.method).length
  // The group's administrators, and an owner who may pay for restaurants of their own.
  const mayPay = d.canManage || d.canManageOwn
  const without = d.uncovered.length <= 4 ? d.uncovered.join(', ') : `${d.uncovered.length} restaurants`
  const they = d.uncovered.length === 1 ? 'it' : 'them'

  return (
    <>
      <div className="page-head">
        <h1>Billing</h1>
      </div>
      <p className="muted">
        Cards chosen as <strong>Mailed for you</strong> on <Link to="/print">Print cards</Link> are printed and mailed by {d.businessName}, and billed to your
        investment group once a month. {d.printFeeCents > 0
          ? `Cards you print yourself for a stamp by hand are billed ${money(d.printFeeCents)} each, the first time each is printed.`
          : 'Cards you print yourself cost nothing here.'}
      </p>
      {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
      {notice && <Alert kind={notice.ok ? 'success' : 'warn'} onClose={() => setNotice(null)}>{notice.message}</Alert>}
      {!d.mailAvailable && <Alert kind="info">Having cards mailed for you is not switched on for this investment group at the moment. You can still print your own.</Alert>}
      {d.mailAvailable && d.test && <Alert kind="info">Mailing is in test mode: nothing is printed, mailed or billed yet.</Alert>}
      {d.canManage && (
        <div className="panel">
          <h2>Real or test mailing</h2>
          <p className="muted">
            Real: cards chosen as “Mailed for you” are printed, mailed and billed. Test: a proof of each card is made so you can see how it will look, and nothing is
            printed, mailed or billed.
          </p>
          {d.mailModeSetBySite ? (
            <p style={{ marginBottom: 0 }}>
              <strong>{d.mailMode === 'live' ? 'Real mailing' : 'Test mailing'}</strong> <span className="muted">for every investment group on this site. It is set by the people who run the site and cannot be changed here.</span>
            </p>
          ) : (
            <select value={d.mailMode} aria-label="Real or test mailing for your restaurants" disabled={busy !== null}
              onChange={(e) => run('mode', async () => { setData(await api.put<GroupBilling>('/billing/mail-mode', { mode: e.target.value })); setNotice({ ok: true, message: 'Saved.' }) })}>
              <option value="live">Real mailing for all restaurants</option>
              <option value="test">Test mailing for all restaurants</option>
              <option value="each">Each restaurant decides (set on Restaurants &amp; Staff)</option>
            </select>
          )}
        </div>
      )}
      {d.canManage && <BillSplitPanel data={d} onSaved={setData} />}
      {d.payRequired && d.uncovered.length > 0 && mayPay && d.creditCents > 0 && (
        <Alert kind="info">
          {without} {d.uncovered.length === 1 ? 'has' : 'have'} no payment method. Your investment group has {money(d.creditCents)} of credit, so cards can still be mailed
          for {they} and the assistant used there, paid from it. Save a payment method below to keep going once the credit is used.
        </Alert>
      )}
      {d.payRequired && d.uncovered.length > 0 && mayPay && d.creditCents <= 0 && (
        <Alert kind="warn">
          {without} {d.uncovered.length === 1 ? 'has' : 'have'} no payment method, so once any free uses are gone cards cannot be mailed for {they} and the assistant cannot be used there.{' '}
          {!d.payAvailable
            ? 'Paying on the site is not set up yet. Until it is, print the cards from Print cards.'
            : d.canManage
              ? `Save one for your investment group below (it pays for every restaurant that has none of its own), or one for ${d.uncovered.length === 1 ? 'that restaurant' : 'each of them'}. Until then, print the cards from Print cards.`
              : `Add one for ${they} below, or ask your Investment Group Administrator. Until then, print the cards from Print cards.`}
        </Alert>
      )}

      <div className="grid grid-4 stat-grid" style={{ marginBottom: '1rem' }}>
        <Stat value={money(d.centsPerCard)} label="for each card printed and mailed (postage included)" />
        <Stat value={`${d.cardsThisMonth}`} label={`card${d.cardsThisMonth === 1 ? '' : 's'} mailed this month${d.canManage ? '' : ' at your restaurants'}`} />
        <Stat value={money(d.usedCents)} label={d.canManage ? `of this month’s ${money(d.limitCents)} limit (${money(left)} left)` : 'so far this month at your restaurants'} warn={d.canManage && d.limitCents > 0 && left < d.centsPerCard} />
        {mayPay && (d.canManage || d.invoices.length > 0) && <Stat value={money(d.owedCents)} label={d.canManage ? 'in unpaid bills' : 'in unpaid bills of your own'} warn={d.invoices.some((i) => i.overdue)} />}
        {d.canManage && d.creditCents > 0 && <Stat value={money(d.creditCents)} label="credit, which comes off your next bills by itself" />}
      </div>

      {mayPay && (
        <div className="panel">
          <h2>{d.canManage ? 'Bills' : 'Your restaurants’ own bills'}</h2>
          <p className="muted">
            {!d.canManage && 'A restaurant with a payment method of its own gets a bill of its own. Everything else is on your investment group’s bills, which its administrators see. '}
            A bill for each month’s mailed cards is created on day {d.billDay} of the next month and is due {d.dueDays} day{d.dueDays === 1 ? '' : 's'} later.
            {d.payInstructions ? ` ${d.payInstructions}` : ''}
          </p>
          {d.invoices.length === 0 ? (
            <Empty>{d.canManage ? 'No bills yet. The first one comes after the first month in which cards are mailed for you.' : 'No bills of your own yet. The first comes after the first month in which a restaurant of yours has its own payment method.'}</Empty>
          ) : (
            <div className="table-wrap">
              <table>
                <thead><tr><th>Bill</th><th>For</th><th>Cards</th><th>Amount</th><th>Due</th><th>Status</th><th /></tr></thead>
                <tbody>
                  {d.invoices.map((i) => {
                    const s = INVOICE_STATUS[i.status] ?? INVOICE_STATUS.open
                    return (
                      <FragmentRows key={i.id}>
                        <tr>
                          <td><button type="button" className="btn-link" onClick={() => setOpen(open === i.id ? null : i.id)} aria-expanded={open === i.id} aria-label={`${open === i.id ? 'Hide' : 'Show'} details of bill ${i.number}`}>{i.number}</button></td>
                          <td>{i.monthName}{i.for && <div className="muted small">{i.for}</div>}</td>
                          <td>{i.cards}</td>
                          <td><strong>{money(i.totalCents)}</strong>{i.creditCents > 0 && <div className="muted small">− {money(i.creditCents)} credit{i.dueCents > 0 ? `, ${money(i.dueCents)} to pay` : ''}</div>}{i.surchargeCents > 0 && <div className="muted small">+ {money(i.surchargeCents)} {i.paidHow === 'bank' ? 'bank account fee' : 'credit card fee'}</div>}</td>
                          <td>{fmtDate(i.dueOn)}</td>
                          <td>
                            {i.overdue ? <Badge kind="danger">Overdue</Badge> : <Badge kind={s.kind}>{s.label}</Badge>}
                            {i.status === 'paid' && <div className="muted small">{fmtDay(i.paidAt)}</div>}
                            {(i.status === 'paid' || i.status === 'processing') && i.paidWith && <div className="muted small">{i.paidWith}</div>}
                            {i.paymentError && <div className="small" style={{ color: 'var(--danger)' }}>{i.paymentError}</div>}
                          </td>
                          <td>
                            {i.status === 'open' && d.payAvailable && i.payWith && (
                              <>
                                <button type="button" className="btn btn-sm btn-primary" disabled={busy !== null} onClick={() => setPaying(i)} aria-label={`Pay bill ${i.number}`}>Pay {money(amount(i))}</button>
                                {(ownMethods > 0 || !d.canManage) && <div className="muted small">with {i.payWith}</div>}
                              </>
                            )}
                          </td>
                        </tr>
                        {open === i.id && (
                          <tr>
                            <td colSpan={7}>
                              {i.lines.map((l) => `${l.restaurant}: ${l.cards} card${l.cards === 1 ? '' : 's'}, ${money(l.cents)}`).join(' · ')}
                              <span className="muted small"> · created {fmtDateTime(i.issuedAt)}</span>
                            </td>
                          </tr>
                        )}
                      </FragmentRows>
                    )
                  })}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {d.canManage && (
        <div className="panel">
          <h2>Payment method</h2>
          <p className="muted">This is your investment group’s own. It pays for every restaurant that has no payment method of its own.</p>
          {!d.payAvailable ? (
            <p className="muted" style={{ margin: 0 }}>
              Paying on the site is not set up yet. {d.payInstructions ?? `Pay each bill as ${d.businessName} asks.`}
            </p>
          ) : (
            <>
              <p className="muted">
                Pay bills from a bank account or by card. A <strong>bank account adds {d.bankFeePercent > 0 ? pct(d.bankFeePercent) : 'nothing'}</strong> to each
                bill, a <strong>credit card adds {d.cardFeePercent > 0 ? pct(d.cardFeePercent) : 'nothing'}</strong>, and a debit card adds nothing. The account or card number is typed on our payment provider’s secure page and never reaches this site.
                {d.payTest && ' Payments are in test mode: no money moves.'}
              </p>
              {d.method ? (
                <>
                  <dl className="kv">
                    <dt>Saved</dt>
                    <dd>
                      <Badge kind="ok">{d.method.kind === 'bank' ? 'bank account' : 'card'}</Badge> {d.method.label}
                      {feePercent > 0 && <> <Badge kind="warn">{pct(feePercent)} fee on each bill</Badge></>}
                    </dd>
                    <dt>Added</dt>
                    <dd>{d.method.setAt ? fmtDateTime(d.method.setAt) : ''}{d.method.setBy ? ` by ${d.method.setBy}` : ''}</dd>
                    <dt>Automatic payment</dt>
                    <dd>
                      <label className="check">
                        <input type="checkbox" checked={d.autoPay} disabled={busy !== null}
                          onChange={(e) => (e.target.checked ? setAutoPayAsk(true) : void run('auto', async () => setData(await api.put<GroupBilling>('/billing/auto-pay', { on: false }))))} />
                        <span>Pay each new bill with this by itself when it is created</span>
                      </label>
                    </dd>
                  </dl>
                  <div className="row-actions" style={{ marginTop: '0.75rem' }}>
                    <button type="button" className="btn" onClick={() => void addMethod()} disabled={busy !== null}>{busy === 'start' ? 'Opening…' : 'Replace'}</button>
                    <button type="button" className="btn btn-danger" onClick={() => setRemoving(true)} disabled={busy !== null}>Remove</button>
                  </div>
                </>
              ) : (
                <>
                  <p><Badge kind="neutral">none saved</Badge> {d.payRequired ? 'One is needed before cards can be mailed for you.' : 'Without one, pay each bill as it asks.'}</p>
                  <button type="button" className="btn btn-primary" onClick={() => void addMethod()} disabled={busy !== null}>{busy === 'start' ? 'Opening…' : 'Add a bank account or card'}</button>
                </>
              )}
            </>
          )}
        </div>
      )}

      {mayPay && d.payAvailable && d.payers.length > 0 && (
        <div className="panel">
          <h2>Who pays each bill</h2>
          <p className="muted">
            {d.canManage
              ? 'Any restaurant can pay its own way, for example from the restaurant’s own account: add a bank account or card for it, and from the next bills it gets a bill of its own, paid with that. A restaurant without one is paid with your investment group’s payment method above. Each has its own automatic payment, and the same fees apply. A restaurant’s owner can add their own restaurant’s too, unless Permissions says otherwise.'
              : `Your restaurants can pay their own way: add a bank account or card for one, and from the next bills it gets a bill of its own, paid with that. Without one, it is paid by your investment group. A bank account adds ${d.bankFeePercent > 0 ? pct(d.bankFeePercent) : 'nothing'} to each bill, a credit card adds ${d.cardFeePercent > 0 ? pct(d.cardFeePercent) : 'nothing'}, and a debit card adds nothing. The account or card number is typed on our payment provider’s secure page and never reaches this site.`}
            {d.payTest && !d.canManage && ' Payments are in test mode: no money moves.'}
          </p>
          <div className="payer-list">
            {d.payers.map((p) => (
              <div className="payer-row" key={p.unit}>
                <div className="payer-what">
                  <strong>{p.name}</strong>
                  {!p.current && <div className="muted small">No longer billed, so this is not used for new bills.</div>}
                  {p.current && p.restaurantId == null && <div className="muted small">A set of restaurants billed together</div>}
                  <div>
                    {p.method ? (
                      <>
                        <Badge kind="ok">{p.method.kind === 'bank' ? 'bank account' : 'card'}</Badge> {p.method.label}
                        {p.feePercent > 0 && <> <Badge kind="warn">{pct(p.feePercent)} fee on each bill</Badge></>}
                        <div className="muted small">Added {p.method.setAt ? fmtDateTime(p.method.setAt) : ''}{p.method.setBy ? ` by ${p.method.setBy}` : ''}</div>
                      </>
                    ) : (
                      p.paidBy === 'group' ? <span className="muted">{d.method ? `Paid with your investment group’s: ${d.method.label}` : 'Paid by your investment group'}</span>
                        : p.paidBy === 'set' ? <span className="muted">Paid with its set’s payment method</span>
                          : d.payRequired ? <><Badge kind="warn">no payment method</Badge> <span className="muted">Free uses and credit aside, cards cannot be mailed for it or the assistant used there.</span></>
                            : <span className="muted">No payment method: pay each bill as it asks</span>
                    )}
                  </div>
                  {p.method && p.current && p.id != null && (
                    <label className="check" style={{ marginTop: '0.35rem' }}>
                      <input type="checkbox" checked={p.autoPay} disabled={busy !== null} aria-label={`Pay each new bill for ${p.name} by itself`}
                        onChange={(e) => (e.target.checked ? setAutoPayOwn(p) : void run('auto-own', async () => { setData(await api.put<GroupBilling>(`/billing/payers/${p.id}/auto-pay`, { on: false })); setNotice({ ok: true, message: 'Saved.' }) }))} />
                      <span>Pay each new bill with this by itself when it is created</span>
                    </label>
                  )}
                </div>
                <div className="row-actions">
                  {p.current && (
                    <button type="button" className={p.method ? 'btn' : 'btn btn-primary'} disabled={busy !== null} onClick={() => void addOwn(p)}
                      aria-label={p.method ? `Replace the payment method for ${p.name}` : `Add a bank account or card for ${p.name}`}>
                      {busy === `start-${p.unit}` ? 'Opening…' : p.method ? 'Replace' : 'Add its own'}
                    </button>
                  )}
                  {p.method && <button type="button" className="btn btn-danger" disabled={busy !== null} onClick={() => setRemovingOwn(p)} aria-label={`Remove the payment method for ${p.name}`}>Remove</button>}
                </div>
              </div>
            ))}
          </div>
        </div>
      )}


      <div className="panel">
        <h2>Cards mailed, month by month</h2>
        {d.months.length === 0 ? (
          <Empty>No cards have been mailed for {d.canManage ? 'your investment group' : 'your restaurants'} in the last 12 months.</Empty>
        ) : (
          <div className="table-wrap">
            <table>
              <thead><tr><th>Month</th><th>Restaurant</th><th>Cards</th><th>Amount</th></tr></thead>
              <tbody>
                {d.months.map((m) => (
                  <FragmentRows key={m.month}>
                    {m.restaurants.map((r, n) => (
                      <tr key={r.restaurantId}>
                        <td>{n === 0 ? <strong>{m.monthName}</strong> : ''}</td>
                        <td>{r.restaurant}</td>
                        <td>{r.cards}</td>
                        <td>{money(r.totalCents)}</td>
                      </tr>
                    ))}
                    {m.restaurants.length > 1 && (
                      <tr><td /><td><strong>Total</strong></td><td><strong>{m.cards}</strong></td><td><strong>{money(m.totalCents)}</strong></td></tr>
                    )}
                  </FragmentRows>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {d.canManage && <ContactPanel contact={d.contact} busy={busy !== null}
        onSave={(c) => run('contact', async () => { setData(await api.put<GroupBilling>('/billing/contact', c)); setNotice({ ok: true, message: 'Saved where your bills go.' }) })} />}
      {d.canManage && d.credits.length > 0 && (
        <div className="panel">
          <h2>Credit</h2>
          <p className="muted">
            Credit {d.businessName} has given your investment group, and where it was used. Credit comes off your bills by itself, oldest bill first.
            {d.creditCents > 0 ? ` ${money(d.creditCents)} is unused.` : ' None is unused at the moment.'}
          </p>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Date</th><th>What</th><th>Bill</th><th>Amount</th></tr></thead>
              <tbody>
                {d.credits.map((c, n) => (
                  <tr key={n}>
                    <td>{fmtDay(c.at)}</td>
                    <td>{c.label}</td>
                    <td>{c.invoiceNumber ?? '—'}</td>
                    <td>{c.amountCents >= 0 ? <strong>+ {money(c.amountCents)}</strong> : `− ${money(-c.amountCents)}`}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
      {d.businessEmail && <p className="muted small">Questions about a bill: {d.businessEmail}</p>}

      {paying && (
        <Confirm
          title={`Pay bill ${paying.number}?`}
          message={
            `${money(amount(paying))} will be taken from ${paying.payWith}`
            + (paying.payOwn && paying.for ? ` (the payment method saved for ${paying.for})` : '')
            + (paying.payFeeCents > 0 ? `: the ${money(paying.dueCents)} owed on the bill plus the ${pct(paying.payFeePercent ?? 0)} ${feeWord(paying.payKind)} of ${money(paying.payFeeCents)}.` : '.')
            + (paying.payKind === 'bank' ? ' A bank payment takes a few working days to arrive; the bill shows as paid when it does.' : '')
            + (d.payTest ? ' Payments are in test mode, so no money moves.' : '')
          }
          confirmLabel={`Pay ${money(amount(paying))}`}
          busy={busy === 'pay'}
          onCancel={() => setPaying(null)}
          onConfirm={() => void run('pay', async () => {
            const r = await api.post<BillingActionResult>(`/billing/invoices/${paying.id}/pay`, { confirmCents: amount(paying) })
            setData(r.billing)
            setNotice({ ok: r.ok, message: r.message })
            setPaying(null)
          })}
        />
      )}
      {autoPayAsk && d.method && (
        <Confirm
          title="Pay each bill automatically?"
          message={
            `Each new monthly bill will be taken from ${d.method.label} when it is created, without anyone pressing Pay`
            + (feePercent > 0 ? `, with the ${pct(feePercent)} ${feeName} added` : '')
            + (ownMethods > 0 ? '. A bill with a payment method of its own is not paid with this one: it follows its own switch' : '')
            + `. A month’s bill can never be more than your ${money(d.limitCents)} limit${feePercent > 0 ? ' plus that fee' : ''}. You can switch this off at any time.`
          }
          confirmLabel="Switch on"
          busy={busy === 'auto'}
          onCancel={() => setAutoPayAsk(false)}
          onConfirm={() => void run('auto', async () => { setData(await api.put<GroupBilling>('/billing/auto-pay', { on: true })); setAutoPayAsk(false) })}
        />
      )}
      {autoPayOwn && autoPayOwn.method && autoPayOwn.id != null && (
        <Confirm
          title={`Pay each bill for ${autoPayOwn.name} automatically?`}
          message={
            `Each new monthly bill for ${autoPayOwn.name} will be taken from ${autoPayOwn.method.label} when it is created, without anyone pressing Pay`
            + (autoPayOwn.feePercent > 0 ? `, with the ${pct(autoPayOwn.feePercent)} ${feeWord(autoPayOwn.method.kind)} added` : '')
            + `. All of a month’s bills together can never be more than your ${money(d.limitCents)} limit${autoPayOwn.feePercent > 0 ? ' plus that fee' : ''}. You can switch this off at any time.`
          }
          confirmLabel="Switch on"
          busy={busy === 'auto-own'}
          onCancel={() => setAutoPayOwn(null)}
          onConfirm={() => void run('auto-own', async () => { setData(await api.put<GroupBilling>(`/billing/payers/${autoPayOwn.id}/auto-pay`, { on: true })); setAutoPayOwn(null) })}
        />
      )}
      {removingOwn && removingOwn.method && removingOwn.id != null && (
        <Confirm
          title={`Remove the payment method for ${removingOwn.name}?`}
          message={`${removingOwn.method.label} will no longer be used, and automatic payment with it stops. `
            + (!removingOwn.current ? ''
              : d.method ? `${removingOwn.name} will be paid with your investment group’s payment method (${d.method.label}) instead${removingOwn.restaurantId != null ? ', on its bills' : ''}.`
                : d.canManage ? `${removingOwn.name} will have no payment method${d.payRequired ? ', so once free uses and credit are gone cards cannot be mailed for it; you can still print your own' : ''}.`
                  : `${removingOwn.name} will go back onto your investment group’s bills.`)}
          confirmLabel="Remove"
          danger
          busy={busy === 'remove-own'}
          onCancel={() => setRemovingOwn(null)}
          onConfirm={() => void run('remove-own', async () => { setData(await api.delete<GroupBilling>(`/billing/payers/${removingOwn.id}`)); setRemovingOwn(null) })}
        />
      )}
      {removing && (
        <Confirm
          title="Remove the payment method?"
          message={`${d.method?.label} will no longer be used, and automatic payment with it stops.`
            + (ownMethods > 0 ? ' Restaurants that have a payment method of their own are still paid with theirs; the others will have none.' : '')
            + (d.payRequired ? ' Free uses and credit aside, cards cannot be mailed for a restaurant with no payment method; you can still print your own.' : '')}
          confirmLabel="Remove"
          danger
          busy={busy === 'remove'}
          onCancel={() => setRemoving(false)}
          onConfirm={() => void run('remove', async () => { setData(await api.delete<GroupBilling>('/billing/payment-method')); setRemoving(false) })}
        />
      )}
    </>
  )
}

/** Groups table rows without adding an element between tbody and tr. */
function FragmentRows({ children }: { children: React.ReactNode }) {
  return <>{children}</>
}

function ContactPanel({ contact, busy, onSave }: { contact: BillingContact; busy: boolean; onSave: (c: BillingContact) => void }) {
  const [c, setC] = useState(contact)
  useEffect(() => setC(contact), [contact])
  const set = (k: keyof BillingContact, v: string) => setC((x) => ({ ...x, [k]: v }))
  const submit = (e: FormEvent) => { e.preventDefault(); onSave(c) }
  return (
    <div className="panel">
      <h2>Where bills go</h2>
      <form onSubmit={submit} className="grid">
        <div className="grid grid-2">
          <Field label="Name on the bill" hint="Leave empty to use the investment group’s name.">
            <input value={c.name ?? ''} onChange={(e) => set('name', e.target.value)} maxLength={200} />
          </Field>
          <Field label="Email for bills" hint="Leave empty to send them to the group’s administrators.">
            <input type="email" value={c.email ?? ''} onChange={(e) => set('email', e.target.value)} maxLength={200} />
          </Field>
        </div>
        <div className="grid grid-4">
          <Field label="Mailing address (street)"><input value={c.street ?? ''} onChange={(e) => set('street', e.target.value)} maxLength={200} /></Field>
          <Field label="City"><input value={c.city ?? ''} onChange={(e) => set('city', e.target.value)} maxLength={100} /></Field>
          <Field label="State"><input value={c.state ?? ''} onChange={(e) => set('state', e.target.value)} maxLength={20} /></Field>
          <Field label="Zip"><input value={c.zip ?? ''} onChange={(e) => set('zip', e.target.value)} maxLength={20} /></Field>
        </div>
        <p className="muted small" style={{ margin: 0 }}>The mailing address is only used if printed statements are posted.</p>
        <div className="row-actions">
          <button type="submit" className="btn btn-primary" disabled={busy}>Save</button>
        </div>
      </form>
    </div>
  )
}
