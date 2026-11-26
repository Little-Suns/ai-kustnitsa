import { useStoredState } from '../lib/hooks'

/** The manager's name under replies in the client's chat (`name` of take/reply/return/close). Kept per browser. */
export const SIGNATURE_KEY = 'manager-ui.signature'

export function useSignature(): [string, (v: string) => void] {
  return useStoredState<string>(SIGNATURE_KEY, '')
}

/** After login: default the signature to the account name from the gateway (Manager:Name) unless one is set already. */
export function defaultSignature(name: string) {
  try {
    if (!localStorage.getItem(SIGNATURE_KEY) && name) localStorage.setItem(SIGNATURE_KEY, JSON.stringify(name))
  } catch { /* storage unavailable */ }
}
