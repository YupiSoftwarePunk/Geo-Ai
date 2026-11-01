import type { UserResponse } from "./generated";

export const roleLabels: Record<UserResponse["role"], string> = {
  user: "Пользователь",
  department_head: "Руководитель отдела",
  knowledge_admin: "Администратор знаний",
  admin: "Администратор",
  auditor: "Аудитор",
};
