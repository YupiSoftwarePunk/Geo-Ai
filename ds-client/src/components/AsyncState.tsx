import type { ReactNode } from "react";

export function LoadingState({ children = "Загрузка…" }: { children?: ReactNode }) {
  return <p role="status" aria-live="polite" className="p-3">{children}</p>;
}

export function EmptyState({ children = "Пока нет данных." }: { children?: ReactNode }) {
  return <div className="p-3 text-sm text-(--muted)">{children}</div>;
}

export function ErrorState({ message, onRetry, disabled = false }: {
  message: string; onRetry?: () => void; disabled?: boolean;
}) {
  return <div role="alert" className="p-3 text-sm text-red-700">
    {message}{onRetry && <button type="button" disabled={disabled} onClick={onRetry}
      className="ml-2 underline disabled:opacity-50">Повторить</button>}
  </div>;
}
