import { lazy, Suspense, useEffect } from 'react'
import { Navigate, Route, Routes, useLocation } from 'react-router-dom'
import { isNewVersionReady } from './api/client'
import { flush, installTracking, track } from './api/tracker'
import { useAuth } from './auth/AuthContext'
import OldAddressBanner from './components/OldAddressBanner'
import { Spinner } from './components/ui'
import LoginPage from './pages/LoginPage'
import ContactPage from './public/ContactPage'
import ForgotPasswordPage from './public/ForgotPasswordPage'
import HomePage from './public/HomePage'
import PricesPage from './public/PricesPage'
import PrivacyPage from './public/PrivacyPage'
import SignUpPage from './public/SignUpPage'

const SignedInApp = lazy(() => import('./SignedInApp'))

/**
 * Logs each page the signed-in user opens (clicks and choices are picked up by installTracking), and loads a
 * freshly deployed version of the site at the next page change instead of carrying on with the old one.
 */
export function Tracking({ signedIn }: { signedIn: boolean }) {
  const location = useLocation()
  useEffect(() => installTracking(), [])
  useEffect(() => {
    if (signedIn) track('Page', undefined, undefined, location.pathname + location.search)
    if (isNewVersionReady()) {
      flush()
      window.location.reload()
    }
  }, [location.pathname, location.search, signedIn])
  return null
}

/** Where to go once signed in: the scanned card someone was sent to sign in for. Kept for this browser tab only. */
export const RETURN_TO = 'gf.returnTo'

/** A scanned card's address, opened by someone not signed in: remember it, sign in, then come straight back. */
function SignInFirst() {
  const location = useLocation()
  try {
    sessionStorage.setItem(RETURN_TO, location.pathname)
  } catch {
    // Without storage the person lands on their home page after signing in and can scan the card again.
  }
  return <Navigate to="/login" replace />
}

/** Pages anyone may read, signed in or not. */
const OPEN_TO_ALL = ['/prices', '/privacy', '/contact']

export default function App() {
  const { user, loading } = useAuth()
  const location = useLocation()
  if (loading) return <Spinner label="Starting…" />
  if (!user || OPEN_TO_ALL.includes(location.pathname)) {
    return (
      <>
        <OldAddressBanner />
        <Tracking signedIn={Boolean(user)} />
        <Routes>
          <Route path="/" element={<HomePage />} />
          <Route path="/prices" element={<PricesPage />} />
          <Route path="/privacy" element={<PrivacyPage />} />
          <Route path="/contact" element={<ContactPage />} />
          <Route path="/signup" element={<SignUpPage />} />
          <Route path="/forgot" element={<ForgotPasswordPage />} />
          <Route path="/login" element={<LoginPage />} />
          <Route path="/v/:code" element={<SignInFirst />} />
          {/* Any other address belongs to the site behind the sign-in. */}
          <Route path="*" element={<Navigate to="/login" replace />} />
        </Routes>
      </>
    )
  }
  return (
    <>
      <OldAddressBanner />
      <Suspense fallback={<Spinner label="Loading…" />}>
        <SignedInApp />
      </Suspense>
    </>
  )
}
