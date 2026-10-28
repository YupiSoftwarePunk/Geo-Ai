// Generated from contracts/openapi.v1.json by npm run api:generate. Do not edit.

export type ApiErrorResponse = {
  "type": string;
  "title": string;
  "status": number;
  "code": string;
  "requestId": string;
  "errors"?: null | Record<string, Array<string>>;
  "supportedExtensions"?: null | Array<string>;
  "healthStatus"?: null | string;
  "results"?: null | Record<string, {
  "status": string;
}>;
};

export type ChatDetailResponse = {
  "id": string;
  "title": string;
  "createdAtUtc": string;
  "updatedAtUtc": string;
};

export type ChatMessageResponse = {
  "id": string;
  "role": "user" | "assistant";
  "content": string;
  "createdAtUtc": string;
  "usedDocuments": boolean;
  "documentsSearched": number;
  "sources": Array<string>;
  "status": "pending" | "completed" | "failed";
  "error": null | string;
};

export type ChatSummaryResponse = {
  "id": string;
  "title": string;
  "createdAtUtc": string;
  "updatedAtUtc": string;
  "messageCount": number;
};

export type CreateChatRequest = {
  "title"?: null | string;
};

export type CreateUserRequest = {
  "username": string;
  "password": string;
  "role"?: string;
};

export type CsrfTokenResponse = {
  "token": null | string;
};

export type DependencyHealthResponse = {
  "status": string;
};

export type HealthResponse = {
  "status": string;
  "requestId": string;
  "results": Record<string, DependencyHealthResponse>;
};

export type LoginRequest = {
  "username": string;
  "password": string;
};

export type QueryRequest = {
  "prompt": string;
  "useDocuments"?: boolean;
};

export type QueryResponse = {
  "answer": string;
  "usedDocuments": boolean;
  "documentsSearched": number;
  "sources": Array<string>;
};

export type SendChatMessageRequest = {
  "prompt": string;
  "useDocuments"?: boolean;
  "contextTokens"?: null | number | string;
};

export type ServiceInfoResponse = {
  "service": string;
  "endpoints": Array<string>;
};

export type UserResponse = {
  "id": string;
  "username": string;
  "role": "user" | "admin";
  "createdAtUtc": string;
};
