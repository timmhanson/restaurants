import type { ReactNode } from 'react'

export const PRODUCT = 'Next One On Us'
export const TAGLINE = 'Hospitality, postmarked.'
export const COMPANY = 'Granary Software, LLC'
export const COMPANY_URL = 'https://granarysoftware.com'

/** The mark: a coupon postcard with its stamp. */
export function LogoMark({ size = 30 }: { size?: number }) {
  return (
    <svg className="logo-mark" width={size} height={size} viewBox="0 0 32 32" aria-hidden="true">
      <rect width="32" height="32" rx="8" fill="#005daa" />
      <rect x="5.5" y="9" width="21" height="14" rx="2.5" fill="#fff" />
      <rect x="19.5" y="11.5" width="4.5" height="5.2" rx="0.9" fill="#f59e0b" />
      <rect x="8" y="12" width="8.5" height="1.7" rx="0.85" fill="#005daa" />
      <rect x="8" y="15.2" width="6" height="1.7" rx="0.85" fill="#9db9d6" />
      <rect x="8" y="18.4" width="10" height="1.7" rx="0.85" fill="#9db9d6" />
    </svg>
  )
}

/**
 * Whose product this is, in very small grey print under the name. It opens the company's site in a new tab, but is
 * meant to read as a line of print, not as something to press, so it carries none of a link's look.
 */
export function CompanyLine() {
  return (
    <a className="brand-company" href={COMPANY_URL} target="_blank" rel="noopener noreferrer" onClick={(e) => e.stopPropagation()}>
      A {COMPANY} company
    </a>
  )
}

/** The product's short line, under its name wherever the site introduces itself. */
export function Tagline() {
  return <span className="brand-tagline">{TAGLINE}</span>
}

/** The mark, the product's name and the company line. `children` adds something under them (who is signed in to what). */
export default function Brand({ onClick, children, size, tagline = false }: { onClick?: () => void; children?: ReactNode; size?: number; tagline?: boolean }) {
  return (
    <div className={`brand ${onClick ? '' : 'brand-static'}`} onClick={onClick}>
      <LogoMark size={size} />
      <div>
        <div className="brand-title">{PRODUCT}</div>
        {tagline && <Tagline />}
        <CompanyLine />
        {children}
      </div>
    </div>
  )
}
