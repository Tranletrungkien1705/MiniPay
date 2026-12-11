import React from 'react';

export interface VinaPageExportConfig {
  title?: string;
  onExportExcel: () => Promise<void> | void;
  onExportPdf: () => Promise<void> | void;
}

export function VinaPageExportProvider(props: { children: React.ReactNode }): React.ReactElement;

export function useVinaPageExportContext(): {
  exportConfig: VinaPageExportConfig | null;
  setExportConfig: React.Dispatch<React.SetStateAction<VinaPageExportConfig | null>>;
};

export function useVinaPageExport(config: VinaPageExportConfig | null, deps?: React.DependencyList): void;

export interface VinaCopilotDrawerProps {
  apiBase?: string;
  botName?: string;
  roleLabel?: string;
  providerLabel?: string;
  suggestedPrompts?: string[];
  welcomeMessage?: string;
  authToken?: string | null;
  ssoLoginUrl?: string;
  defaultOpen?: boolean;
  onActionConfirmed?: (data: any) => void;
}

export const VinaCopilotDrawer: React.FC<VinaCopilotDrawerProps>;
export const VinaAppSwitcherButton: React.FC;
export const VinaNotifBell: React.FC;
export const VinaRowDetailHost: React.FC;
export const VinaI18nProvider: React.FC<{ children: React.ReactNode }>;
export const VinaLanguageSwitcher: React.FC<{ style?: React.CSSProperties | null }>;
export function useVinaI18n(): {
  lang: string;
  languages: string[];
  setLang: (nextLang: string) => void;
  t: (key: string, fallback?: string, vars?: Record<string, unknown> | null) => string;
  config: Record<string, string>;
  refreshI18n: () => Promise<void>;
};

export interface VinaWorkflowStep {
  id?: string;
  stepNo?: number;
  phase?: 'input' | 'process' | 'approve' | 'finance' | 'done';
  phaseLabel?: string;
  title: string;
  subtitle?: string;
  role?: string;
  roles?: string[];
  count?: number | string;
  pendingCount?: number;
  countLabel?: string;
  status?: 'ok' | 'warn' | 'danger';
  tabKey?: string;
  to?: string;
}

export interface VinaWorkflowMapProps {
  title?: string;
  subtitle?: string;
  steps?: VinaWorkflowStep[];
  activeStepId?: string | null;
  onSelectStep?: ((step: VinaWorkflowStep) => void) | null;
  defaultCollapsed?: boolean;
  compact?: boolean;
}

export const VinaWorkflowMap: React.FC<VinaWorkflowMapProps>;
