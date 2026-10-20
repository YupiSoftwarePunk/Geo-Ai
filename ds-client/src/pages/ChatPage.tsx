import { FileSearchCornerIcon, Loader2, SendHorizonal } from "lucide-react";
import { SwitchButton } from "../components/SwitchButton";
import { useState } from "react";
import { Message, type IMessage } from "../components/Message";

const mockMessages: (IMessage & { id: string })[] = [
  {
    id: "welcome",
    source: "AI",
    content:
      "Здравствуйте! Я помогу найти информацию в вашей библиотеке документов.",
    usedDocuments: false,
    sources: [],
    documentsSearched: 0,
  },
  {
    id: "question",
    source: "user",
    content: "Как добавить новый документ в библиотеку?",
    usedDocuments: false,
    sources: [],
    documentsSearched: 0,
  },
  {
    id: "answer",
    source: "AI",
    content:
      "Откройте библиотеку и нажмите «Добавить документ». Выберите файл и дождитесь завершения загрузки.\nПосле обработки документ будет доступен для поиска в чате.",
    usedDocuments: true,
    sources: ["Руководство пользователя.pdf, стр. 5"],
    documentsSearched: 2,
  },
  {
    id: "thanks",
    source: "user",
    content: "Спасибо, попробую!",
    usedDocuments: false,
    sources: [],
    documentsSearched: 0,
  },
];

export const ChatPage = () => {
  const [messages, setMessages] =
    useState<(IMessage & { id: string })[]>(mockMessages);
  const [MessageBeingSent, setMessageBeingSent] = useState<boolean>(false);

  return (
    <div className="flex min-h-0 min-w-0 overflow-hidden text-(--pan-surface) flex-col p-2 flex-1 gap-2 bg-(--terracotta-soft)">
      <div className="flex shrink-0 bg-(--panel-surface) px-2 shadow-md rounded-md">
        <h2 className="font-bold text-2xl">Чат с ботом</h2>
      </div>
      <div className="flex min-h-0 flex-col gap-3 overflow-x-hidden overflow-y-scroll p-3 shadow-md rounded-md bg-(--panel-surface) flex-1 [&>article]:shrink-0">
        {messages.map(({ id, ...message }) => (
          <Message key={id} {...message} />
        ))}
      </div>
      <div className="flex shrink-0 shadow-md rounded-md bg-(--panel-surface)">
        <div className="flex flex-col p-2 flex-1 transition-all gap-1 w-full">
          <div className="flex">
            <textarea
              rows={3}
              className="flex resize-none py-1 transition-all text-[15px] w-full pl-1 border border-(--input-border) rounded-md"
            />
          </div>
          <div className="flex">
            <div className="flex flex-1">
              <SwitchButton
                disabled={MessageBeingSent}
                title={"Использовать библиотеку"}
                startState={false}
                onClick={function (state: boolean): void {
                  throw new Error("Function not implemented.");
                }}
                icon={
                  <FileSearchCornerIcon className="size-5 stroke-2"></FileSearchCornerIcon>
                }
              ></SwitchButton>
            </div>
            <button
              onClick={() => {
                setMessageBeingSent(true);
              }}
              disabled={MessageBeingSent}
              type="submit"
              className={`border self-start p-1 rounded-full border-(--input-border)  transition-all
              ${MessageBeingSent ? "" : "active:bg-(--pan-surface) hover:bg-(--terracotta-soft) group"}`}
            >
              {!MessageBeingSent && (
                <SendHorizonal
                  className={`size-6 group-active:text-(--white)`}
                ></SendHorizonal>
              )}
              {MessageBeingSent && (
                <Loader2
                  className={`size-6 animate-spin group-active:text-(--white)`}
                ></Loader2>
              )}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
};
