import { isAxiosError } from "axios";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { apiErrorText } from "../api";
import type { ApiErrorResponse } from "../api/generated";
import type { useAccessData } from "../hooks/useAccessData";
import { EmptyState, ErrorState, LoadingState } from "./AsyncState";

export function AccessData<T>({ state, children }: {
  state: ReturnType<typeof useAccessData<T>>;
  children: (data: T) => ReactNode;
}) {
  if (state.error) return <ErrorState message={state.error} onRetry={state.reload} />;
  return state.data === undefined ? <LoadingState /> : children(state.data);
}

export function AccessForm<T, Draft>({ initial, toDraft, save, reload, onSaved, children }: {
  initial: T;
  toDraft: (value: T) => Draft;
  save: (draft: Draft, saved: T, signal: AbortSignal) => Promise<T>;
  reload: () => void;
  onSaved?: (value: T) => void;
  children: (draft: Draft, setDraft: (draft: Draft) => void, saved: T) => ReactNode;
}) {
  const [saved, setSaved] = useState(initial);
  const [draft, setDraft] = useState(() => toDraft(initial));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [conflict, setConflict] = useState(false);
  const [confirmed, setConfirmed] = useState(false);
  const request = useRef<AbortController | null>(null);
  useEffect(() => () => request.current?.abort(), []);

  return <form className="grid gap-3" aria-busy={busy} onSubmit={async event => {
    event.preventDefault();
    if (request.current || conflict) return;
    const controller = new AbortController();
    request.current = controller;
    setBusy(true);
    setError("");
    setConfirmed(false);
    try {
      const result = await save(draft, saved, controller.signal);
      if (controller.signal.aborted) return;
      setSaved(result);
      setDraft(toDraft(result));
      setConfirmed(true);
      onSaved?.(result);
    } catch (error) {
      if (controller.signal.aborted) return;
      setError(apiErrorText(error));
      setConflict(isAxiosError<ApiErrorResponse>(error) && error.response?.status === 409 &&
        error.response.data?.code === "conflict");
    } finally {
      request.current = null;
      if (!controller.signal.aborted) setBusy(false);
    }
  }}>
    <fieldset disabled={busy} className="grid min-w-0 gap-3">
      {children(draft, value => { setDraft(value); setConfirmed(false); }, saved)}
      <button type="submit" disabled={conflict} className="primary-button justify-self-start disabled:opacity-50">Сохранить</button>
    </fieldset>
    {busy && <LoadingState>Сохранение…</LoadingState>}
    {error && <ErrorState message={error} />}
    {conflict && <p className="text-sm">Перед повторным сохранением загрузите текущие назначения или роль.</p>}
    {error && <button type="button" className="justify-self-start underline" onClick={reload}>Загрузить сохранённое состояние</button>}
    {confirmed && <p role="status" className="text-sm">Изменения сохранены.</p>}
  </form>;
}

export function DirectorySearch({ label, onSearch }: { label: string; onSearch: (value: string) => void }) {
  const [value, setValue] = useState("");
  return <form className="flex flex-wrap items-end gap-2" onSubmit={event => {
    event.preventDefault();
    onSearch(value.trim());
  }}>
    <label className="grid min-w-0 grow gap-1 text-sm">{label}
      <input type="search" value={value} onChange={event => setValue(event.target.value)} />
    </label>
    <button type="submit" className="primary-button">Найти</button>
  </form>;
}

type Option = { id: string; name: string };

export function AccessChoices({ title, options, value, onChange }: {
  title: string; options: Option[]; value: string[]; onChange: (ids: string[]) => void;
}) {
  const [search, setSearch] = useState("");
  const known = new Set(options.map(item => item.id));
  const names = new Map<string, number>();
  for (const item of options) names.set(item.name, (names.get(item.name) ?? 0) + 1);
  const entries = [...options, ...value.filter(id => !known.has(id)).map(id => ({ id, name: id }))];
  const query = search.trim().toLocaleLowerCase();
  const visible = entries.filter(item => item.name.toLocaleLowerCase().includes(query) || item.id.includes(query));
  return <fieldset className="grid min-w-0 gap-2 rounded-lg border border-(--line) p-3">
    <legend className="text-sm font-semibold">{title}</legend>
    <label className="grid gap-1 text-sm">Фильтр · {title.toLocaleLowerCase()}
      <input type="search" value={search} onChange={event => setSearch(event.target.value)} />
    </label>
    {visible.length === 0 ? <EmptyState>Совпадений нет.</EmptyState> : <div className="grid max-h-48 gap-1 overflow-y-auto">
      {visible.map(item => <label key={item.id} className="flex items-start gap-2 text-sm [overflow-wrap:anywhere]">
        <input type="checkbox" checked={value.includes(item.id)}
          onChange={event => onChange(event.target.checked ? [...value, item.id] : value.filter(id => id !== item.id))} />
        <span>{item.name}{(names.get(item.name) ?? 0) > 1 && ` · ${item.id}`}</span>
      </label>)}
    </div>}
    <p className="text-xs">Выбрано: {value.length}</p>
  </fieldset>;
}
