import React, { useCallback, useEffect, useState } from 'react';
import { BrowserRouter, Navigate, Route, Routes, useNavigate } from 'react-router-dom';
import { apiFetch, getAccessToken } from './api/client';
import { LayoutShell, SessionInfo } from './components/LayoutShell';
import { VinaCopilotDrawer, VinaI18nProvider, VinaPageExportProvider } from './vinacore-ui';
import { OverviewPage } from './pages/OverviewPage';
import { BiReportsPage } from './pages/BiReportsPage';
import { PaymentsPage } from './pages/PaymentsPage';
import { PaymentDetailPage } from './pages/PaymentDetailPage';
import { RefundsPage } from './pages/RefundsPage';
import { ChargebacksPage } from './pages/ChargebacksPage';
import { ReconcilePage } from './pages/ReconcilePage';
import { ReconcileDetailPage } from './pages/ReconcileDetailPage';
import { SettlementsPage } from './pages/SettlementsPage';
import { SettlementDetailPage } from './pages/SettlementDetailPage';
import { MastersPage } from './pages/MastersPage';
import { WebhooksPage } from './pages/WebhooksPage';
import { DlqInspectorPage } from './pages/DlqInspectorPage';
import { FeeAuditPage } from './pages/FeeAuditPage';
import { DunningCenterPage, DunningSchedulesPage } from './pages/DunningCenterPage';
import { RecurringInvoicesPage } from './pages/RecurringInvoicesPage';

