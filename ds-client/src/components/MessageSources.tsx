import { useEffect, useRef, useState } from "react";
import { documentDownload, documentDownloadError, fetchDocument } from "../api/documentSources";
import type { DocumentSource } from "../api/types";
import { ErrorState } from "./AsyncState";

function SourceCard({ source, link }: { source: DocumentSource; link: ReturnType<typeof documentDownload> }) {
  const fragments = source.fragments ?? [];
  const version = link.state === "available" && link.versioned ? fragments[0] : undefined;
  const pending = useRef<AbortController | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => () => pending.current?.abort(), []);

  const download = async () => {
    if (pending.current || link.state !== "available") return;
    const controller = new AbortController();
    pending.current = controller;
    setBusy(true);
    setError("");
    try {
      const file = await fetchDocument(link.path, controller.signal);
      if (controller.signal.aborted) return;
      const objectUrl = URL.createObjectURL(file);
      const anchor = document.createElement("a");
      anchor.href = objectUrl;
      anchor.download = source.fileName.split(/[\\/]/).pop()?.trim() || "document";
      anchor.click();
      window.setTimeout(() => URL.revokeObjectURL(objectUrl), 0);
    } catch (error) {
      if (!controller.signal.aborted) setError(documentDownloadError(error, link.versioned));
    } finally {
      pending.current = null;
      if (!controller.signal.aborted) setBusy(false);
    }
  };

  return <li className="grid gap-2 rounded-md border border-(--input-border) p-2">
    <h4 className="font-semibold">{source.fileName}</h4>
    {version && <div className="grid gap-1">
      <p>Версия содержимого (SHA-256) <code>{version.contentHash}</code></p>
      {version.extractionKey && <p>Версия извлечения <code>{version.extractionKey}</code></p>}
    </div>}
    {link.state !== "conflict" && fragments.map(fragment => {
      const timestamp = fragment.modifiedAtUtc;
      const modified = timestamp ? new Date(timestamp) : undefined;
      const date = modified && Number.isFinite(modified.getTime()) ? modified : undefined;
      const page = fragment.page && Number.isInteger(fragment.page) && fragment.page > 0 ? fragment.page : undefined;
      if (!date && !page && !fragment.section && !fragment.isTruncated) return null;
      return <div key={fragment.chunkId} className="grid gap-1 border-l border-(--input-border) pl-2">
        {date && timestamp && <p>Дата изменения <time dateTime={timestamp}>{date.toLocaleDateString("ru-RU", { timeZone: "UTC" })}</time></p>}
        {page && <p>Страница {page}</p>}
        {fragment.section && <p>Раздел {fragment.section}</p>}
        {fragment.isTruncated && <p>В контекст вошла только начальная часть фрагмента.</p>}
      </div>;
    })}
    {link.state === "conflict" && <p role="alert" className="text-red-700">
      Конфликт версий. Ссылка не соответствует версии, указанной в ответе.
    </p>}
    {link.state === "invalid" && <p role="alert" className="text-red-700">Ссылка на файл недействительна.</p>}
    {link.state === "available" && <>
      {!link.versioned && <p>Версия источника в ответе не подтверждена. Сервер может выдать текущий файл.</p>}
      <button type="button" disabled={busy} onClick={download} className="justify-self-start underline disabled:opacity-50"
        aria-label={`${link.versioned ? "Скачать источник" : "Скачать текущий файл"} «${source.fileName}»`}>
        {busy ? "Скачивание…" : link.versioned ? "Скачать источник" : "Скачать текущий файл"}
      </button>
    </>}
    {error && <ErrorState message={error} />}
  </li>;
}

export function MessageSources({ links, names, usedDocuments, documentsSearched, initiallyOpen = false }: {
  links: DocumentSource[];
  names: string[];
  usedDocuments: boolean;
  documentsSearched: number;
  initiallyOpen?: boolean;
}) {
  const searched = usedDocuments || documentsSearched > 0;
  const downloads = links.map(source => ({ source, link: documentDownload(source) }));
  const hasConflict = downloads.some(({ link }) => link.state === "conflict");
  return <div className="border-t border-(--input-border) pt-2 text-xs">
    {links.length === 0 && <p>Нет подтверждённых ссылок на документы.</p>}
    {(links.length > 0 || names.length > 0 || searched) && <details open={initiallyOpen}>
      <summary className="cursor-pointer select-none">
        Источники и ограничения{links.length > 0 && ` (${links.length})`}
        {hasConflict && <span className="font-semibold text-red-700"> · Конфликт версий</span>}
      </summary>
      <div className="mt-2 grid gap-2">
        {links.length > 0 ? <>
          <p>Эти документы вошли в контекст ответа. Сверьте утверждения и цитаты с исходным файлом.</p>
          <ul className="grid gap-2" aria-label="Документы из ответа">
            {downloads.map(({ source, link }) => <SourceCard
              key={`${source.documentId}:${source.downloadUrl}`} source={source} link={link} />)}
          </ul>
        </> : names.length > 0 && <>
          <p>Названия из ответа</p>
          <ul className="list-inside list-disc">{names.map((name, index) => <li key={index}>{name}</li>)}</ul>
        </>}
        {searched && <p>Просмотрено документов: {documentsSearched}</p>}
      </div>
    </details>}
  </div>;
}
