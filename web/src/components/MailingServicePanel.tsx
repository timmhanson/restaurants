import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { MailingSetup, MailService, MailServiceAccount, ServiceTestResult, SiteKeyInfo } from '../api/types'
import PostGridSitePanel from './PostGridSitePanel'
import SiteKeyBlock from './SiteKeyBlock'
import { Alert, Badge, Confirm, Field, Spinner, fmtDateTime } from './ui'

const money = (cents: number) => `$${(cents / 100).toFixed(2)}`
const cards = (n: number) => `${n} card${n === 1 ? '' : 's'}`
const keyInfo = (a: MailServiceAccount): SiteKeyInfo => ({ configured: a.configured, source: a.source, keyEnding: a.ending, test: a.test, savedAt: a.savedAt, savedBy: a.savedBy })
const hasAccount = (s: MailService) => s.test.configured || s.live.configured

/**
 * Mailing on Connected Systems: which company prints and mails the cards (PostGrid, Lob or Click2Mail), chosen from
 * a list, and the site's accounts with each. Only the System Administrator sees any of this: investment groups see
 * "mailed for you" whichever company it is. A card stays with the company that mailed it, so a company's account is
 * needed until it has no cards left to hear about.
 */
export default function MailingServicePanel({ onChanged }: { onChanged?: () => void }) {
  const [setup, setSetup] = useState<MailingSetup | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [asking, setAsking] = useState<MailService | null>(null)
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)

  const load = useCallback(() => {
    api.get<MailingSetup>('/system/mailing').then(setSetup).catch((e) => setError((e as Error).message))
  }, [])
  useEffect(load, [load])

  const took = (next: MailingSetup) => { setSetup(next); onChanged?.() }
  const choose = async () => {
    if (!asking) return
    setBusy(true)
    setError(null)
    try {
      took(await api.put<MailingSetup>('/system/mailing/service', { service: asking.key }))
      setSaved(true)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
      setAsking(null)
    }
  }

  const chosen = setup?.services.find((s) => s.key === setup.service)
  const lob = setup?.services.find((s) => s.key === 'lob')
  const click2Mail = setup?.services.find((s) => s.key === 'click2mail')
  const others = setup?.services.filter((s) => s.key !== setup.service && s.cardsWithIt > 0) ?? []

  return (
    <>
      <div className="panel">
        <h2>Mailing service</h2>
        {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
        {!setup || !chosen ? (
          !error && <Spinner />
        ) : (
          <>
            <p className="muted">
              The company that prints and mails every investment group’s cards, on this site’s own account with it. Groups see “Mailed for you”; they never see
              the company’s name. Changing it applies to cards sent from then on: a card already sent stays with the company that has it.
            </p>
            <div className="grid" style={{ maxWidth: 560 }}>
              <Field label="Cards are printed and mailed by" hint="A company can be chosen once its key or account is entered below.">
                <select
                  value={setup.service}
                  disabled={busy}
                  onChange={(e) => { setSaved(false); setAsking(setup.services.find((s) => s.key === e.target.value) ?? null) }}
                >
                  {setup.services.map((s) => (
                    <option key={s.key} value={s.key} disabled={s.key !== setup.service && !hasAccount(s)}>
                      {s.name}{s.key !== setup.service && !hasAccount(s) ? ` (enter its ${s.keyLogin ? 'key' : 'account'} first)` : ''}
                    </option>
                  ))}
                </select>
              </Field>
            </div>
            {saved && <p role="status" style={{ margin: '0.5rem 0 0' }}><Badge kind="ok">Saved.</Badge></p>}
            <dl className="kv" style={{ marginTop: '0.75rem' }}>
              <dt>How</dt>
              <dd>{chosen.about} Its card is {chosen.cardSize}.</dd>
              <dt>Accounts</dt>
              <dd>
                {chosen.test.configured ? <Badge kind="ok">test mailing ready</Badge> : <Badge kind="warn">no test account</Badge>}{' '}
                {chosen.live.configured ? <Badge kind="ok">real mailing ready</Badge> : <Badge kind="warn">no account for real mailing</Badge>}
              </dd>
              <dt>Cost per card</dt>
              <dd>
                Billing has {money(setup.costCents)} as what the site pays for a card. Check it against {chosen.name}’s price on{' '}
                <Link to="/system-billing">Billing</Link> whenever the company changes; what groups pay does not change by itself.
              </dd>
              <dt>Cards sent</dt>
              <dd>
                <Link to="/mailing-history">Mailing History</Link> lists every card sent to be mailed: the group, the restaurant, the customer, where it
                stands and which company has it.
              </dd>
            </dl>
            {!chosen.live.configured && (
              <Alert kind="warn">
                {chosen.name} has no {chosen.keyLogin ? 'live key' : 'account for real mailing'}, so groups set to real mailing cannot have cards mailed. Enter it below.
              </Alert>
            )}
            {setup.heldUp > 0 && (
              <Alert kind="warn">
                {cards(setup.heldUp)} {setup.heldUp === 1 ? 'is' : 'are'} held up at a mail house and will not be mailed until it is put right: look at{' '}
                {setup.heldUp === 1 ? 'it' : 'them'} in that company’s own website.
              </Alert>
            )}
            {setup.customBacksToCheck.length > 0 && (
              <Alert kind="warn">
                {chosen.name} prints the address in a different place. The card back that {setup.customBacksToCheck.length === 1 ? 'this group' : 'these groups'} laid
                out has something there, which the address would cover: {setup.customBacksToCheck.join(', ')}. Open the group with Impersonate, then Card design,
                where the area is shaded, and move what is in the way.
              </Alert>
            )}
            {others.length > 0 && (
              <p className="muted" style={{ marginBottom: 0 }}>
                Still out with another company: {others.map((s) => `${cards(s.cardsWithIt)} with ${s.name}`).join(', ')}. Keep its account entered until they are
                delivered, so their status can still be checked.
              </p>
            )}
          </>
        )}
      </div>

      <PostGridSitePanel onChanged={() => { load(); onChanged?.() }} inUse={setup ? setup.service === 'postgrid' : undefined} />

      {lob && (
        <div className="panel">
          <h2>Lob (printing and mailing cards) {setup?.service === 'lob' && <Badge kind="accent">in use</Badge>}</h2>
          <p className="muted">
            Lob gives you two <strong>secret API keys</strong> (Settings, API Keys): a test key and a live key. Enter both. This site draws each side of the
            card as a finished file and sends it; Lob prints the guest’s address, the postage and the barcode in the bottom right of the back, which is wider
            than PostGrid’s area, so the standard backs are arranged in a narrower column for it. With the test key nothing is printed, mailed or charged, and
            Lob makes a proof of each card. A printed bill is posted through Lob only when it is short enough for Lob to take.
          </p>
          <h4 style={{ margin: '0.75rem 0 0.25rem' }}>Test key</h4>
          <SiteKeyBlock
            info={keyInfo(lob.test)}
            label="Lob test key (begins test_)"
            hint="Used for anything set to test mailing: nothing is printed, mailed or charged. Stored encrypted and never shown again."
            testNote="Test key: cards sent with it are not printed, mailed or charged, and nothing is billed to groups. Lob makes a proof of each one."
            liveNote="This is a live key. Enter it under Live key instead."
            onSave={async (k) => {
              if (!/^test_/i.test(k.trim())) throw new Error('That is not a test key: Lob’s test keys begin test_. Enter a live key under Live key below.')
              took(await api.put<MailingSetup>('/system/mailing/lob/key', { apiKey: k }))
            }}
            onTest={() => api.post<ServiceTestResult>('/system/mailing/lob/test?mode=test')}
            onRemove={async () => took(await api.delete<MailingSetup>('/system/mailing/lob?mode=test'))}
            removeTitle="Remove the Lob test key?"
            removeMessage="While Lob is the mailing service, restaurants set to test mailing will not be able to send test orders until a test key is entered again. Real mailing is not affected."
            onError={setError}
          />
          <h4 style={{ margin: '1rem 0 0.25rem' }}>Live key</h4>
          <SiteKeyBlock
            info={keyInfo(lob.live)}
            label="Lob live key (begins live_)"
            hint="Used for anything set to real mailing: cards are printed, mailed and charged to your Lob account. Stored encrypted and never shown again."
            testNote="This is a test key. Enter it under Test key instead."
            liveNote="Live key: cards sent with it are printed, mailed and charged to this Lob account, then billed to each group."
            onSave={async (k) => {
              if (/^test_/i.test(k.trim())) throw new Error('That is a test key. Enter it under Test key above; the live key begins live_.')
              took(await api.put<MailingSetup>('/system/mailing/lob/key', { apiKey: k }))
            }}
            onTest={() => api.post<ServiceTestResult>('/system/mailing/lob/test?mode=live')}
            onRemove={async () => took(await api.delete<MailingSetup>('/system/mailing/lob?mode=live'))}
            removeTitle="Remove the Lob live key?"
            removeMessage="While Lob is the mailing service, no group will be able to have cards mailed until a key is entered again; they can still print their own. Cards Lob already has are not affected, but their status can no longer be checked. Nothing is changed at Lob."
            onError={setError}
          />
          <p style={{ marginBottom: 0 }}>{cards(lob.cardsMailed)} mailed by Lob{lob.cardsWithIt > 0 ? `, ${lob.cardsWithIt} still on the way` : ''}.</p>
        </div>
      )}

      {click2Mail && setup && (
        <div className="panel">
          <h2>Click2Mail (printing and mailing cards) {setup.service === 'click2mail' && <Badge kind="accent">in use</Badge>}</h2>
          <p className="muted">
            Click2Mail is signed in to with a <strong>user name and password</strong>, not a key, and has two separate sites: its staging site, where nothing
            is printed or mailed, and its real one. Each needs its own account, opened at Click2Mail with access for other programs (its “API”) switched on.
            This site draws both sides of the card as one finished file and sends it. Click2Mail’s card is 6 x 4.25 inches, a quarter of an inch taller than
            the others, and it prints the address in the bottom right of the back with a strip along the bottom, so the standard backs are arranged in a
            narrower column for it. Send a test card and look at Click2Mail’s proof before switching real mailing to it.
          </p>
          <ul className="muted" style={{ marginTop: 0, paddingLeft: '1.2rem' }}>
            <li>A card can be cancelled after it is sent only on an account that pays by invoice; with prepaid credit it cannot.</li>
            <li>With prepaid credit, a card is refused when the balance is too low. Testing the connection shows the balance.</li>
            <li>Printed bills cannot be posted through Click2Mail. Bills are still emailed.</li>
          </ul>
          <h4 style={{ margin: '0.75rem 0 0.25rem' }}>Staging account (test mailing)</h4>
          <LoginBlock service={click2Mail} live={false} payWithChoices={setup.payWithChoices} onChanged={took} onError={setError} />
          <h4 style={{ margin: '1rem 0 0.25rem' }}>Account for real mailing</h4>
          <LoginBlock service={click2Mail} live payWithChoices={setup.payWithChoices} onChanged={took} onError={setError} />
          <p style={{ marginBottom: 0 }}>{cards(click2Mail.cardsMailed)} mailed by Click2Mail{click2Mail.cardsWithIt > 0 ? `, ${click2Mail.cardsWithIt} still on the way` : ''}.</p>
        </div>
      )}

      {asking && setup && chosen && (
        <Confirm
          title={`Have cards printed and mailed by ${asking.name}?`}
          message={
            `From now on every investment group’s cards go to ${asking.name} instead of ${chosen.name}. Cards already sent stay with the company that has them.`
            + (asking.narrowBack !== chosen.narrowBack || asking.key === 'click2mail' || chosen.key === 'click2mail' ? ` ${asking.name} prints the address in a different place, so the standard card backs are rearranged to fit; a back a group laid out itself is not, and is listed here if something is in the way.` : '')
            + (!asking.live.configured ? ` ${asking.name} has no ${asking.keyLogin ? 'live key' : 'account for real mailing'} yet, so only test mailing will work.` : '')
            + ` Billing has ${money(setup.costCents)} as what the site pays for a card: check it against ${asking.name}’s price.`
          }
          confirmLabel={`Use ${asking.name}`}
          busy={busy}
          onConfirm={() => void choose()}
          onCancel={() => setAsking(null)}
        />
      )}
    </>
  )
}