function AppRoutes() {
  const navigate = useNavigate();
  const [session, setSession] = useState<SessionInfo | null>(null);
  const [flash, setFlash] = useState<{ text: string; ok: boolean } | null>(null);
  const [ssoError, setSsoError] = useState('');
  const [refreshTick, setRefreshTick] = useState(0);
  const [createPaySig, setCreatePaySig] = useState(0);
  const [uploadRecSig, setUploadRecSig] = useState(0);

  const onFlash = useCallback((text: string, ok = true) => {
    if (!text) {
      setFlash(null);
      return;
    }
    setFlash({ text, ok });
  }, []);

  useEffect(() => {
    if (!flash) return;
    const t = setTimeout(() => setFlash(null), 5000);
    return () => clearTimeout(t);
  }, [flash]);

  const loadSession = useCallback(async () => {
    try {
      const s = await apiFetch<SessionInfo>('/api/auth/session');
      setSession(s);
    } catch {
      setSession({ authenticated: false });
    }
    setRefreshTick((x) => x + 1);
  }, []);

  useEffect(() => {
    const sp = new URLSearchParams(window.location.search);
    const err = sp.get('sso_error');
    if (err) {
      setSsoError(err);
      sp.delete('sso_error');
      const qs = sp.toString();
      window.history.replaceState({}, '', `${window.location.pathname}${qs ? `?${qs}` : ''}${window.location.hash}`);
    }
    loadSession();
  }, [loadSession]);

  const bump = () => setRefreshTick((x) => x + 1);

  return (
    <LayoutShell
      session={session}
      onSessionChange={loadSession}
      flash={flash}
      ssoError={ssoError}
      onFlash={onFlash}
      onQuickCreatePay={() => {
        navigate('/payments');
        setCreatePaySig((x) => x + 1);
      }}
      onQuickUploadStatement={() => {
        navigate('/reconcile');
        setUploadRecSig((x) => x + 1);
      }}
    >
      <Routes>
        <Route path="/" element={<OverviewPage authenticated={session?.authenticated === true} sessionLoaded={session !== null} onFlash={onFlash} refreshTick={refreshTick} />} />
        <Route path="/bi-reports" element={<BiReportsPage onFlash={onFlash} refreshTick={refreshTick} />} />
        <Route
          path="/payments"
          element={
            <PaymentsPage
              onFlash={onFlash}
              refreshTick={refreshTick}
              onChanged={bump}
              openCreateSignal={createPaySig}
            />
          }
        />
        <Route
          path="/payments/:id"
          element={<PaymentDetailPage onFlash={onFlash} refreshTick={refreshTick} onChanged={bump} />}
        />
        <Route path="/refunds" element={<RefundsPage onFlash={onFlash} refreshTick={refreshTick} onChanged={bump} />} />
        <Route path="/chargebacks" element={<ChargebacksPage onFlash={onFlash} refreshTick={refreshTick} onChanged={bump} />} />
        <Route
          path="/reconcile"
          element={
            <ReconcilePage
              onFlash={onFlash}
              refreshTick={refreshTick}
              onChanged={bump}
              openUploadSignal={uploadRecSig}
            />
          }
        />
        <Route
          path="/reconcile/:id"
          element={<ReconcileDetailPage onFlash={onFlash} refreshTick={refreshTick} onChanged={bump} />}
        />
        <Route path="/settlements" element={<SettlementsPage onFlash={onFlash} refreshTick={refreshTick} onChanged={bump} />} />
        <Route
          path="/settlements/:id"
          element={<SettlementDetailPage onFlash={onFlash} refreshTick={refreshTick} onChanged={bump} />}
        />
        <Route path="/webhooks" element={<WebhooksPage onFlash={onFlash} refreshTick={refreshTick} />} />
        <Route path="/webhook-dlq" element={<DlqInspectorPage onFlash={onFlash} refreshTick={refreshTick} />} />
        <Route path="/webhooks/dlq" element={<DlqInspectorPage onFlash={onFlash} refreshTick={refreshTick} />} />
        <Route path="/fee-audit" element={<FeeAuditPage onFlash={onFlash} refreshTick={refreshTick} />} />
        <Route path="/recurring-billing" element={<RecurringInvoicesPage onFlash={onFlash} refreshTick={refreshTick} onChanged={bump} />} />
        <Route path="/subscriptions" element={<Navigate to="/recurring-billing" replace />} />
        <Route path="/dunning" element={<DunningCenterPage onFlash={onFlash} refreshTick={refreshTick} onChanged={bump} />} />
        <Route path="/dunning/schedules" element={<DunningSchedulesPage onFlash={onFlash} onUpdated={bump} />} />

        <Route path="/masters/merchants" element={<MastersPage key="merchants" session={session} masterKey="merchants" onFlash={onFlash} />} />
        <Route path="/masters/bank-accounts" element={<MastersPage key="bank-accounts" session={session} masterKey="bank-accounts" onFlash={onFlash} />} />
        <Route path="/masters/channels" element={<MastersPage key="channels" session={session} masterKey="channels" onFlash={onFlash} />} />
        <Route path="/masters/fee-schedules" element={<MastersPage key="fee-schedules" session={session} masterKey="fee-schedules" onFlash={onFlash} />} />
        <Route path="/masters/settlement-schedules" element={<MastersPage key="settlement-schedules" session={session} masterKey="settlement-schedules" onFlash={onFlash} />} />
        <Route path="/masters/bank-parsers" element={<MastersPage key="bank-parsers" session={session} masterKey="bank-parsers" onFlash={onFlash} />} />
        <Route path="/masters/reason-codes" element={<MastersPage key="reason-codes" session={session} masterKey="reason-codes" onFlash={onFlash} />} />
        <Route path="/masters/risk-rules" element={<MastersPage key="risk-rules" session={session} masterKey="risk-rules" onFlash={onFlash} />} />

        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
      <VinaCopilotDrawer
        key={session?.authenticated ? 'auth' : 'guest'}
        botName="PayOpsCopilot"
        roleLabel={session?.roles?.length ? session.roles.join(', ') : 'Thủ quỹ · Đối soát · Admin'}
        providerLabel="Gemini 3.5 Flash"
        authToken={getAccessToken() || null}
        ssoLoginUrl={session?.ssoLoginUrl || '/api/auth/sso/login'}
        suggestedPrompts={[
          'Kiểm tra số dư Escrow và Rolling Reserve hiện tại',
          'Liệt kê các dòng sao kê ngân hàng chưa khớp đối soát',
          'Tạo mã VietQR 2.500.000đ cho đơn ORD-2026 ngân hàng VCB',
          'Chạy kiểm toán phí ngân hàng MDR',
        ]}
        welcomeMessage="Xin chào! Tôi là PayOpsCopilot (Gemini 3.5 Flash AI) — kiểm tra số dư Escrow TT40, liệt kê dòng sao kê chưa khớp, tạo VietQR EMVCo và chạy kiểm toán phí MDR (luôn có Thẻ Xác Nhận trước khi ghi DB)."
        onActionConfirmed={bump}
      />
    </LayoutShell>
  );
}

export default function App() {
  return (
    <VinaI18nProvider>
      <BrowserRouter>
        <VinaPageExportProvider>
          <AppRoutes />
        </VinaPageExportProvider>
      </BrowserRouter>
    </VinaI18nProvider>
  );
}
