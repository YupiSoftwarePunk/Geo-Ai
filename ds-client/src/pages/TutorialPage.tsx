import {
  BookOpen,
  ChevronDown,
  Copy,
  FileSearchCornerIcon,
  Loader2,
  MessageSquare,
  SendHorizonal,
} from "lucide-react";

const controls = [
  {
    icon: SendHorizonal,
    title: "Отправить сообщение",
    description:
      "Введите вопрос в поле внизу чата и нажмите кнопку со стрелкой справа. Пустое сообщение отправить нельзя.",
  },
  {
    icon: FileSearchCornerIcon,
    title: "Использовать библиотеку",
    description:
      "Включите эту опцию перед отправкой, чтобы бот искал ответ в доступных документах. Включённая кнопка выделена цветом. Выключите её для обычного разговора с ботом.",
  },
  {
    icon: Loader2,
    title: "Дождаться ответа",
    description:
      "Вращающийся значок означает, что бот готовит ответ. Пока идёт запрос, отправка сообщений и переключение библиотеки временно недоступны.",
  },
  {
    icon: Copy,
    title: "Скопировать ответ или вопрос",
    description:
      "Нажмите значок двух листов в правом верхнем углу сообщения. В буфер обмена попадёт только текст сообщения.",
  },
  {
    icon: ChevronDown,
    title: "Посмотреть источники",
    description:
      "Под ответом нажмите «Источники и ограничения», если сервер вернул сведения о документах. Исходный файл скачивается через сервер с проверкой доступа.",
  },
  {
    icon: MessageSquare,
    title: "Вернуться к разговору",
    description:
      "Нажмите значок чата слева. Переключение между чатом и этой инструкцией сохраняет введённый текст. Старые сообщения можно открыть кнопкой «Загрузить предыдущие сообщения» над историей.",
  },
];

export const TutorialPage = () => (
  <section
    aria-labelledby="tutorial-title"
    className="tutorial-page flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden page-text"
  >
    <header className="workspace-header shrink-0">
      <div><span className="eyebrow">НЕБОЛЬШОЙ ПУТЕВОДИТЕЛЬ</span>
      <h2
        id="tutorial-title"
        className="flex items-center gap-2 text-2xl font-bold"
      >
        <BookOpen className="size-6 shrink-0" aria-hidden="true" />
        Как пользоваться чатом
      </h2>
      <p className="mt-1 text-sm">
        Задайте вопрос, выберите режим и дождитесь ответа.
      </p>
      </div>
    </header>
    <div className="tutorial-content min-h-0 flex-1 overflow-y-auto">
      <div className="mx-auto max-w-3xl">
        <ol className="flex flex-col gap-4">
          {controls.map(({ icon: Icon, title, description }, index) => (
            <li
              key={title}
              className="flex gap-3 border-b border-(--input-border) pb-4 last:border-0"
            >
              <Icon className="mt-1 size-5 shrink-0" aria-hidden="true" />
              <div className="min-w-0">
                <h3 className="font-bold">
                  {index + 1}. {title}
                </h3>
                <p className="mt-1 text-sm leading-relaxed">{description}</p>
              </div>
            </li>
          ))}
        </ol>
        <p className="mt-4 rounded-md bg-(--terracotta-soft) p-3 text-sm">
          Кнопка вверху боковой панели раскрывает названия вкладок. Если запрос
          не удался, сообщение об ошибке появится над полем ввода; кнопка
          «Повторить» заново загрузит историю, сохранив введённый текст.
        </p>
      </div>
    </div>
  </section>
);
