import { type ReactNode } from "react";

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
  return (
    <button
      type="button"
      onClick={() => {
        onClick();
      }}
      aria-label={title}
      aria-current={isSelected ? "page" : undefined}
      title={title}
      className="sidebar-link"
    >
      <div
        className="sidebar-link-content"
      >
        {icon}
        <span hidden={!isDetailed} className="sidebar-link-label">{title}</span>
      </div>
    </button>
  );
};
