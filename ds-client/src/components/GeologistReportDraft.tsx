import { useRef, useState, type ReactNode } from "react";
import { documentDownload } from "../api/documentSources";
import type { DocumentSource } from "../api/types";
import { MessageSources } from "./MessageSources";

const reviewSections = [
  { heading: /^(?:незаполненные|недостающие|отсутствующие) данные(?:\s|$)|^пробелы(?:\s|$)/iu,
    label: "Незаполненные данные", missing: "Отдельный раздел не заполнен. Проверьте, каких данных не хватает." },
  { heading: /^допущения(?:\s|$)/iu,
    label: "Допущения", missing: "Отдельный раздел не заполнен. Уточните допущения у автора черновика." },
  { heading: /^(?:возможные )?противоречия(?:\s|$)|^расхождения(?:\s|$)/iu,
    label: "Противоречия", missing: "Отдельный раздел не заполнен. Сверьте сведения между источниками." },
] as const;

function missingReviewSections(content: string) {
  const lines = content.split(/\r?\n/);
  const filled = new Set<string>();
  let active: string | undefined;
  let fence = "";
  for (let index = 0; index < lines.length; index++) {
    const line = lines[index];
    const delimiter = /^ {0,3}(`{3,}|~{3,})(.*)$/.exec(line);
    if (fence) {
      if (delimiter && delimiter[1][0] === fence[0] && delimiter[1].length >= fence.length && !delimiter[2].trim()) fence = "";
      continue;
    }
    if (delimiter) { fence = delimiter[1]; continue; }

    const atx = /^ {0,3}#{1,6}\s+(.+?)\s*#*\s*$/.exec(line)?.[1];
    const setext = !atx && /^ {0,3}(?:=+|-+)\s*$/.test(lines[index + 1] ?? "") && line.trim() && !/^\s*[-*#]/.test(line);
    if (atx || setext) {
      const heading = (atx ?? line).replace(/[*_`]/g, "").replace(/^[\d.]+\s+/, "").replace(/[:.!]+$/, "").trim();
      active = reviewSections.find(section => section.heading.test(heading))?.label;
      if (setext) index++;
    } else if (active && line.trim() && !/^\s*([-*_])(?:\s*\1){2,}\s*$/.test(line)) {
      filled.add(active);
    }
  }
  return reviewSections.filter(section => !filled.has(section.label));
}

function sourceNotes(links: DocumentSource[], names: string[]) {
  if (links.length === 0) return ["Нет подтверждённых ссылок на документы.", ...names];
  return links.flatMap(source => {
    const link = documentDownload(source);
    if (link.state === "invalid") return [source.fileName, "Ссылка на файл недействительна."];
    if (link.state === "conflict") return [source.fileName, "Конфликт версий. Сверьте версию источника."];
    if (!link.versioned) return [source.fileName, "Версия источника в ответе не подтверждена."];

    const fragments = source.fragments ?? [];
    return [source.fileName, ...fragments.map(fragment => [
      fragment.page && fragment.page > 0 ? `Страница ${fragment.page}` : "",
      fragment.section ? `Раздел ${fragment.section}` : "",
      fragment.isTruncated ? "В контекст вошла только начальная часть фрагмента." : "",
    ].filter(Boolean).join(" · ")).filter(Boolean)];
  });
}

export function GeologistReportDraft({ id, content, links, names, usedDocuments, documentsSearched, children }: {
  id: string; content: string; links: DocumentSource[]; names: string[]; usedDocuments: boolean;
  documentsSearched: number; children: ReactNode;
}) {
  const body = useRef<HTMLDivElement>(null);
  const [copyStatus, setCopyStatus] = useState("");
  const missing = missingReviewSections(content);

  const copyDraft = async () => {
    try {
      // Copy the rendered text so model-supplied URLs and image targets stay inert.
      const draft = body.current?.innerText.trim();
      if (!draft) return;
      await navigator.clipboard.writeText([draft, "Источники и ограничения", ...sourceNotes(links, names)].join("\n\n"));
      setCopyStatus("Черновик скопирован");
    } catch {
      setCopyStatus("Не удалось скопировать черновик");
    }
  };

  return <section id={id} aria-labelledby={`${id}-title`} className="grid min-w-0 gap-3 rounded-lg border border-(--input-border) bg-(--surface) p-3">
    <div ref={body} className="grid gap-3">
      <h3 id={`${id}-title`} className="text-lg font-semibold">Черновик отчёта Геолога</h3>
      <p className="rounded-md border border-amber-300 bg-amber-50 p-3 text-sm font-semibold text-amber-950">
        Требуется обязательная проверка специалистом перед использованием.
      </p>
      {children}
      {missing.length > 0 && <div className="grid gap-2 rounded-md border border-(--input-border) p-3 text-sm">
        <h4 className="font-semibold">Что уточнить при проверке</h4>
        <dl className="grid gap-2">{missing.map(section => <div key={section.label}>
          <dt className="font-semibold">{section.label}</dt><dd>{section.missing}</dd>
        </div>)}</dl>
      </div>}
    </div>
    <MessageSources links={links} names={names} usedDocuments={usedDocuments} documentsSearched={documentsSearched} initiallyOpen />
    <button type="button" className="justify-self-start underline" onClick={() => void copyDraft()}>Копировать черновик</button>
    <span role="status" className="sr-only">{copyStatus}</span>
  </section>;
}
