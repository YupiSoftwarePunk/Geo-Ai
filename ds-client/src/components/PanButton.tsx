import { type ReactNode } from "react";

export interface IPanButton {
  title: string;
  icon: ReactNode;
  isDetailed: boolean;
  onClick: () => void;
  type: "button" | "switch";
}

export const PanButton: React.FC<IPanButton> = ({
  title,
  icon,
  onClick,
  isDetailed,
}) => {
  return (
    <button
      type="button"
      onClick={onClick}
      aria-label={title}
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

