import React, { useRef } from 'react';

interface BackdropModalProps {
  variant?: 'modal' | 'drawer';
  onClose: () => void;
  children: React.ReactNode;
}

export const BackdropModal: React.FC<BackdropModalProps> = ({
  variant = 'modal',
  onClose,
  children,
}) => {
  const downOnBackdrop = useRef(false);
  return (
    <div
      className={variant === 'drawer' ? 'drawer-bg' : 'modal-bg'}
      onMouseDown={(e) => {
        downOnBackdrop.current = e.target === e.currentTarget;
      }}
      onClick={(e) => {
        if (downOnBackdrop.current && e.target === e.currentTarget) {
          onClose();
        }
        downOnBackdrop.current = false;
      }}
    >
      {children}
    </div>
  );
};
