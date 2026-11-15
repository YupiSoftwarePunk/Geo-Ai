import { Copy } from "lucide-react";
import { lazy, memo, Suspense, useId, useState } from "react";
import Markdown, { type Components } from "react-markdown";
import remarkGfm from "remark-gfm";
import remarkBreaks from "remark-breaks";
import type { DocumentSource } from "../api/types";
import { MessageSources } from "./MessageSources";
import { LoadingState } from "./AsyncState";

const GeologistReportDraft = lazy(async () => ({ default: (await import("./GeologistReportDraft")).GeologistReportDraft }));
const scrollableMarkdown: Components = {
  table: ({ node: _node, ...props }) => <div className="message-table-scroll" role="region" aria-label="Таблица ответа" tabIndex={0}>
    <table {...props} />
  </div>,
  pre: ({ node: _node, ...props }) => <pre {...props} tabIndex={0} aria-label="Блок кода" />,
};

export interface IMessage {
  source: "AI" | "user";
  content: string | undefined;
  usedDocuments: boolean;
  sources: string[];
  documentsSearched: number;
  documentLinks?: DocumentSource[];
  showEvidence?: boolean;
  userLabel?: string;
  isStreaming?: boolean;
  canReviewReport?: boolean;
}

const MessageMarkdown = memo(function MessageMarkdown({ source, content }: Pick<IMessage, "source" | "content">) {
  return <div className="message-markdown min-w-0 max-w-full">
    <Markdown remarkPlugins={[remarkGfm, remarkBreaks]} components={{
      ...scrollableMarkdown,
      // Model-provided images must not initiate requests to third-party services.
      img: ({ alt }) => <span>{alt || "Изображение"}</span>,
      // Only links in the server's structured source data can open files.
      ...(source === "AI" && { a: ({ children }) => <span>{children}</span> }),
    }}>{content ?? ""}</Markdown>
  </div>;
});

export const Message: React.FC<IMessage> = ({
  source,
  content,
  usedDocuments,
  sources,
  documentsSearched,
  documentLinks = [],
  showEvidence = false,
  userLabel = "Вы",
  isStreaming = false,
  canReviewReport = false,
}) => {
  const [copyStatus, setCopyStatus] = useState("");
  const [reviewingDraft, setReviewingDraft] = useState(false);
  const draftId = useId();
  const showDraft = canReviewReport && reviewingDraft;

  const copyContent = async () => {
    try {
      await navigator.clipboard.writeText(content ?? "");
      setCopyStatus("Скопировано");
    } catch {
      setCopyStatus("Не удалось скопировать");
    }
  };

  const messageContent = isStreaming
    ? <div className="message-markdown min-w-0 max-w-full whitespace-pre-wrap">{content}</div>
    : <MessageMarkdown source={source} content={content} />;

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
        {!showDraft && <button
          type="button"
          onClick={copyContent}
          disabled={!content || isStreaming}
          aria-label="Копировать сообщение"
          title="Копировать сообщение"
          className="select-none rounded p-1 hover:bg-(--terracotta-soft) disabled:opacity-50"
        >
          <Copy className="size-4" aria-hidden="true" />
        </button>}
      </div>
      <span role="status" className="sr-only">
        {copyStatus}
      </span>
      {canReviewReport && <button type="button" className="self-start text-sm underline"
        aria-expanded={showDraft} aria-controls={showDraft ? draftId : undefined}
        onClick={() => setReviewingDraft(value => !value)}>
        {showDraft ? "Закрыть черновик отчёта" : "Открыть как черновик отчёта"}
      </button>}
      {showDraft ? <Suspense fallback={<LoadingState>Загрузка черновика…</LoadingState>}>
        <GeologistReportDraft id={draftId} content={content ?? ""} links={documentLinks} names={sources}
          usedDocuments={usedDocuments} documentsSearched={documentsSearched}>{messageContent}</GeologistReportDraft>
      </Suspense> : <>
        {messageContent}
        {source === "AI" && showEvidence && !isStreaming && <MessageSources links={documentLinks} names={sources}
          usedDocuments={usedDocuments} documentsSearched={documentsSearched} />}
      </>}
    </article>
  );
};
