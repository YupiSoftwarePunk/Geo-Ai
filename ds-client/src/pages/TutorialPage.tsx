import { BookOpen } from "lucide-react";
import type { ReactNode } from "react";
import type { Account } from "../api";
import { roleLabels } from "../api/roles";

type Screen = { path: string; title: string };

function GuideCard({ screen, title, children, onNavigate }: {
  screen: Screen | undefined; title?: string; children: ReactNode; onNavigate?: (path: string) => void;
}) {
  if (!screen) return null;
  return <article className="grid content-start gap-2 rounded-xl border border-(--line) bg-(--surface) p-4 sm:p-5">
    <h4 className="text-base font-semibold">{title ?? screen.title}</h4>
    <div className="grid gap-2 text-sm leading-relaxed">{children}</div>
    {onNavigate && <a href={screen.path} className="mt-1 justify-self-start text-sm font-semibold underline underline-offset-4"
      onClick={event => {
        if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        onNavigate(screen.path);
      }}>{screen.title}</a>}
  </article>;
}

export function TutorialPage({ role, screens, onNavigate }: {
  role: Account["role"]; screens: readonly Screen[]; onNavigate: (path: string) => void;
}) {
  const screen = (path: string) => screens.find(item => item.path === path);
  const chat = screen("/chat");
  const agents = screen("/agents");
  const account = screen("/account");
  const administration = [screen("/admin/agents"), screen("/admin/documents"), screen("/admin/accounts"),
    screen("/admin/audit-events"), screen("/admin/status"), screen("/admin/settings")];
  const [adminAgents, documents, accounts, audit, status, limits] = administration;

  return <section aria-labelledby="tutorial-title" className="tutorial-page flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden page-text">
    <header className="workspace-header shrink-0">
      <div>
        <h2 id="tutorial-title" className="flex items-center gap-2 text-2xl font-bold">
          <BookOpen className="size-6 shrink-0" aria-hidden="true" />Руководство
        </h2>
        <p className="mt-1 text-sm">Ваша роль — {roleLabels[role]}.</p>
      </div>
    </header>
    <div className="tutorial-content min-h-0 flex-1 overflow-y-auto" role="region" aria-label="Содержание руководства" tabIndex={0}>
      <div className="mx-auto grid max-w-5xl gap-6">
        {chat && <section aria-labelledby="guide-chat" className="grid gap-3">
          <h3 id="guide-chat" className="text-xl font-semibold">Как пользоваться чатом</h3>
          <div className="grid gap-3 md:grid-cols-2">
            <GuideCard screen={chat} title="Сообщения и история" onNavigate={onNavigate}>
              <p>Введите вопрос в поле «Сообщение» и нажмите «Отправить сообщение». «Копировать сообщение» копирует текст вопроса или ответа.</p>
              <p>«Остановить запрос» прекращает ожидание. При сбое «Повторить» перечитывает историю. Проверьте её перед повторной отправкой вопроса из поля ввода.</p>
              <p>В «Истории диалогов» слева откройте свой разговор или выберите «Новый диалог». Меню разговора позволяет его переименовать или удалить с подтверждением. Кнопка «Загрузить предыдущие сообщения» открывает более ранние сообщения.</p>
            </GuideCard>
            <GuideCard screen={agents} title="Агенты и источники" onNavigate={onNavigate}>
              <p>Выберите доступного активного агента и нажмите «Начать диалог». «Использовать библиотеку» запрашивает поиск в доступных документах. У агентов с обязательной проверкой по документам источники используются всегда.</p>
              <p>Откройте «Источники и ограничения» под ответом. Сверьте страницу, раздел и версию, если они указаны. При скачивании сервер заново проверяет доступ. Если версия не подтверждена, кнопка «Скачать текущий файл» может выдать более новый файл.</p>
            </GuideCard>
            <GuideCard screen={agents} title="Таблицы и черновики Геолога">
              <p>В диалоге с Геологом откройте «Анализ таблицы опробования». Выберите XLSX или CSV. Для XLSX введите идентификатор листа, например <code>sheet-1</code>. Укажите строки, столбцы, единицы, формат чисел, лимит строк и пороги. Сервер проверит назначение источника и инструмента при запуске.</p>
              <p>Сверяйте расчёты с указанными ячейками. При запросе уточнения проверьте единицы по таблице. Пропущенные значения не заполняются, единицы не преобразуются.</p>
              <p>Для готового ответа выберите «Открыть как черновик отчёта». «Копировать черновик» сохраняет предупреждения. Перед использованием специалист должен проверить источники, пробелы, допущения и противоречия.</p>
            </GuideCard>
          </div>
          <p className="rounded-md bg-(--terracotta-soft) p-3 text-sm">
            Ответ ИИ может быть неполным или ошибочным. Сверяйте важные выводы с источниками, даже если ответ содержит ссылки.
          </p>
        </section>}

        {administration.some(Boolean) && <section aria-labelledby="guide-admin" className="grid gap-3">
          <h3 id="guide-admin" className="text-xl font-semibold">Администрирование</h3>
          <div className="grid gap-3 md:grid-cols-2">
            <GuideCard screen={adminAgents} onNavigate={onNavigate}>
              <p>Через «Создать агента» задайте имя, модель и инструкции. Выберите пользователей, группы и источники по названиям. Затем нажмите «Сохранить черновик» или «Создать и активировать».</p>
              <p>В разделе «Конфигурация и версии» редактируйте текущую конфигурацию и просматривайте сохранённые версии.</p>
              <p>«Черновик» виден в управлении агентами. «Активен» доступен назначенным пользователям. «Отключён» убран из пользовательского каталога. При конфликте версий перечитайте текущую конфигурацию перед повторным сохранением.</p>
            </GuideCard>
            <GuideCard screen={documents} onNavigate={onNavigate}>
              {role === "admin"
                ? <p>«Зарегистрировать файл с NAS» добавляет существующий файл в каталог. При регистрации выберите источники знаний.</p>
                : <p>Управляйте назначенными документами и источниками знаний в пределах своего доступа.</p>}
              <p>Выберите документ, чтобы включить или отключить его либо запустить индексацию для доступного источника. «В очереди» означает ожидание, «Обрабатывается» — выполнение, «Успешно» — завершение. При статусе «Успешно с предупреждениями» прочитайте предупреждения. При статусе «Ошибка» проверьте причину перед нажатием «Повторить обработку».</p>
              <p>«Удалить индекс» удаляет данные для поиска и сохраняет запись документа и файл на NAS. «Удалить исходный файл» в интерфейсе недоступно.</p>
            </GuideCard>
            <GuideCard screen={accounts} title="Пользователи и назначения" onNavigate={onNavigate}>
              <p>На вкладке «Пользователи» найдите аккаунт по логину, создайте его, измените роль или подтвердите удаление. Смена роли завершает активные сессии пользователя. Собственный аккаунт удалить нельзя.</p>
              <p>На вкладке «Группы» управляйте составом. В разделе «Назначения доступа» выбирайте агент, документ или источник знаний и сохраняйте пользователей и группы. Назначения на агента и документ проверяются отдельно.</p>
            </GuideCard>
            <GuideCard screen={audit} onNavigate={onNavigate}>
              <p>Просматривайте назначенные события и переходите между страницами кнопками «Назад» и «Далее». Запись содержит время UTC, автора, тип события, объект изменения и Request ID.</p>
            </GuideCard>
            <GuideCard screen={status} onNavigate={onNavigate}>
              <p>«Обновить состояние» проверяет Backend, модель, PostgreSQL и Qdrant и обновляет счётчики очереди. Для каждого сервиса отображается его состояние.</p>
              <p>«Проверяется» — запрос выполняется, «Доступен» — проверка успешна, «Работает с ограничениями» — обнаружены проблемы, «Недоступен» — проверка не пройдена. «Неизвестно» означает, что подтверждённых данных нет. Ошибка API состояния показана отдельно от статусов сервисов.</p>
            </GuideCard>
            <GuideCard screen={limits} onNavigate={onNavigate}>
              <p>Размер файла указывается в байтах, тайм-аут модели — в секундах, параллелизм — в числе заданий. Допустимые диапазоны указаны под полями. Пустое поле возвращает настройку по умолчанию.</p>
              <p>После «Сохранить настройки» форма сверяет значения с сервером. Исправьте поля, отмеченные ошибкой. Если сохранение не подтверждено, сначала нажмите «Перечитать настройки».</p>
            </GuideCard>
          </div>
        </section>}

        <section aria-labelledby="guide-account" className="grid gap-3">
          <h3 id="guide-account" className="text-xl font-semibold">Аккаунт и ошибки</h3>
          <GuideCard screen={account} onNavigate={onNavigate}>
            <p>Проверьте текущую роль и используйте «Выйти из аккаунта» для завершения сеанса. Если сеанс истёк, войдите снова.</p>
            <p>При отказе доступа уточните назначение у администратора. Если обращаетесь за помощью по ошибке, передайте код запроса, когда он показан.</p>
          </GuideCard>
        </section>
      </div>
    </div>
  </section>;
}
