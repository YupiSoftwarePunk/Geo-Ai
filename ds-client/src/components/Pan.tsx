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
  const [Buttons, setButtons] = useState(buttons);
  const [Pages, setPages] = useState(pages);
  const [IsDetailed, setIsDetailed] = useState<boolean>(false);

  const selectPageById = (id: number) => {
    let selectedPage = Pages?.find((x) => x.isSelected === true);
    if (selectedPage) selectedPage.isSelected = false;

    selectedPage = Pages?.find((x) => x.id == id);
    if (selectedPage) selectedPage.isSelected = true;
    setPages([...Pages]);
  };

  return (
    <div
      className="flex w-fit shrink-0 flex-col overflow-hidden
    py-2 text-xl 
    text-[var(--white)] bg-[var(--pan-surface)] 
    shadow-2xl"
    >
      <button
        onClick={() => {
          setIsDetailed((previous) => !previous);
        }}
        type="button"
        aria-expanded={IsDetailed}
        aria-label={IsDetailed ? "Collapse sidebar" : "Expand sidebar"}
        className="flex group px-2 "
      >
        <div
          className="rounded-md transition-all w-full justify-items-end
            group-hover:bg-[var(--pan-hover)]
            group-active:bg-[var(--pan-active)]"
        >
          <ChevronDown
            className={`size-10 transition-transform duration-200 ease-in-out motion-reduce:transition-none
            ${IsDetailed ? "rotate-90" : "-rotate-90"}`}
          ></ChevronDown>
        </div>
      </button>
      <div className="bg-[var(--white)] h-px rounded-2xl mx-3"></div>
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
      <div className="bg-[var(--white)] h-px rounded-2xl mx-3"></div>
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
    </div>
  );
};
