import { isAxiosError } from "axios";
import type { ApiErrorResponse } from "./types";

/** The only presentation boundary for HTTP, proxy, network and unknown errors. */
export function apiErrorText(error: unknown, { includeResponseDetails = true } = {}): string {
  if (!isAxiosError<ApiErrorResponse>(error)) return "Не удалось выполнить запрос. Попробуйте снова.";
  const response = includeResponseDetails ? error.response : undefined;
  const body = response?.data;
  const title = typeof body?.title === "string" && body.title.trim()
    ? body.title : error.response
      ? "Сервер не смог выполнить запрос. Попробуйте снова."
      : "Не удалось связаться с сервером. Проверьте соединение.";
  const requestId = response?.headers["x-request-id"] ?? body?.requestId
    ?? error.config?.headers?.get("X-Request-ID");
  return requestId ? `${title} Код запроса: ${requestId}` : title;
}
