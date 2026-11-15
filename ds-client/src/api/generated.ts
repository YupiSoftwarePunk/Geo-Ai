// Generated from contracts/openapi.v1.json by npm run api:generate. Do not edit.

export type AccessPolicy = {
  "userIds": Array<string>;
  "groupIds": Array<string>;
};

export type AgentChatResponse = {
  "id": string;
  "agentId": string;
  "title": string;
  "createdAtUtc": string;
  "updatedAtUtc": string;
  "supportsSamplingAnalysis"?: null | boolean;
};

export type AgentConfigurationResponse = {
  "id": string;
  "name": string;
  "description": string;
  "status": AgentStatus;
  "systemInstructions": string;
  "instructionsVersion": string;
  "model": AgentModelSettings;
  "knowledgeSourceIds": Array<string>;
  "allowedTools": Array<string>;
  "access": AccessPolicy;
  "responseFormat": string;
  "updatedByUserId": string;
  "updatedAtUtc": string;
};

export type AgentModelSettings = {
  "model": string;
  "contextTokens": null | number | string;
  "temperature": null | number | string;
  "maxOutputTokens": null | number | string;
};

export type AgentResponse = {
  "id": string;
  "name": string;
  "description": string;
  "status": AgentStatus;
};

export type AgentStatus = "draft" | "active" | "disabled";

export type AgentVersionResponse = {
  "id": string;
  "configuration": AgentConfigurationResponse;
};

export type ApiErrorResponse = {
  "type": string;
  "title": string;
  "status": number;
  "code": string;
  "requestId": string;
  "errors"?: null | Record<string, Array<string>>;
  "supportedExtensions"?: null | Array<string>;
  "healthStatus"?: null | string;
  "results"?: null | Record<string, DependencyHealthResponse>;
};

export type AuditEventResponse = {
  "id": string;
  "actorUserId": null | string;
  "action": string;
  "entityType": string;
  "entityId": string;
  "occurredAtUtc": string;
  "requestId": null | string;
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
  "documentLinks": Array<DocumentLinkResponse>;
};

export type ChatSummaryResponse = {
  "id": string;
  "title": string;
  "createdAtUtc": string;
  "updatedAtUtc": string;
  "messageCount": number;
};

export type CreateAgentChatRequest = {
  "agentId": string;
  "title"?: null | string;
};

export type CreateChatRequest = {
  "title"?: null | string;
};

export type CreateDepartmentRequest = {
  "name": string;
};

export type CreateProcessingJobRequest = {
  "documentId": string;
  "knowledgeSourceId"?: null | string;
};

export type CreateUserRequest = {
  "username": string;
  "password": string;
  "role"?: string;
};

export type CsrfTokenResponse = {
  "token": null | string;
};

export type DepartmentResponse = {
  "id": string;
  "name": string;
};

export type DepartmentScopeResponse = {
  "isSharedAcrossDepartments": boolean;
  "departmentIds": Array<string>;
};

export type DependencyHealthResponse = {
  "status": string;
};

export type DocumentAdministrationResponse = {
  "document": DocumentResponse;
  "access": AccessPolicy;
  "knowledgeSourceIds": Array<string>;
};

export type DocumentLinkResponse = {
  "documentId": string;
  "fileName": string;
  "downloadUrl": string;
};

export type DocumentResponse = {
  "id": string;
  "fileName": null | string;
  "sourceFileId": string;
  "mediaType": null | string;
  "sizeBytes": null | number;
  "modifiedAtUtc": null | string;
  "ownerId": string;
  "version": null | string;
  "contentHash": string;
  "isEnabled": boolean;
  "status": "queued" | "processing" | "succeeded" | "succeeded_with_warnings" | "failed" | null;
  "lastJobId": null | string;
  "warnings": Array<ProcessingIssue>;
  "failure": null | ProcessingIssue;
};

export type GroupResponse = {
  "id": string;
  "name": string;
  "userIds": Array<string>;
};

export type HealthResponse = {
  "status": string;
  "requestId": string;
  "results": Record<string, DependencyHealthResponse>;
};

