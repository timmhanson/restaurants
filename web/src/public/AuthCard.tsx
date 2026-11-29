import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import Brand from '../components/Brand'

/** The card in the middle of the dark blue page, for signing in, creating an account and a forgotten password. */
export default function AuthCard({ children, wide = false }: { children: ReactNode; wide?: boolean }) {
  return (
    <div className="login-wrap">
      <div className="login-card" style={wide ? { maxWidth: 440 } : undefined}>
        <Brand tagline />
        {children}
        <p className="muted small" style={{ margin: '1.25rem 0 0', textAlign: 'center' }}>
          <Link to="/">About Next One On Us</Link> · <Link to="/prices">Prices</Link> · <Link to="/contact">Contact us</Link>
        </p>
      </div>
    </div>
  )
}
