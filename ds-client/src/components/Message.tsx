import { Copy } from "lucide-react";
import { useState } from "react";
import Markdown from "react-markdown";
import remarkGfm from "remark-gfm";
import remarkBreaks from "remark-breaks";

export interface IMessage {
  source: "AI" | "user";
  content: string | undefined;
  usedDocuments: boolean;
  sources: string[];
  documentsSearched: number;
  userLabel?: string;
  isStreaming?: boolean;
}

export const Message: React.FC<IMessage> = ({
  source,
  content,
  usedDocuments,
  sources,
  documentsSearched,
  userLabel = "Вы",
  isStreaming = false,
}) => {
  const [copyStatus, setCopyStatus] = useState("");

  const copyContent = async () => {
    try {
      await navigator.clipboard.writeText(content ?? "");
      setCopyStatus("Скопировано");
    } catch {
      setCopyStatus("Не удалось скопировать");
    }
  };

  return (
    <article
      aria-busy={isStreaming}
      className={`chat-message ${isStreaming ? "is-streaming" : ""} relative flex min-w-0 max-w-[85%] flex-col gap-2 rounded-md p-3 [overflow-wrap:anywhere] ${
        source === "user"
          ? "message-user self-end"
          : "message-assistant self-start"
      }`}
    >
      <div className="flex items-center justify-between gap-3">
        <span className="select-none text-sm font-bold">
          {source === "user" ? userLabel : "Бот"}
        </span>
        <button
          type="button"
          onClick={copyContent}
          disabled={!content || isStreaming}
          aria-label="Копировать сообщение"
          title="Копировать сообщение"
          className="select-none rounded p-1 hover:bg-(--terracotta-soft) disabled:opacity-50"
        >
          <Copy className="size-4" aria-hidden="true" />
        </button>
      </div>
      <span role="status" className="sr-only">
        {copyStatus}
      </span>
      <div className="message-markdown min-w-0 max-w-full">
        <Markdown remarkPlugins={[remarkGfm, remarkBreaks]} components={{
          // Model-provided images must not initiate requests to third-party services.
          img: ({ alt }) => <span>{alt || "Изображение"}</span>,
        }}>{content ?? ""}</Markdown>
      </div>
      {usedDocuments && (
        <details className="border-t border-(--input-border) pt-2 text-xs">
          <summary className="cursor-pointer select-none">
            Использована библиотека
          </summary>
          {sources.length > 0 && (
            <div className="mt-2">
              <p className="font-bold">Источники</p>
              <ul className="list-inside list-disc">
                {sources.map((item, index) => (
                  <li key={`${index}-${item}`}>{item}</li>
                ))}
              </ul>
            </div>
          )}
          <p className="mt-2">Просмотрено документов: {documentsSearched}</p>
        </details>
      )}
    </article>
  );
};
