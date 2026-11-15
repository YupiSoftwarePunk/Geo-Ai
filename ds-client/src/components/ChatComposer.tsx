import { ArrowUp, FileSearchCornerIcon, Loader2 } from "lucide-react";
import type { FormEventHandler } from "react";
import { SwitchButton } from "./SwitchButton";

export function ChatComposer({ prompt, onPromptChange, onSubmit, busy, needsRefresh, messageBeingSent, onUseDocuments }: {
  prompt: string;
  onPromptChange: (prompt: string) => void;
  onSubmit: FormEventHandler<HTMLFormElement>;
  busy: boolean;
  needsRefresh: boolean;
  messageBeingSent: boolean;
  onUseDocuments: (useDocuments: boolean) => void;
}) {
  return (
    <form onSubmit={onSubmit} className="chat-composer">
      <div className="flex flex-col p-2 flex-1 transition-all gap-1 w-full">
        <textarea
          aria-label="Сообщение"
          placeholder="О чём хотите узнать?"
          rows={2}
          value={prompt}
          onChange={(event) => onPromptChange(event.target.value)}
          disabled={busy || needsRefresh}
          className="flex resize-none py-1 transition-all text-[15px] w-full pl-1 border border-(--input-border) rounded-md"
        />
        <div className="flex">
          <div className="flex flex-1">
            <SwitchButton
              disabled={busy}
              title="Использовать библиотеку"
              startState={false}
              onClick={onUseDocuments}
              icon={<FileSearchCornerIcon className="size-5 stroke-2" />}
            />
          </div>
          <button
            disabled={busy || needsRefresh || !prompt.trim()}
            type="submit"
            aria-label="Отправить сообщение"
            className="send-button group"
          >
            {messageBeingSent ? (
              <Loader2 className="size-6 animate-spin" />
            ) : (
              <ArrowUp className="size-5" />
            )}
          </button>
        </div>
      </div>
    </form>
  );
}
