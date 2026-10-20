import { ChevronDown } from "lucide-react";
import { useState, type ReactNode } from "react";
import { PanPage, type IPanPage } from "./PanPage";
import { PanButton, type IPanButton } from "./PanButton";

export interface IPan {
  children?: ReactNode;
  pages?: IPanPage[];
  buttons?: IPanButton[];
  selectedPage?: (pageId: number) => void;
}

export const Pan: React.FC<IPan> = ({
  buttons = [],
  pages = [],
  selectedPage,
}) => {
  const [Buttons] = useState(buttons);
  const [Pages, setPages] = useState(pages);
  const [IsDetailed, setIsDetailed] = useState<boolean>(true);

  const selectPageById = (id: number) => {
    let selectedPage = Pages?.find((x) => x.isSelected === true);
    if (selectedPage) selectedPage.isSelected = false;

    selectedPage = Pages?.find((x) => x.id == id);
    if (selectedPage) selectedPage.isSelected = true;
    setPages([...Pages]);
  };

  return (
    <nav aria-label="Основная навигация" className={`app-sidebar ${IsDetailed ? "is-expanded" : "is-collapsed"}`}>
      <button
        onClick={() => {
          setIsDetailed((previous) => !previous);
        }}
        type="button"
        aria-expanded={IsDetailed}
        aria-label={IsDetailed ? "Свернуть меню" : "Развернуть меню"}
        title={IsDetailed ? "Свернуть меню" : "Развернуть меню"}
        className="sidebar-toggle"
      >
          <ChevronDown
            className={`size-10 transition-transform duration-200 ease-in-out motion-reduce:transition-none
            ${IsDetailed ? "rotate-90" : "-rotate-90"}`}
          ></ChevronDown>
      </button>
      <div className="sidebar-rule" />
      {Pages?.map((i) => (
        <PanPage
          key={i.id}
          id={i.id}
          title={i.title}
          icon={i.icon}
          isDetailed={IsDetailed}
          onClick={function (): void {
            i.onClick();
            selectPageById(i.id);
            if (selectedPage) selectedPage(i.id);
          }}
          isSelected={i.isSelected}
          containedPage={i.containedPage}
        ></PanPage>
      ))}
      <div className="sidebar-rule" />
      {Buttons?.map((i) => (
        <PanButton
          key={i.title}
          title={i.title}
          icon={i.icon}
          isDetailed={IsDetailed}
          onClick={function (): void {
            i.onClick();
          }}
          type={i.type}
        ></PanButton>
      ))}
    </nav>
  );
};
