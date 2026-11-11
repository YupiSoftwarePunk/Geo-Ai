import { apiClient } from "./client";
import { collection, freshRead } from "./collection";
import type {
  AccessPolicy, GroupResponse, RoleResponse, SetGroupMembersRequest, SetResourceAccessRequest, SetUserRoleRequest, UserResponse,
} from "./generated";

const groupsPath = "/api/admin/groups";
const groupPath = (id: string) => `${groupsPath}/${encodeURIComponent(id)}`;
export type AccessResource = "agents" | "documents" | "knowledge-sources";

// Conditional fields are supported by the merged BE-24 controllers.
export const accessAdministrationApi = {
  groups: (signal: AbortSignal, search?: string) => collection<GroupResponse>(groupsPath, signal, { offset: 0, search: search || undefined }),
  roles: (signal: AbortSignal) => collection<RoleResponse>("/api/admin/roles", signal, {}),
  async group(id: string, signal: AbortSignal) {
    return (await apiClient.get<GroupResponse>(groupPath(id), { ...freshRead, signal })).data;
  },
  async setMembers(id: string, request: SetGroupMembersRequest & { expectedUserIds: string[] }, signal: AbortSignal) {
    return (await apiClient.put<GroupResponse>(`${groupPath(id)}/members`, request, { signal })).data;
  },
  async setRole(id: string, request: SetUserRoleRequest & { expectedRoleId: string }, signal: AbortSignal) {
    return (await apiClient.put<UserResponse>(`/api/admin/users/${encodeURIComponent(id)}/role`, request, { signal })).data;
  },
  async resource(kind: AccessResource, id: string, signal: AbortSignal) {
    return (await apiClient.get<{ access: AccessPolicy }>(`/api/admin/${kind}/${encodeURIComponent(id)}`, { ...freshRead, signal })).data.access;
  },
  async setAccess(kind: AccessResource, id: string, request: SetResourceAccessRequest & { expectedAccess: AccessPolicy }, signal: AbortSignal) {
    return (await apiClient.put<AccessPolicy>(`/api/admin/${kind}/${encodeURIComponent(id)}/access`, request, { signal })).data;
  },
};
