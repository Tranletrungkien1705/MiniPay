import React from 'react';

export interface VinaPageExportConfig {
  title?: string;
  screenKey?: string;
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
  route?: string;
  passLabel?: string;
  passRoute?: string;
  failLabel?: string;
  failRoute?: string;
  onPass?: { label?: string; route?: string };
  onFail?: { label?: string; route?: string };
}

export interface VinaWorkflowMapProps {
  title?: string;
  screenKey?: string;
  subtitle?: string;
  steps?: VinaWorkflowStep[];
  activeStepId?: string | null;
  onSelectStep?: ((step: VinaWorkflowStep) => void) | null;
  defaultCollapsed?: boolean;
  compact?: boolean;
}

export const VinaWorkflowMap: React.FC<VinaWorkflowMapProps>;
export const VinaFlowBackground: React.FC<{ className?: string }>;
export const VinaMarquee: React.FC<{ items: string[]; label: string }>;

export interface VinaSkyTopbarItem {
  id?: string;
  label: string;
  to?: string;
  onClick?: (item: VinaSkyTopbarItem) => void;
  end?: boolean;
  badge?: string | number;
  active?: boolean;
}

export interface VinaSkyTopbarGroup {
  id?: string;
  key?: string;
  label: string;
  direct?: boolean;
  forceDropdown?: boolean;
  to?: string;
  end?: boolean;
  badge?: string | number;
  onClick?: (item: VinaSkyTopbarItem) => void;
  items?: VinaSkyTopbarItem[];
}

export interface VinaSkyTopbarProps {
  brandName?: string;
  brandSub?: string;
  brandMark?: string;
  brandIcon?: React.ReactNode;
  onBrandClick?: (() => void) | null;
  groups?: VinaSkyTopbarGroup[];
  activeKey?: string;
  activePath?: string;
  onNavigate?: ((item: VinaSkyTopbarItem) => void) | null;
  rightSlot?: React.ReactNode;
  showAppSwitcher?: boolean;
  appSwitcherProps?: Record<string, unknown>;
  extraBrandSlot?: React.ReactNode;
}

export const VinaSkyTopbar: React.FC<VinaSkyTopbarProps>;

export const VinaKpiStrip: React.FC<any>;
export const VinaListToolbar: React.FC<any>;
export const VinaSavedViewsBar: React.FC<any>;
export const VinaFloatingBulkBar: React.FC<any>;
export const VinaAuditDiffDrawer: React.FC<any>;
export const VinaEmptyState: React.FC<any>;
export const VinaSkeletonTable: React.FC<any>;
export function computeVinaFieldDiffs(beforeObj: any, afterObj: any, fieldLabels?: Record<string, string>): any[];
