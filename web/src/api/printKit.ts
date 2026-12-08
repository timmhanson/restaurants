import { useCallback, useEffect, useState } from 'react'
import { api } from './client'
import type { PrintKit } from './types'

/**
 * What draws a card laid out in the card designer when it is printed in the restaurant (the pictures, the ink colour,
 * what each field prints for each restaurant). Asked for only when the group's card is laid out that way.
 */
export function usePrintKit(wanted: boolean) {
  const [kit, setKit] = useState<PrintKit | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [again, setAgain] = useState(0)
  useEffect(() => {
    if (!wanted) return
    let live = true
    api.get<PrintKit>('/print-layout').then((k) => { if (live) { setKit(k); setError(null) } }).catch((e) => { if (live) setError((e as Error).message) })
    return () => { live = false }
  }, [wanted, again])
  const reload = useCallback(() => setAgain((n) => n + 1), [])
  return { kit, error, reload }
}
