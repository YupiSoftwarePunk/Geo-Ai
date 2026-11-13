import { BookSearch, PanelLeft } from "lucide-react";
import { useRef, useState, type ReactNode } from "react";
import { PanPage, type IPanPage } from "./PanPage";
import { PanButton, type IPanButton } from "./PanButton";

export interface IPan {
  children?: ReactNode;
  pages?: IPanPage[];
  buttons?: IPanButton[];
  selectedPage?: (pageId: number) => void;
  footerPage?: IPanPage;
  accountName?: string;
  accountRole?: string;
}

export const Pan: React.FC<IPan> = ({
  buttons = [],
  pages = [],
  selectedPage,
  footerPage,
  accountName,
  accountRole,
}) => {
  const [isDetailed, setIsDetailed] = useState(
    () => !window.matchMedia("(max-width: 760px)").matches,
  );
  const toggle = useRef<HTMLButtonElement>(null);
  const closeMenu = () => {
    setIsDetailed(false);
    toggle.current?.focus();
  };
  const activatePage = (page: IPanPage) => {
    page.onClick();
    selectedPage?.(page.id);
    if (window.matchMedia("(max-width: 760px)").matches) setIsDetailed(false);
  };

  return (
    <>
      {isDetailed && (
        <button
          type="button"
          className="sidebar-backdrop"
          aria-label="Закрыть меню"
          tabIndex={-1}
          onClick={closeMenu}
        />
      )}
      <nav
        aria-label="Основная навигация"
        onKeyDown={(event) => {
          if (isDetailed && event.key === "Escape") {
            event.preventDefault();
            closeMenu();
          }
        }}
        onBlur={event => {
          if (isDetailed && event.relatedTarget && !event.currentTarget.contains(event.relatedTarget)
            && window.matchMedia("(max-width: 760px)").matches) setIsDetailed(false);
        }}
        className={`app-sidebar ${isDetailed ? "is-expanded" : "is-collapsed"}`}
      >
        <div className="sidebar-brand">
          <span className="brand-mark">
            <BookSearch size={23} strokeWidth={1.7} aria-hidden="true" />
          </span>
          {isDetailed && <span className="brand-name">Doc Reader</span>}
          <button
            ref={toggle}
            onClick={() => setIsDetailed((previous) => !previous)}
            type="button"
            aria-expanded={isDetailed}
            aria-label={isDetailed ? "Свернуть меню" : "Развернуть меню"}
            title={isDetailed ? "Свернуть меню" : "Развернуть меню"}
            className="sidebar-toggle"
          >
            <PanelLeft size={17} aria-hidden="true" />
          </button>
        </div>
        <div className="sidebar-section-label" aria-hidden="true">
          {isDetailed ? "Рабочее пространство" : ""}
        </div>
        {pages.map((page) => (
          <PanPage
            {...page}
            key={page.id}
            isDetailed={isDetailed}
            onClick={() => activatePage(page)}
          />
        ))}
        {buttons.map((button) => (
          <PanButton {...button} key={button.title} isDetailed={isDetailed} />
        ))}
        <div className="sidebar-footer">
          {footerPage && (
            <PanPage
              {...footerPage}
              isDetailed={isDetailed}
              icon={
                <span className="account-avatar" aria-hidden="true">
                  {accountName?.slice(0, 1).toLocaleUpperCase() || "U"}
                </span>
              }
              onClick={() => activatePage(footerPage)}
            />
          )}
          {isDetailed && (
            <div className="sidebar-account-meta">
              <span title={accountName}>{accountName}</span>
              <small>{accountRole}</small>
            </div>
          )}
        </div>
      </nav>
    </>
  );
};