/**
 * One of a service's two accounts where it signs in with a user name and a password (Click2Mail). The password is
 * never shown again; only the last four characters of the user name are, to tell one account from another.
 */
function LoginBlock({ service, live, payWithChoices, onChanged, onError }: {
  service: MailService
  live: boolean
  payWithChoices: string[]
  onChanged: (next: MailingSetup) => void
  onError: (message: string | null) => void
}) {
  const info = live ? service.live : service.test
  const mode = live ? 'live' : 'test'
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [payWith, setPayWith] = useState(info.payWith ?? payWithChoices[0] ?? '')
  const [entering, setEntering] = useState(false)
  const [removing, setRemoving] = useState(false)
  const [test, setTest] = useState<ServiceTestResult | null>(null)
  const [busy, setBusy] = useState<'save' | 'test' | 'remove' | null>(null)

  const run = async (what: 'save' | 'test' | 'remove', work: () => Promise<void>) => {
    setBusy(what)
    onError(null)
    try {
      await work()
    } catch (e) {
      onError((e as Error).message)
    } finally {
      setBusy(null)
      setRemoving(false)
    }
  }
  const check = () => api.post<ServiceTestResult>(`/system/mailing/${service.key}/test?mode=${mode}`)
  const save = (e: FormEvent) => {
    e.preventDefault()
    void run('save', async () => {
      setTest(null)
      onChanged(await api.put<MailingSetup>(`/system/mailing/${service.key}/login`, { mode, username, password, payWith }))
      setUsername('')
      setPassword('')
      setEntering(false)
      setTest(await check())
    })
  }

  return (
    <>
      {test && <Alert kind={test.ok ? 'success' : 'error'} onClose={() => setTest(null)}>{test.message}</Alert>}
      {info.configured ? (
        <dl className="kv">
          <dt>Account</dt>
          <dd>
            <Badge kind="ok">connected</Badge> user name ending in <code>{info.ending}</code>{' '}
            {live ? <Badge kind="accent">real mailing</Badge> : <Badge kind="warn">staging</Badge>}
          </dd>
          <dt>Mode</dt>
          <dd>
            {live
              ? `Cards sent with it are printed, mailed and charged to this ${service.name} account, then billed to each group.`
              : `Cards sent with it are not printed or mailed, and nothing is billed to groups. ${service.name} makes a proof of each one.`}
          </dd>
          <dt>Paid by</dt>
          <dd>{info.payWith === 'Invoice' ? 'Invoice: the company bills you afterwards.' : 'Prepaid credit on the account.'}</dd>
          <dt>Entered</dt>
          <dd>{`${info.savedAt ? fmtDateTime(info.savedAt) : ''}${info.savedBy ? ` by ${info.savedBy}` : ''}`}</dd>
        </dl>
      ) : (
        <p><Badge kind="neutral">not set up</Badge></p>
      )}
      {entering || !info.configured ? (
        <form onSubmit={save} className="grid" style={{ maxWidth: 560, marginTop: '0.75rem' }}>
          <Field label={`${service.name} user name${live ? '' : ' (staging site)'}`}>
            <input type="text" value={username} onChange={(e) => setUsername(e.target.value)} autoComplete="off" autoCapitalize="none" spellCheck={false} required maxLength={200} />
          </Field>
          <Field label="Password" hint="Stored encrypted and never shown again.">
            <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" spellCheck={false} required maxLength={300} />
          </Field>
          <Field label="How the account pays for each card" hint="Card and bank numbers are never sent from this site, so the account must hold prepaid credit or be billed by invoice.">
            <select value={payWith} onChange={(e) => setPayWith(e.target.value)}>
              {payWithChoices.map((p) => <option key={p} value={p}>{p === 'Invoice' ? 'Invoice (the company bills you afterwards)' : 'Prepaid credit on the account'}</option>)}
            </select>
          </Field>
          <div className="row-actions">
            {entering && <button type="button" className="btn" onClick={() => { setEntering(false); setUsername(''); setPassword('') }} disabled={busy !== null}>Cancel</button>}
            <button type="submit" className="btn btn-primary" disabled={busy !== null || !username.trim() || !password}>{busy === 'save' ? 'Checking…' : 'Save and test'}</button>
          </div>
        </form>
      ) : (
        <div className="row-actions" style={{ marginTop: '0.75rem' }}>
          <button type="button" className="btn btn-primary" onClick={() => void run('test', async () => { setTest(null); setTest(await check()) })} disabled={busy !== null}>
            {busy === 'test' ? 'Testing…' : 'Test connection'}
          </button>
          <button type="button" className="btn" onClick={() => setEntering(true)} disabled={busy !== null}>Replace account</button>
          <button type="button" className="btn btn-danger" onClick={() => setRemoving(true)} disabled={busy !== null}>Remove</button>
        </div>
      )}
      {removing && (
        <Confirm
          title={`Remove the ${service.name} ${live ? 'account for real mailing' : 'staging account'}?`}
          message={live
            ? `While ${service.name} is the mailing service, no group will be able to have cards mailed until an account is entered again; they can still print their own. Cards ${service.name} already has are not affected, but their status can no longer be checked. Nothing is changed at ${service.name}.`
            : `While ${service.name} is the mailing service, restaurants set to test mailing will not be able to send test orders until a staging account is entered again. Real mailing is not affected.`}
          confirmLabel="Remove"
          danger
          busy={busy === 'remove'}
          onConfirm={() => void run('remove', async () => onChanged(await api.delete<MailingSetup>(`/system/mailing/${service.key}?mode=${mode}`)))}
          onCancel={() => setRemoving(false)}
        />
      )}
    </>
  )
}
