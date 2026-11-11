import { isAxiosError } from "axios";
import { apiClient } from "./client";
import type { DocumentSource } from "./types";

const guid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const hash = /^[0-9a-f]{64}$/i;

export function documentDownload(source: DocumentSource) {
  if (!guid.test(source.documentId) || typeof source.downloadUrl !== "string") return { state: "invalid" } as const;
  const path = `/api/documents/${source.documentId}/download`;
  const backend = (apiClient.defaults.baseURL ?? "").replace(/\/$/, "");
  const supplied = source.downloadUrl;
  const route = supplied.split("?")[0];
  // The deployed proxy removes its public prefix. A backend PathBase equal to
  // that prefix is also valid, and is applied once by the shared client.
  if (supplied.includes("#") || (route !== path && route !== backend + path)) return { state: "invalid" } as const;
  const query = supplied.slice(route.length);
  const params = new URLSearchParams(query);
  const contentHash = params.get("contentHash");
  const extractionKey = params.get("extractionKey");
  const versioned = !!contentHash && hash.test(contentHash) &&
    (extractionKey === "none" || !!extractionKey && hash.test(extractionKey)) &&
    params.getAll("contentHash").length === 1 && params.getAll("extractionKey").length === 1 && params.size === 2;
  if (query && !versioned) return { state: "invalid" } as const;
  if (source.fragments?.some(fragment => !versioned || fragment.contentHash !== contentHash ||
    (fragment.extractionKey ?? "none") !== extractionKey)) return { state: "conflict" } as const;
  return { state: "available", path: path + query, versioned } as const;
}

export async function fetchDocument(path: string, signal: AbortSignal) {
  const response = await apiClient.get<Blob>(path, {
    signal,
    adapter: "fetch",
    fetchOptions: { cache: "no-store", redirect: "error" },
    headers: { Accept: "application/octet-stream" },
    responseType: "blob",
  });
  if (response.status !== 200 || response.headers["content-type"] !== "application/octet-stream" ||
    !/^attachment\b/i.test(String(response.headers["content-disposition"]))) {
    throw new Error("Unexpected document download response");
  }
  return response.data;
}

export function documentDownloadError(error: unknown, versioned: boolean) {
  if (isAxiosError(error)) {
    switch (error.response?.status) {
      case 403: return "Доступ к файлу закрыт или отозван.";
      case 404: return versioned
        ? "Файл недоступен. Доступ мог быть отозван или версия файла могла измениться."
        : "Файл недоступен. Доступ мог быть отозван или файл мог измениться.";
      case 413: return "Размер файла превышает допустимый для скачивания.";
      case 503: return "Хранилище временно недоступно.";
    }
  }
  return "Не удалось скачать файл через сервер.";
}
