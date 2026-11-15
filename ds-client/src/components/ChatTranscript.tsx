import { memo } from "react";
import type { ChatMessageResponse } from "../api";
import { Message } from "./Message";

function messageContent(message: ChatMessageResponse, isAnalysisResult: boolean) {
  if (isAnalysisResult) return "Результат программного анализа показан в панели таблицы.";
  if (message.status === "failed") {
    return [message.content, message.error || "Не удалось получить ответ."].filter(Boolean).join("\n\n");
  }
  if (message.status === "pending") return "Ответ готовится…";
  if (message.role === "assistant" && !message.content.trim()) {
    return "Модель вернула пустой ответ. Повторите запрос.";
  }
  return message.content;
}

export const ChatTranscript = memo(function ChatTranscript({ messages, analysisMessageId, supportsSamplingAnalysis }: {
  messages: ChatMessageResponse[];
  analysisMessageId?: string;
  supportsSamplingAnalysis: boolean;
}) {
  return <>
    {messages.map(message => {
      const isAssistant = message.role === "assistant";
      const isCompleted = message.status === "completed";
      const isAnalysisResult = isAssistant && isCompleted && message.id === analysisMessageId;
      return <Message
        key={message.id}
        source={isAssistant ? "AI" : "user"}
        content={messageContent(message, isAnalysisResult)}
        usedDocuments={isAssistant && message.usedDocuments}
        sources={message.sources}
        documentsSearched={message.documentsSearched}
        documentLinks={message.documentLinks}
        showEvidence={isCompleted}
        canReviewReport={supportsSamplingAnalysis && isAssistant && isCompleted && !isAnalysisResult && !!message.content.trim()}
      />;
    })}
  </>;
});
