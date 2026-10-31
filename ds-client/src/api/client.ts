import axios, { CanceledError } from "axios";
import type { CsrfTokenResponse } from "./generated";

export const apiClient = axios.create({
  baseURL: import.meta.env.VITE_API_BASE_URL || "/backend",
  headers: { Accept: "application/json" },
  withCredentials: true,
});

let sessionRequests = new AbortController();

/** Discard requests belonging to the previous identity, including pending CSRF exchanges. */
export function resetApiSession() {
  sessionRequests.abort();
  sessionRequests = new AbortController();
}

apiClient.interceptors.request.use(async (config) => {
  config.signal = config.signal
    ? AbortSignal.any([config.signal as AbortSignal, sessionRequests.signal])
    : sessionRequests.signal;
  // Each HTTP exchange, including the CSRF exchange, gets its own correlation ID.
  config.headers.set("X-Request-ID", crypto.randomUUID());
  if (!["get", "head", "options"].includes(config.method?.toLowerCase() ?? "get")) {
    // Fetch a fresh token so login/logout and another browser tab cannot leave
    // a cached token tied to the previous signed-in identity.
    const { data } = await apiClient.get<CsrfTokenResponse>("/api/auth/csrf", { signal: config.signal });
    if (!data.token) throw new Error("Сервер не выдал токен защиты запроса.");
    config.headers.set("X-CSRF-TOKEN", data.token);
  }
  return config;
});

apiClient.interceptors.response.use((response) => {
  if (response.config.signal?.aborted) throw new CanceledError();
  return response;
}, (error) => {
  if (error.config?.signal?.aborted) return Promise.reject(new CanceledError());
  if (error.response?.status === 401 && error.config?.url !== "/api/auth/login") {
    window.dispatchEvent(new Event("session-expired"));
  }
  return Promise.reject(error);
});
