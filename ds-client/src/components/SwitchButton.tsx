import { useState, type ReactNode } from "react";

interface ISwitchButton {
  title: string;
  startState?: boolean;
  onClick: (state: boolean) => void;
  icon: ReactNode;
  disabled: boolean;
}
export const SwitchButton: React.FC<ISwitchButton> = ({
  startState = false,
  title,
  onClick,
  icon,
  disabled,
}) => {
  const [State, setState] = useState<boolean>(startState);
  return (
    <button
      onClick={() => {
        if (!disabled) {
          setState(!State);
          onClick(!State);
        }
      }}
      type="button"
      disabled={disabled}
      aria-pressed={State}
      className={`flex gap-1 border rounded-md px-2 py-1 transition-all
        ${State ? "button-contrast bg-(--pan-surface)" : "border-(--input-border)"}
        ${disabled ? "" : ""}`}
    >
      <p
        className={`flex gap-2 text-[13px] self-center font-bold
      ${State ? "text-(--white)" : ""}`}
      >
        {icon}
        {title}
      </p>
    </button>
  );
};
