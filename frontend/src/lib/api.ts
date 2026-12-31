import axios from 'axios'
import { auth, type AuthUser } from './auth'
import { connection, GATEWAY_DOWN } from './connection'

const baseURL = import.meta.env.VITE_API_URL ?? 'http://localhost:5105/api'

export const api = axios.create({ baseURL })

/** A server that accepts the connection but never answers left screens on "Loading…" with no
    message (QA bug 19). Past this, the call fails and the connection banner takes over. Uploads and
    file downloads are exempt: they can legitimately take longer. */
export const REQUEST_TIMEOUT_MS = 20_000

// Attach the bearer token to every request, and a timeout to ordinary calls.
api.interceptors.request.use((config) => {
  const token = auth.getAccessToken()
  if (token) config.headers.Authorization = `Bearer ${token}`
  const transfer = config.data instanceof FormData || config.responseType === 'blob' || config.responseType === 'arraybuffer'
  if (!config.timeout && !transfer) config.timeout = REQUEST_TIMEOUT_MS
  return config
})

/* Only 401 ends the session. 403 means "you are signed in and this particular call is not
   yours" — it says nothing about the token. Treating it as a logout meant any optional,
   permission-gated fetch on a shared screen threw the user back to the login page: an
   Employee opening the app fetched the classification catalogue, got a 403, and was signed
   out before the dashboard finished rendering. Callers handle their own 403s. */
api.interceptors.response.use(
  (r) => {
    connection.set(false)
    return r
  },
  (error) => {
    // Cancelled requests say nothing about the server.
    if (!axios.isCancel(error)) {
      const status: number | undefined = error.response?.status
      connection.set(status === undefined || GATEWAY_DOWN.has(status))
    }
    // The server refuses everything but the change while the password is one an administrator set.
    if (error.response?.status === 403 && error.response?.data?.error === 'password_change_required'
        && window.location.pathname !== '/change-password') {
      window.location.replace('/change-password')
    }
    if (error.response?.status === 401 && auth.isAuthenticated()) {
      auth.clear()
      window.location.replace('/login')
    }
    return Promise.reject(error)
  },
)

export interface AuthResponse {
  accessToken: string
  refreshToken: string
  expiresAt: string
  user: AuthUser
}

export async function login(email: string, password: string): Promise<AuthResponse> {
  const { data } = await api.post<AuthResponse>('/auth/login', { email, password })
  auth.setSession(data.accessToken, data.refreshToken, data.user, data.expiresAt)
  return data
}
