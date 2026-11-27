import { useStoredState } from '../lib/hooks'

/** The manager's name under replies in the client's chat (`name` of take/reply/return/close): the account name
 * (Manager:Name) saved at login; the manager cannot edit it. */
export const SIGNATURE_KEY = 'manager-ui.signature'

export function useSignature(): [string, (v: string) => void] {
  return useStoredState<string>(SIGNATURE_KEY, '')
}

/** After login: the signature is the account name from the gateway (Manager:Name); an old hand-typed one is replaced. */
export function defaultSignature(name: string) {
  try {
    if (name) localStorage.setItem(SIGNATURE_KEY, JSON.stringify(name))
    else localStorage.removeItem(SIGNATURE_KEY)
  } catch { /* storage unavailable */ }
}
