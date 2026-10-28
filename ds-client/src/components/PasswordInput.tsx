import { useId, useState, type InputHTMLAttributes } from "react";
import { Eye, EyeOff } from "lucide-react";

export const PasswordInput = ({ id, className = "", value, disabled, ...props }: Omit<InputHTMLAttributes<HTMLInputElement>, "type">) => {
  const generatedId = useId();
  const inputId = id ?? generatedId;
  const [visible, setVisible] = useState(false);
  const [previousValue, setPreviousValue] = useState(value);

  if (value !== previousValue) {
    setPreviousValue(value);
    if (!value) setVisible(false);
  }

  return (
    <span className="password-field">
      <input {...props} id={inputId} type={visible ? "text" : "password"} value={value} disabled={disabled} className={className} />
      <button type="button" className="password-toggle" disabled={disabled}
        aria-label={visible ? "Скрыть пароль" : "Показать пароль"} aria-controls={inputId}
        onClick={() => setVisible((current) => !current)}>
        {visible ? <EyeOff aria-hidden="true" /> : <Eye aria-hidden="true" />}
      </button>
    </span>
  );
};
