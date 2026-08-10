import type { Configuration, PopupRequest, RedirectRequest } from '@azure/msal-browser'
import { LogLevel } from '@azure/msal-browser'

/**
 * Entra ID (Azure AD) configuration for the browser client.
 *
 * The Durable Agent API validates Entra JWTs (see `Entra:Authority` / `Entra:Audience` on the API),
 * so the browser performs an OAuth2 Authorization Code + PKCE flow via MSAL and calls the API with
 * the resulting access token. No secrets live in the browser — PKCE replaces the client secret.
 *
 * Required Vite env vars (set in `.env.local`, see `.env.example`):
 *   VITE_ENTRA_CLIENT_ID  — the SPA app registration (client) id
 *   VITE_ENTRA_TENANT_ID  — the Entra tenant id (or "common" / "organizations")
 *   VITE_API_SCOPE        — the API's exposed scope, e.g. api://<api-app-id>/access_as_user
 *   VITE_API_BASE_URL     — the Durable Agent API base URL (defaults to http://localhost:5000)
 */

const clientId = import.meta.env.VITE_ENTRA_CLIENT_ID?.trim() ?? ''
const tenantId = import.meta.env.VITE_ENTRA_TENANT_ID?.trim() || 'common'
const apiScope = import.meta.env.VITE_API_SCOPE?.trim() ?? ''

export const apiBaseUrl = import.meta.env.VITE_API_BASE_URL?.trim() || 'http://localhost:5000'

/** True when the SPA app registration + API scope have been configured. */
export const isAuthConfigured = clientId.length > 0 && apiScope.length > 0

export const msalConfig: Configuration = {
  auth: {
    clientId,
    authority: `https://login.microsoftonline.com/${tenantId}`,
    redirectUri: window.location.origin,
    postLogoutRedirectUri: window.location.origin,
  },
  cache: {
    // Session storage keeps tokens scoped to the tab and clears on close — safer than localStorage
    // for access tokens in the browser.
    cacheLocation: 'sessionStorage',
  },
  system: {
    loggerOptions: {
      logLevel: LogLevel.Warning,
      loggerCallback: (level, message, containsPii) => {
        if (containsPii) {
          return
        }
        if (level === LogLevel.Error) {
          console.error(message)
        } else if (level === LogLevel.Warning) {
          console.warn(message)
        }
      },
    },
  },
}

/** Scopes requested at sign-in (identity only; the API token is acquired on demand). */
export const loginRequest: PopupRequest & RedirectRequest = {
  scopes: ['openid', 'profile', 'email'],
}

/** The scope set required to call the Durable Agent API. */
export const apiRequest = {
  scopes: apiScope ? [apiScope] : [],
}