export type JobKind = "document_indexing";

export type KnowledgeSourceResponse = {
  "id": string;
  "name": string;
  "description": string;
  "isEnabled": boolean;
  "access": AccessPolicy;
};

export type LoginRequest = {
  "username": string;
  "password": string;
};

export type ProcessingIssue = {
  "code": string;
  "message": string;
};

export type ProcessingJobResponse = {
  "id": string;
  "kind": JobKind;
  "documentId": string;
  "status": "queued" | "processing" | "succeeded" | "succeeded_with_warnings" | "failed";
  "attempt": number;
  "createdAtUtc": string;
  "startedAtUtc": null | string;
  "finishedAtUtc": null | string;
  "warnings": Array<ProcessingIssue>;
  "failure": null | ProcessingIssue;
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
  "documentLinks": Array<DocumentLinkResponse>;
};

export type RegisterDocumentRequest = {
  "sourceFileId": string;
  "knowledgeSourceIds": Array<string>;
  "access": AccessPolicy;
};

export type RenameChatRequest = {
  "title": string;
};

export type RetryProcessingJobRequest = {
  "jobId": string;
};

export type RoleResponse = {
  "id": string;
  "name": string;
  "description": string;
};

export type SaveAgentRequest = {
  "name": string;
  "description": string;
  "status": AgentStatus;
  "systemInstructions": string;
  "model": AgentModelSettings;
  "knowledgeSourceIds": Array<string>;
  "allowedTools": Array<string>;
  "access": AccessPolicy;
  "responseFormat": string;
};

export type SaveGroupRequest = {
  "name": string;
};

export type SaveKnowledgeSourceRequest = {
  "name": string;
  "description": string;
  "isEnabled": boolean;
  "access": AccessPolicy;
};

export type SaveSystemSettingsRequest = {
  "maxFileSizeBytes": null | number | string;
  "modelTimeoutSeconds": null | number | string;
  "maxConcurrentJobs": null | number | string;
};

export type SendAgentMessageRequest = {
  "prompt": string;
  "useDocuments"?: boolean;
};

export type SendChatMessageRequest = {
  "prompt": string;
  "useDocuments"?: boolean;
  "contextTokens"?: null | number | string;
};

export type ServerDocumentFileResponse = {
  "sourceFileId": string;
  "fileName": string;
  "sizeBytes": number;
  "modifiedAtUtc": string;
};

export type ServiceInfoResponse = {
  "service": string;
  "endpoints": Array<string>;
};

export type SetAuditAccessRequest = {
  "access": AccessPolicy;
};

export type SetDepartmentScopeRequest = {
  "isSharedAcrossDepartments": boolean;
  "departmentIds": Array<string>;
};

export type SetDocumentAccessRequest = {
  "access": AccessPolicy;
};

export type SetDocumentEnabledRequest = {
  "isEnabled": boolean;
};

export type SetDocumentSourcesRequest = {
  "knowledgeSourceIds": Array<string>;
};

export type SetGroupMembersRequest = {
  "userIds": Array<string>;
};

export type SetResourceAccessRequest = {
  "access": AccessPolicy;
};

export type SetUserDepartmentsRequest = {
  "departmentIds": Array<string>;
};

export type SetUserRoleRequest = {
  "roleId": string;
};

export type SystemSettingsResponse = {
  "maxFileSizeBytes": null | number;
  "modelTimeoutSeconds": null | number;
  "maxConcurrentJobs": null | number;
};

export type SystemStatusResponse = {
  "backend": string;
  "model": string;
  "postgres": string;
  "qdrant": string;
  "queuedJobs": null | number;
  "processingJobs": null | number;
};

export type UpdateKnowledgeSourceRequest = {
  "name": string;
  "description": string;
  "isEnabled": boolean;
};

export type UserDepartmentsResponse = {
  "userId": string;
  "departmentIds": Array<string>;
};

export type UserResponse = {
  "id": string;
  "username": string;
  "role": "user" | "department_head" | "knowledge_admin" | "admin" | "auditor";
  "createdAtUtc": string;
};
