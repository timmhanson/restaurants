import type { ReactNode } from 'react'

/** A screenshot set in the outline of a browser window, with the part of the site it shows in the address bar. */
export function BrowserFrame({ at, children }: { at: string; children: ReactNode }) {
  return (
    <div className="mk-frame">
      <div className="mk-frame-bar" aria-hidden="true">
        <i /><i /><i />
        <span>nextoneonus.com · {at}</span>
      </div>
      <div className="mk-frame-shot">{children}</div>
    </div>
  )
}
