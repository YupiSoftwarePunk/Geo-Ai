import { LogOut, UserRound } from "lucide-react";
import { useState } from "react";
import { accountsApi, apiErrorText, type Account } from "../api";

import { ErrorState } from "../components/AsyncState";
import { roleLabels } from "../api/roles";

export const AccountPage = ({ account, onLogout }: { account: Account; onLogout: () => void }) => {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  const logout = async () => {
    if (busy) return;
    setBusy(true);
    setError("");
    try { await accountsApi.logout(); onLogout(); }
    catch (error) { setError(apiErrorText(error)); }
    finally { setBusy(false); }
  };

  return (
    <section aria-labelledby="account-title" className="settings-page min-h-0 min-w-0 flex-1 overflow-y-auto page-text">
      <div className="settings-card mx-auto flex max-w-xl flex-col gap-5">
        <span className="eyebrow">ЛИЧНОЕ ПРОСТРАНСТВО</span>
        <h2 id="account-title" className="flex items-center gap-2 text-2xl font-bold"><UserRound className="size-6 shrink-0" aria-hidden="true" />Мой аккаунт</h2>
        <dl className="flex flex-col gap-3 [overflow-wrap:anywhere]">
          <div><dt className="text-sm text-(--muted)">Логин</dt><dd className="font-bold">{account.username}</dd></div>
          <div><dt className="text-sm text-(--muted)">Роль</dt><dd>{roleLabels[account.role]}</dd></div>
          <div><dt className="text-sm text-(--muted)">Дата создания</dt><dd>{new Date(account.createdAtUtc).toLocaleString("ru-RU")}</dd></div>
        </dl>
        <p className="text-sm">После выхода для доступа к чату потребуется снова войти. История сообщений сохранится в вашем аккаунте.</p>
        <button type="button" onClick={logout} disabled={busy} className="flex items-center gap-2 self-start rounded bg-(--pan-surface) px-4 py-2 button-contrast"><LogOut className="size-4" aria-hidden="true" />{busy ? "Выход…" : "Выйти из аккаунта"}</button>
        {error && <ErrorState message={error} />}
      </div>
    </section>
  );
};
