import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { PublicClientApplication, EventType } from '@azure/msal-browser'
import type { AuthenticationResult } from '@azure/msal-browser'
import { MsalProvider } from '@azure/msal-react'
import './index.css'
import App from './App.tsx'
import { msalConfig } from './auth/authConfig'
import { ThemeProvider } from './theme/ThemeProvider'

const msalInstance = new PublicClientApplication(msalConfig)

await msalInstance.initialize()

// Default the active account to the first cached one, and keep it in sync after each login.
const cachedAccounts = msalInstance.getAllAccounts()
if (cachedAccounts.length > 0) {
  msalInstance.setActiveAccount(cachedAccounts[0])
}

msalInstance.addEventCallback((event) => {
  if (event.eventType === EventType.LOGIN_SUCCESS && event.payload) {
    const result = event.payload as AuthenticationResult
    msalInstance.setActiveAccount(result.account)
  }
})

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <MsalProvider instance={msalInstance}>
      <ThemeProvider>
        <App />
      </ThemeProvider>
    </MsalProvider>
  </StrictMode>,
)
