import { useState, type FormEvent } from 'react'
import { Eye, EyeOff, Headset } from 'lucide-react'
import { Button, TextField } from '../../ui'
import { api, ApiError } from '../../api/client'
import { ErrorNote } from '../../components/parts'
import { defaultSignature } from '../../app/signature'
import { ThemeSwitch } from '../../app/ThemeSwitch'

export function LoginPage({ onSignedIn }: { onSignedIn: () => void }) {
  const [login, setLogin] = useState('manager')
  const [password, setPassword] = useState('')
  const [show, setShow] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (!login || !password) { setError('Введите логин и пароль'); return }
    setBusy(true); setError(null)
    try {
      const r = await api.login(login.trim(), password)
      defaultSignature(r.name)
      onSignedIn()
    } catch (err) {
      setError(err instanceof ApiError
        ? err.status === 401 ? 'Неверный логин или пароль'
          : err.status === 429 ? 'Слишком много попыток. Подождите минуту.'
            : err.status === 503 ? 'Вход не настроен на сервере (Manager:Password).'
              : err.message
        : String(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="h-dvh overflow-y-auto bg-shell text-fg font-sans flex flex-col items-center justify-center p-4 safe-t">
      <form onSubmit={submit} className="w-full max-w-sm rounded-island bg-island p-6 flex flex-col gap-4 shadow-xl" aria-labelledby="login-title">
        <div className="flex items-center gap-3">
          <span className="w-11 h-11 rounded-full bg-accent text-on-accent flex items-center justify-center shrink-0"><Headset size={22} /></span>
          <div className="min-w-0">
            <h1 id="login-title" className="text-title font-semibold">Кабинет менеджера</h1>
            <p className="text-meta text-fg-2">Обращения, переданные ИИ-консультантом</p>
          </div>
        </div>
        <label className="flex flex-col gap-1.5 text-meta text-fg-2">
          Логин
          <TextField value={login} onChange={setLogin} name="login" autoComplete="username" label="Логин" />
        </label>
        <label className="flex flex-col gap-1.5 text-meta text-fg-2">
          Пароль
          <TextField
            value={password} onChange={setPassword} name="password" type={show ? 'text' : 'password'} autoComplete="current-password"
            label="Пароль" autoFocus invalid={!!error}
            right={(
              <button type="button" onClick={() => setShow(!show)} className="text-fg-3 hover:text-fg p-1 -mr-1 rounded-xs" aria-label={show ? 'Скрыть пароль' : 'Показать пароль'}>
                {show ? <EyeOff size={18} /> : <Eye size={18} />}
              </button>
            )}
          />
        </label>
        <ErrorNote>{error}</ErrorNote>
        <Button type="submit" size="lg" disabled={busy} className="w-full disabled:opacity-60">{busy ? 'Входим…' : 'Войти'}</Button>
      </form>
      <div className="mt-4"><ThemeSwitch /></div>
    </div>
  )
}
