import React from 'react';

export const VINACORE_CONSENT_POLICY_VERSION: string;

export interface VinaConsentAcceptPayload {
  userId?: string | null;
  email: string;
  fullName: string;
  phone?: string | null;
  role?: string | null;
  systemCode?: string | null;
  consentProfileAndLogin: boolean;
  consentPreferencesAndAiHistory?: boolean;
  policyVersion?: string | null;
}

export function validateVinaConsentState(consentProfileAndLogin: boolean): {
  valid: boolean;
  message: string | null;
}

export function submitVinaConsent(apiBase: string, payload: VinaConsentAcceptPayload): Promise<any>;

export interface VinaConsentCheckboxProps {
  consentProfileAndLogin?: boolean;
  consentPreferencesAndAiHistory?: boolean;
  onChangeTier1?: (checked: boolean) => void;
  onChangeTier2?: (checked: boolean) => void;
  onChange?: (state: { consentProfileAndLogin: boolean; consentPreferencesAndAiHistory: boolean }) => void;
  showError?: boolean;
  policyVersion?: string;
  disabled?: boolean;
}

export const VinaConsentCheckbox: React.FC<VinaConsentCheckboxProps>;

export interface VinaCopilotDrawerProps {
  apiBase?: string;
  botName?: string;
  roleLabel?: string;
  providerLabel?: string;
  suggestedPrompts?: string[];
  welcomeMessage?: string;
  authToken?: string | null;
  defaultOpen?: boolean;
  onActionConfirmed?: (data: any) => void;
}

export const VinaCopilotDrawer: React.FC<VinaCopilotDrawerProps>;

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
