import { useLocation } from 'react-router-dom'

const NEW_HOME = 'https://nextoneonus.com'

/**
 * Shown across the top of every page to someone who came by the site's first address (…azurewebsites.net): the site
 * lives at NextOneOnUs.com now, with a button that goes to the same page there. The old address keeps working, for
 * cards already printed with it; signing in is asked for once more at the new one.
 */
export default function OldAddressBanner() {
  const location = useLocation()
  if (typeof window === 'undefined' || !window.location.hostname.toLowerCase().endsWith('.azurewebsites.net')) return null
  // A scanned card's page goes straight across; so does every other page, by the same path.
  const there = NEW_HOME + location.pathname + location.search
  return (
    <div className="old-address" role="status">
      <div>
        <strong>We have moved to NextOneOnUs.com.</strong>
        <span>This old address still works for now, but please use the new one and update your bookmark. You will sign in once more there.</span>
      </div>
      <a className="btn" href={there}>Go to NextOneOnUs.com</a>
    </div>
  )
}
