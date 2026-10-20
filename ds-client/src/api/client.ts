import axios from "axios";

export const apiClient = axios.create({
  baseURL: import.meta.env.VITE_API_BASE_URL || "/backend",
  headers: { Accept: "application/json" },
  withCredentials: true,
});

apiClient.interceptors.request.use(async (config) => {
  if (!["get", "head", "options"].includes(config.method?.toLowerCase() ?? "get")) {
    // Fetch a fresh token so login/logout and another browser tab cannot leave
    // a cached token tied to the previous signed-in identity.
    const { data } = await apiClient.get<{ token: string }>("/api/auth/csrf");
    config.headers.set("X-CSRF-TOKEN", data.token);
  }
  return config;
});

apiClient.interceptors.response.use((response) => response, (error) => {
  if (error.response?.status === 401 && error.config?.url !== "/api/auth/login") {
    window.dispatchEvent(new Event("session-expired"));
  }
  return Promise.reject(error);
});
