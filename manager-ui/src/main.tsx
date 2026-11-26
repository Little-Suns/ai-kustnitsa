import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './ui/styles/fonts.css'
import './index.css'
import { initTheme } from './ui'
import { App } from './app/App'

initTheme()
createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>)
