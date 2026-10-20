import { useLayoutEffect, useRef, useState, type ReactNode } from "react";

export interface IPanPage {
  id: number;
  title: string;
  icon: ReactNode;
  onClick: () => void;
  isDetailed: boolean;
  isSelected: boolean;
  containedPage: ReactNode;
}

export const PanPage: React.FC<IPanPage> = ({
  title,
  icon,
  onClick,
  isDetailed,
  isSelected,
}) => {
  const labelRef = useRef<HTMLSpanElement>(null);
  const [labelWidth, setLabelWidth] = useState(0);

  useLayoutEffect(() => {
    const label = labelRef.current;
    if (!label) return;

    const measureLabel = () =>
      setLabelWidth(label.getBoundingClientRect().width + 10);
    measureLabel();
    const observer = new ResizeObserver(measureLabel);
    observer.observe(label);
    return () => observer.disconnect();
  }, []);
  return (
    <button
      type="button"
      onClick={() => {
        onClick();
      }}
      aria-label={title}
      aria-current={isSelected ? "page" : undefined}
      title={title}
      className="sidebar-link flex group px-2"
    >
      <div
        className="flex rounded-md w-full transition-all relative group
            group-hover:bg-[var(--pan-hover)]
            group-active:bg-[var(--pan-active)]"
      >
        <div
          className={`${isSelected ? "w-1" : "w-0 group-hover:w-0.5"} absolute rounded-2xl right-full top-0 bottom-0 bg-[var(--white)] transition-all`}
        ></div>
        {icon}
        <p
          aria-hidden={!isDetailed}
          className="min-w-0 flex shrink-0 self-center overflow-hidden transition-[width,opacity] duration-200 ease-in-out motion-reduce:transition-none"
          style={{
            width: isDetailed ? labelWidth : 0,
            opacity: isDetailed ? 1 : 0,
          }}
        >
          <span ref={labelRef} className="inline-block mr-2 whitespace-nowrap">
            {title}
          </span>
        </p>
      </div>
    </button>
  );
};
