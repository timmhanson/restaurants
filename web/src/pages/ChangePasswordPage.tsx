import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { api } from '../api/client'
import type { LoginResponse } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { Alert, Field } from '../components/ui'

/**
 * Changing your own password: the current password and a new one, nothing emailed.
 * Used both for the regular "Change my password" page and the forced change after an administrator set one.
 */
export default function ChangePasswordPage({ forced = false }: { forced?: boolean }) {
  const { applyLogin, logout, user } = useAuth()
  const nav = useNavigate()
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [confirm, setConfirm] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [done, setDone] = useState(false)
  const [busy, setBusy] = useState(false)

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)
    setDone(false)
    if (next.length < 8) return setError('The new password must be at least 8 characters.')
    if (next !== confirm) return setError('The new passwords do not match.')
    setBusy(true)
    try {
      const res = await api.post<LoginResponse>('/auth/change-password', { currentPassword: current, newPassword: next })
      applyLogin(res)
      setDone(true)
      setCurrent('')
      setNext('')
      setConfirm('')
      if (forced) nav('/', { replace: true })
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  const body = (
    <div className="grid" style={{ maxWidth: 460 }}>
      {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
      {done && <Alert kind="success">Your password has been changed.</Alert>}

      <form onSubmit={submit} className="panel grid" style={{ marginBottom: 0 }}>
        <Field label={forced ? 'The password you were given' : 'Current password'}>
          <input type="password" value={current} onChange={(e) => setCurrent(e.target.value)} autoComplete="current-password" required autoFocus />
        </Field>
        <Field label="New password" hint="At least 8 characters.">
          <input type="password" value={next} onChange={(e) => setNext(e.target.value)} autoComplete="new-password" required minLength={8} />
        </Field>
        <Field label="Confirm new password">
          <input type="password" value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="new-password" required />
        </Field>
        <div className="actions" style={{ justifyContent: 'flex-start', marginTop: 0 }}>
          <button className="btn btn-primary" type="submit" disabled={busy}>
            {busy ? 'Saving…' : 'Change password'}
          </button>
        </div>
      </form>
    </div>
  )

  if (forced) {
    return (
      <div className="login-wrap">
        <div className="login-card" style={{ maxWidth: 520 }}>
          <div className="page-head" style={{ marginBottom: '0.5rem' }}>
            <h1 style={{ margin: 0 }}>Choose a new password</h1>
            <span className="grow" />
            <button className="btn" type="button" onClick={logout}>
              Sign out
            </button>
          </div>
          <p className="muted">
            Hi {user?.displayName}. Your password was set by an administrator, so you need to pick a new one before continuing. Not you, or want
            to use a different login? Choose <strong>Sign out</strong>.
          </p>
          {body}
        </div>
      </div>
    )
  }
  return (
    <>
      <div className="page-head">
        <h1>Change my password</h1>
      </div>
      {body}
    </>
  )
}
