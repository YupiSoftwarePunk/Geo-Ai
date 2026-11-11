import { useCallback, useState } from "react";
import { accountsApi } from "../api";
import { accessAdministrationApi as api, type AccessResource } from "../api/accessAdministration";
import { adminAgentsApi } from "../api/adminAgents";
import { documentAdministrationApi } from "../api/documentAdministration";
import { AccessChoices, AccessData, AccessForm, DirectorySearch } from "../components/AccessForm";
import { EmptyState } from "../components/AsyncState";
import { useAccessData } from "../hooks/useAccessData";

type Option = { id: string; name: string };

async function readUsers(signal: AbortSignal): Promise<Option[]> {
  return (await accountsApi.list(signal)).map(user => ({ id: user.id, name: user.username }));
}

function formatSelection(ids: string[], options: Option[]) {
  return ids.map(id => {
    const option = options.find(item => item.id === id);
    if (!option) return id;
    return options.some(item => item.name === option.name && item.id !== id) ? `${option.name} · ${id}` : option.name;
  }).join(", ") || "Нет";
}

function TargetSelect({ title, options, value, onChange }: {
  title: string; options: Option[]; value: string; onChange: (id: string) => void;
}) {
  const names = new Set<string>();
  const duplicates = new Set<string>();
  for (const { name } of options) {
    if (names.has(name)) duplicates.add(name);
    names.add(name);
  }
  return <label className="grid gap-1 text-sm">{title}
    <select value={value} onChange={event => onChange(event.target.value)}>
      <option value="">Выберите запись</option>
      {options.map(item => <option key={item.id} value={item.id}>
        {item.name}{duplicates.has(item.name) && ` · ${item.id}`}
      </option>)}
    </select>
  </label>;
}

export function GroupsPanel() {
  const [search, setSearch] = useState("");
  const [selectedId, setSelectedId] = useState("");
  const readGroups = useCallback((signal: AbortSignal) => api.groups(signal, search), [search]);
  const groups = useAccessData(readGroups);

  return <section aria-label="Группы" className="grid gap-4">
    <DirectorySearch label="Поиск групп по имени" onSearch={value => {
      setSelectedId("");
      setSearch(value);
      groups.reload();
    }} />
    <AccessData state={groups}>{items => items.length === 0
      ? <EmptyState>Группы не найдены.</EmptyState>
      : <TargetSelect title="Группа" options={items} value={selectedId} onChange={setSelectedId} />}
    </AccessData>
    {selectedId && <GroupEditor key={selectedId} id={selectedId} />}
  </section>;
}

function GroupEditor({ id }: { id: string }) {
  const readGroup = useCallback((signal: AbortSignal) => api.group(id, signal), [id]);
  const group = useAccessData(readGroup);
  const users = useAccessData(readUsers);
  return <AccessData state={group}>{initial => <AccessData state={users}>{options =>
    <AccessForm initial={initial} toDraft={value => value.userIds} reload={() => { group.reload(); users.reload(); }}
      save={(userIds, saved, signal) => api.setMembers(id, { userIds, expectedUserIds: saved.userIds }, signal)}>
      {(draft, setDraft, saved) => <>
        <h3 className="text-lg font-semibold">{saved.name}</h3>
        <p className="text-sm [overflow-wrap:anywhere]">Сохранённые участники: {formatSelection(saved.userIds, options)}</p>
        <AccessChoices title="Участники группы" options={options} value={draft} onChange={setDraft} />
        <p className="text-sm">Членство меняет доступ через назначения этой группы. Роли пользователей и прямые назначения сохраняются.</p>
      </>}
    </AccessForm>
  }</AccessData>}</AccessData>;
}

const resources: Record<AccessResource, {
  title: string;
  target: string;
  consequence: string;
  list: (signal: AbortSignal) => Promise<Option[]>;
}> = {
  agents: {
    title: "Агенты",
    target: "Агент",
    consequence: "Назначение даёт доступ только к выбранному агенту в пределах роли. Для документов и источников знаний нужны отдельные разрешения.",
    list: adminAgentsApi.list,
  },
  documents: {
    title: "Документы",
    target: "Документ",
    consequence: "Назначение меняет список читателей выбранного документа. Доступ владельца сохраняется. Отзыв доступа может закрыть скачивание и связанную историю чатов.",
    list: async signal => (await documentAdministrationApi.documents(signal)).map(({ document }) =>
      ({ id: document.id, name: document.fileName ?? document.id })),
  },
  "knowledge-sources": {
    title: "Источники знаний",
    target: "Источник знаний",
    consequence: "Назначение позволяет управлять выбранным источником в пределах роли. Чтение его документов требует отдельного доступа.",
    list: documentAdministrationApi.sources,
  },
};

export function AssignmentsPanel() {
  const [kind, setKind] = useState<AccessResource>("agents");
  return <section aria-label="Назначения доступа" className="grid gap-4">
    <div role="group" aria-label="Тип назначения" className="flex flex-wrap gap-4">
      {(Object.keys(resources) as AccessResource[]).map(key => <button key={key} type="button"
        aria-pressed={key === kind} className="aria-pressed:font-bold aria-pressed:underline"
        onClick={() => setKind(key)}>{resources[key].title}</button>)}
    </div>
    <ResourceCatalog key={kind} kind={kind} />
  </section>;
}

function ResourceCatalog({ kind }: { kind: AccessResource }) {
  const resource = resources[kind];
  const catalog = useAccessData(resource.list);
  const [id, setId] = useState("");
  return <>
    <p className="text-sm">{resource.consequence}</p>
    <AccessData state={catalog}>{options => options.length === 0
      ? <EmptyState>Доступных записей нет.</EmptyState>
      : <TargetSelect title={resource.target} options={options} value={id} onChange={setId} />}
    </AccessData>
    {id && <ResourceEditor key={id} kind={kind} id={id} />}
  </>;
}

function ResourceEditor({ kind, id }: { kind: AccessResource; id: string }) {
  const read = useCallback((signal: AbortSignal) => api.resource(kind, id, signal), [kind, id]);
  const access = useAccessData(read);
  const users = useAccessData(readUsers);
  const groups = useAccessData(api.groups);
  return <AccessData state={access}>{initial => <AccessData state={users}>{userOptions =>
    <AccessData state={groups}>{groupOptions => <AccessForm initial={initial} toDraft={value => value}
      reload={() => { access.reload(); users.reload(); groups.reload(); }}
      save={(draft, saved, signal) => api.setAccess(kind, id, { access: draft, expectedAccess: saved }, signal)}>
      {(draft, setDraft, saved) => <>
        <div className="rounded-lg border border-(--line) p-3 text-sm [overflow-wrap:anywhere]">
          <h3 className="font-semibold">Сохранённые назначения</h3>
          <p>Пользователи: {formatSelection(saved.userIds, userOptions)}</p>
          <p>Группы: {formatSelection(saved.groupIds, groupOptions)}</p>
        </div>
        <AccessChoices title="Пользователи" options={userOptions} value={draft.userIds}
          onChange={userIds => setDraft({ ...draft, userIds })} />
        <AccessChoices title="Группы" options={groupOptions} value={draft.groupIds}
          onChange={groupIds => setDraft({ ...draft, groupIds })} />
      </>}
    </AccessForm>}</AccessData>
  }</AccessData>}</AccessData>;
}
