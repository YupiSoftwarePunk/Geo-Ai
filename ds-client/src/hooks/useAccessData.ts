import { useEffect, useState } from "react";
import { apiErrorText } from "../api";

export function useAccessData<T>(read: (signal: AbortSignal) => Promise<T>) {
  const [result, setResult] = useState<{ data?: T; error?: string }>({});
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void read(signal).then(data => {
      if (!controller.signal.aborted) setResult({ data });
    }).catch(error => {
      if (!controller.signal.aborted) setResult({ error: apiErrorText(error) });
    });
    return () => controller.abort();
  }, [read, attempt]);
  return { ...result, reload: () => { setResult({}); setAttempt(value => value + 1); } };
}
