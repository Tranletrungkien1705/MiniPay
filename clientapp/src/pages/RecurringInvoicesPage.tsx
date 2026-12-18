import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { apiFetch, downloadBinary, fmtDate, fmtMoney } from '../api/client';
import { BackdropModal } from '../components/BackdropModal';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';
import { useVinaPageExport } from '../vinacore-ui';

export interface SubscriptionPlanItem {
  id: number;
  orgId: string;
  planCode: string;
  planName: string;
  description: string;
  intervalUnit: 'Weekly' | 'Monthly' | 'Quarterly' | 'Yearly' | string;
  intervalCount: number;
  amountVnd: number;
  trialDays: number;
  autoRenew: boolean;
  isActive: boolean;
  createdAtUtc: string;
}

export interface BillingScheduleItem {
  id: number;
  orgId: string;
  scheduleCode: string;
  subscriptionPlanId: number | null;
  planCode: string;
  planName: string;
  customerName: string;
  customerEmail: string;
  customerTaxCode: string;
  amountVnd: number;
  intervalUnit: 'Weekly' | 'Monthly' | 'Quarterly' | 'Yearly' | string;
  intervalCount: number;
  dayOfMonth: number;
  status: 'Active' | 'Paused' | 'Cancelled' | 'PastDue' | string;
  autoRenew: boolean;
  autoIssuePaymentLink: boolean;
  nextRunAtUtc: string;
  lastRunAtUtc: string | null;
  totalRunsCount: number;
  totalBilledVnd: number;
  pauseReason: string;
  pausedAtUtc: string | null;
  createdAtUtc: string;
  updatedAtUtc: string;
}

export interface RecurringInvoiceItem {
  id: number;
  orgId: string;
  billingScheduleId: number;
  scheduleCode: string;
  invoiceCode: string;
  customerName: string;
  periodLabel: string;
  amountVnd: number;
  vatAmountVnd: number;
  totalAmountVnd: number;
  paymentIntentId: number | null;
  paymentTxnRef: string;
  paymentLinkUrl: string;
  status: 'Issued' | 'Paid' | 'Overdue' | 'Cancelled' | string;
  issuedAtUtc: string;
  dueAtUtc: string;
  paidAtUtc: string | null;
}

export interface RecurringRunHistoryItem {
  id: number;
  orgId: string;
  billingScheduleId: number | null;
  runBatchCode: string;
  triggerMode: string;
  evaluatedCount: number;
  generatedCount: number;
  totalBilledVnd: number;
  status: string;
  summaryNote: string;
  executedBy: string;
  executedAtUtc: string;
}

interface SchedulesSummary {
  totalSchedules: number;
  activeCount: number;
  pausedCount: number;
  dueCount: number;
  upcoming7dCount: number;
  mrrVnd: number;
  arrVnd: number;
  totalBilledVnd: number;
  totalInvoicesCount: number;
}

interface ForecastPoint {
  month: string;
  label: string;
  scheduledRevenueVnd: number;
  normalizedMrrVnd: number;
  expectedRenewals: number;
  projectedWithVatVnd: number;
}

interface ForecastResponse {
  mrrVnd: number;
  arrVnd: number;
  activeSubscriptions: number;
  pausedSubscriptions: number;
  totalHorizonRevenueVnd: number;
  months: number;
  timeline: ForecastPoint[];
}

export interface BillingCycleConfig {
  intervalUnit: string;
  intervalCount: number;
  dayOfMonth: number;
  autoRenew: boolean;
  autoIssuePaymentLink: boolean;
}

const INTERVAL_LABELS: Record<string, string> = {
  Weekly: 'Hàng tuần',
  Monthly: 'Hàng tháng',
  Quarterly: 'Hàng quý',
  Yearly: 'Hàng năm',
};

function scheduleStatusBadge(status: string): { label: string; cls: string } {
  switch (status) {
    case 'Active':
      return { label: 'Đang hoạt động', cls: 'badge ok' };
    case 'Paused':
      return { label: 'Tạm dừng', cls: 'badge warn' };
    case 'PastDue':
      return { label: 'Quá hạn gia hạn', cls: 'badge err' };
    case 'Cancelled':
      return { label: 'Đã hủy', cls: 'badge' };
    default:
      return { label: status, cls: 'badge' };
  }
}

function invoiceStatusBadge(status: string): { label: string; cls: string } {
  switch (status) {
    case 'Paid':
      return { label: 'Đã thu (Paid)', cls: 'badge ok' };
    case 'Issued':
      return { label: 'Chờ thanh toán', cls: 'badge info' };
    case 'Overdue':
      return { label: 'Quá hạn', cls: 'badge err' };
    default:
      return { label: status, cls: 'badge' };
  }
}

function computePreviewDates(cfg: BillingCycleConfig, count = 3): string[] {
  const dates: string[] = [];
  const now = new Date();
  let cur = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), Math.min(28, Math.max(1, cfg.dayOfMonth || 1)), 9, 0, 0));
  if (cur <= now) {
    cur = stepDate(cur, cfg.intervalUnit, Math.max(1, cfg.intervalCount), cfg.dayOfMonth);
  }
  for (let i = 0; i < count; i += 1) {
    dates.push(cur.toLocaleDateString('vi-VN', { day: '2-digit', month: '2-digit', year: 'numeric' }));
    cur = stepDate(cur, cfg.intervalUnit, Math.max(1, cfg.intervalCount), cfg.dayOfMonth);
  }
  return dates;
}

function stepDate(from: Date, unit: string, count: number, dayOfMonth: number): Date {
  const next = new Date(from.getTime());
  const step = Math.max(1, count);
  switch (unit) {
    case 'Weekly':
      next.setUTCDate(next.getUTCDate() + 7 * step);
      return next;
    case 'Quarterly':
      next.setUTCMonth(next.getUTCMonth() + 3 * step);
      next.setUTCDate(Math.min(28, Math.max(1, dayOfMonth || 1)));
      return next;
    case 'Yearly':
      next.setUTCFullYear(next.getUTCFullYear() + step);
      next.setUTCDate(Math.min(28, Math.max(1, dayOfMonth || 1)));
      return next;
    default:
      next.setUTCMonth(next.getUTCMonth() + step);
      next.setUTCDate(Math.min(28, Math.max(1, dayOfMonth || 1)));
      return next;
  }
}

export const BillingCycleBuilder: React.FC<{
  value: BillingCycleConfig;
  onChange: (next: BillingCycleConfig) => void;
}> = ({ value, onChange }) => {
  const previewDates = useMemo(() => computePreviewDates(value, 3), [value]);

  return (
    <div
      className="card"
      style={{
        marginBottom: 0,
        padding: 12,
        background: 'var(--surface-subtle)',
        borderColor: 'var(--brand-border)',
      }}
    >
      <div style={{ fontSize: 12, fontWeight: 700, color: 'var(--brand)', marginBottom: 8 }}>
        Bộ dựng Chu kỳ Thu phí Tự động (Billing Cycle Builder)
      </div>
      <div className="form-grid">
        <div className="field">
          <label>Đơn vị chu kỳ</label>
          <select
            className="select"
            value={value.intervalUnit}
            onChange={(e) => onChange({ ...value, intervalUnit: e.target.value })}
          >
            <option value="Weekly">Hàng tuần (Weekly)</option>
            <option value="Monthly">Hàng tháng (Monthly)</option>
            <option value="Quarterly">Hàng quý (Quarterly)</option>
            <option value="Yearly">Hàng năm (Yearly)</option>
          </select>
        </div>
        <div className="field">
          <label>Bước lặp (mỗi N chu kỳ)</label>
          <input
            type="number"
            min={1}
            max={12}
            className="input"
            value={value.intervalCount}
            onChange={(e) => onChange({ ...value, intervalCount: Math.max(1, Number(e.target.value) || 1) })}
          />
        </div>
        <div className="field">
          <label>Ngày chốt hóa đơn trong tháng (1–28)</label>
          <input
            type="number"
            min={1}
            max={28}
            className="input"
            value={value.dayOfMonth}
            onChange={(e) => onChange({ ...value, dayOfMonth: Math.min(28, Math.max(1, Number(e.target.value) || 1)) })}
          />
        </div>
        <div className="field" style={{ justifyContent: 'center', gap: 6 }}>
          <label style={{ display: 'flex', alignItems: 'center', gap: 8, cursor: 'pointer', margin: 0 }}>
            <input
              type="checkbox"
              checked={value.autoRenew}
              onChange={(e) => onChange({ ...value, autoRenew: e.target.checked })}
            />
            <span>Tự động gia hạn (Auto-Renew Worker)</span>
          </label>
          <label style={{ display: 'flex', alignItems: 'center', gap: 8, cursor: 'pointer', margin: 0 }}>
            <input
              type="checkbox"
              checked={value.autoIssuePaymentLink}
              onChange={(e) => onChange({ ...value, autoIssuePaymentLink: e.target.checked })}
            />
            <span>Tự sinh VietQR &amp; PayLink khi phát hành</span>
          </label>
        </div>
      </div>

      <div style={{ marginTop: 10, display: 'flex', flexWrap: 'wrap', gap: 6, alignItems: 'center' }}>
        <span className="muted" style={{ fontSize: 11.5 }}>3 kỳ thu dự kiến tiếp theo:</span>
        {previewDates.map((d, idx) => (
          <span key={d} className="badge primary">
            Kỳ {idx + 1}: {d}
          </span>
        ))}
      </div>
    </div>
  );
};

export interface ScheduleFormValues {
  id?: number;
  subscriptionPlanId: number | null;
  planCode: string;
  planName: string;
  customerName: string;
  customerEmail: string;
  customerTaxCode: string;
  amountVnd: number;
  cycle: BillingCycleConfig;
}

export const SubscriptionScheduleModal: React.FC<{
  open: boolean;
  initial: BillingScheduleItem | null;
  plans: SubscriptionPlanItem[];
  saving: boolean;
  onClose: () => void;
  onSave: (form: ScheduleFormValues) => Promise<void>;
}> = ({ open, initial, plans, saving, onClose, onSave }) => {
  const [form, setForm] = useState<ScheduleFormValues>({
    subscriptionPlanId: null,
    planCode: 'PLAN-PRO-M',
    planName: 'Gói Cổng Thanh toán Pro (Tháng)',
    customerName: '',
    customerEmail: '',
    customerTaxCode: '',
    amountVnd: 2500000,
    cycle: {
      intervalUnit: 'Monthly',
      intervalCount: 1,
      dayOfMonth: 1,
      autoRenew: true,
      autoIssuePaymentLink: true,
    },
  });

  useEffect(() => {
    if (!open) return;
    if (initial) {
      setForm({
        id: initial.id,
        subscriptionPlanId: initial.subscriptionPlanId,
        planCode: initial.planCode,
        planName: initial.planName,
        customerName: initial.customerName,
        customerEmail: initial.customerEmail,
        customerTaxCode: initial.customerTaxCode,
        amountVnd: initial.amountVnd,
        cycle: {
          intervalUnit: initial.intervalUnit,
          intervalCount: initial.intervalCount,
          dayOfMonth: initial.dayOfMonth,
          autoRenew: initial.autoRenew,
          autoIssuePaymentLink: initial.autoIssuePaymentLink,
        },
      });
    } else {
      const firstPlan = plans[0];
      setForm({
        subscriptionPlanId: firstPlan?.id ?? null,
        planCode: firstPlan?.planCode ?? 'PLAN-PRO-M',
        planName: firstPlan?.planName ?? 'Gói Thuê bao Chuẩn',
        customerName: '',
        customerEmail: '',
        customerTaxCode: '',
        amountVnd: firstPlan?.amountVnd ?? 2500000,
        cycle: {
          intervalUnit: firstPlan?.intervalUnit ?? 'Monthly',
          intervalCount: firstPlan?.intervalCount ?? 1,
          dayOfMonth: 1,
          autoRenew: firstPlan?.autoRenew ?? true,
          autoIssuePaymentLink: true,
        },
      });
    }
  }, [open, initial, plans]);

  if (!open) return null;

  const applyPlan = (planIdStr: string) => {
    const pid = Number(planIdStr);
    const chosen = plans.find((p) => p.id === pid);
    if (!chosen) return;
    setForm((prev) => ({
      ...prev,
      subscriptionPlanId: chosen.id,
      planCode: chosen.planCode,
      planName: chosen.planName,
      amountVnd: chosen.amountVnd,
      cycle: {
        ...prev.cycle,
        intervalUnit: chosen.intervalUnit,
        intervalCount: chosen.intervalCount,
        autoRenew: chosen.autoRenew,
      },
    }));
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    await onSave(form);
  };

  return (
    <BackdropModal onClose={onClose}>
      <div className="modal" style={{ width: 'min(700px, 96vw)' }}>
        <div className="modal-head">
          <h3>{initial ? `Cập nhật Lịch thu ${initial.scheduleCode}` : 'Tạo Lịch thu & Thuê bao Định kỳ'}</h3>
          <button type="button" className="btn gray xs" onClick={onClose}>Đóng</button>
        </div>
        <form onSubmit={handleSubmit}>
          <div className="modal-body" style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <div className="form-grid">
              <div className="field">
                <label>Chọn Gói thuê bao mẫu (Subscription Plan)</label>
                <select
                  className="select"
                  value={form.subscriptionPlanId ?? ''}
                  onChange={(e) => applyPlan(e.target.value)}
                >
                  <option value="">-- Tùy chỉnh tự do --</option>
                  {plans.map((p) => (
                    <option key={p.id} value={p.id}>
                      {p.planCode} · {p.planName} ({fmtMoney(p.amountVnd)})
                    </option>
                  ))}
                </select>
              </div>
              <div className="field">
                <label>Tên gói / Nội dung thu định kỳ *</label>
                <input
                  className="input"
                  required
                  value={form.planName}
                  onChange={(e) => setForm({ ...form, planName: e.target.value })}
                />
              </div>
              <div className="field">
                <label>Tên khách hàng / Đối tác *</label>
                <input
                  className="input"
                  required
                  placeholder="VD: Công ty TNHH Thương mại An Phát"
                  value={form.customerName}
                  onChange={(e) => setForm({ ...form, customerName: e.target.value })}
                />
              </div>
              <div className="field">
                <label>Email nhận hóa đơn định kỳ</label>
                <input
                  type="email"
                  className="input"
                  placeholder="ketoan@doanhnghiep.vn"
                  value={form.customerEmail}
                  onChange={(e) => setForm({ ...form, customerEmail: e.target.value })}
                />
              </div>
              <div className="field">
                <label>Mã số thuế (MST)</label>
                <input
                  className="input"
                  placeholder="0108991234"
                  value={form.customerTaxCode}
                  onChange={(e) => setForm({ ...form, customerTaxCode: e.target.value })}
                />
              </div>
              <div className="field">
                <label>Giá trị mỗi kỳ trước VAT (VND) *</label>
                <input
                  type="number"
                  min={1000}
                  step={1000}
                  className="input"
                  required
                  value={form.amountVnd}
                  onChange={(e) => setForm({ ...form, amountVnd: Number(e.target.value) })}
                />
              </div>
            </div>

            <BillingCycleBuilder
              value={form.cycle}
              onChange={(nextCycle) => setForm({ ...form, cycle: nextCycle })}
            />
          </div>
          <div className="modal-foot">
            <button type="button" className="btn gray sm" onClick={onClose}>Hủy</button>
            <button type="submit" className="btn sm" disabled={saving}>
              {saving ? 'Đang lưu...' : initial ? 'Lưu thay đổi' : 'Kích hoạt lịch thu định kỳ'}
            </button>
          </div>
        </form>
      </div>
    </BackdropModal>
  );
};

export const PauseResumeSubscription: React.FC<{
  schedule: BillingScheduleItem;
  busy: boolean;
  onPause: (schedule: BillingScheduleItem, reason: string) => Promise<void>;
  onResume: (schedule: BillingScheduleItem) => Promise<void>;
}> = ({ schedule, busy, onPause, onResume }) => {
  const [promptOpen, setPromptOpen] = useState(false);
  const [reason, setReason] = useState('Khách hàng yêu cầu tạm ngưng chu kỳ kế tiếp');

  if (schedule.status === 'Paused') {
    return (
      <button
        type="button"
        className="btn xs ok"
        disabled={busy}
        onClick={() => onResume(schedule)}
      >
        {busy ? 'Đang mở...' : 'Tiếp tục (Resume)'}
      </button>
    );
  }

  return (
    <>
      <button
        type="button"
        className="btn xs gray"
        disabled={busy}
        onClick={() => setPromptOpen(true)}
      >
        Tạm dừng
      </button>

      {promptOpen && (
        <BackdropModal onClose={() => setPromptOpen(false)}>
          <div className="modal" style={{ width: 'min(460px, 95vw)' }}>
            <div className="modal-head">
              <h3>Tạm dừng Thuê bao {schedule.scheduleCode}</h3>
              <button type="button" className="btn gray xs" onClick={() => setPromptOpen(false)}>Đóng</button>
            </div>
            <div className="modal-body">
              <div className="muted" style={{ marginBottom: 8 }}>
                Khách hàng: <strong>{schedule.customerName}</strong> ({fmtMoney(schedule.amountVnd)} / {INTERVAL_LABELS[schedule.intervalUnit] || schedule.intervalUnit})
              </div>
              <div className="field">
                <label>Lý do tạm dừng</label>
                <input
                  className="input"
                  value={reason}
                  onChange={(e) => setReason(e.target.value)}
                  placeholder="Nhập lý do tạm dừng gia hạn..."
                />
              </div>
            </div>
            <div className="modal-foot">
              <button type="button" className="btn gray sm" onClick={() => setPromptOpen(false)}>Hủy</button>
              <button
                type="button"
                className="btn danger sm"
                disabled={busy}
                onClick={async () => {
                  await onPause(schedule, reason);
                  setPromptOpen(false);
                }}
              >
                {busy ? 'Đang xử lý...' : 'Xác nhận Tạm dừng'}
              </button>
            </div>
          </div>
        </BackdropModal>
      )}
    </>
  );
};

export const RecurringInvoicesPage: React.FC<{
  onFlash: (text: string, ok?: boolean) => void;
  refreshTick: number;
  onChanged?: () => void;
}> = ({ onFlash, refreshTick, onChanged }) => {
  const [tab, setTab] = useState<'schedules' | 'invoices' | 'history'>('schedules');
  const [plans, setPlans] = useState<SubscriptionPlanItem[]>([]);
  const [schedules, setSchedules] = useState<BillingScheduleItem[]>([]);
  const [summary, setSummary] = useState<SchedulesSummary>({
    totalSchedules: 0,
    activeCount: 0,
    pausedCount: 0,
    dueCount: 0,
    upcoming7dCount: 0,
    mrrVnd: 0,
    arrVnd: 0,
    totalBilledVnd: 0,
    totalInvoicesCount: 0,
  });
  const [forecast, setForecast] = useState<ForecastResponse | null>(null);

  const [schedPage, setSchedPage] = useState(1);
  const [schedPageSize, setSchedPageSize] = useState(15);
  const [schedTotal, setSchedTotal] = useState(0);
  const [schedPages, setSchedPages] = useState(1);
  const [statusFilter, setStatusFilter] = useState('all');
  const [intervalFilter, setIntervalFilter] = useState('all');
  const [q, setQ] = useState('');

  const [invoices, setInvoices] = useState<RecurringInvoiceItem[]>([]);
  const [invPage, setInvPage] = useState(1);
  const [invPageSize, setInvPageSize] = useState(15);
  const [invTotal, setInvTotal] = useState(0);
  const [invPages, setInvPages] = useState(1);
  const [invQ, setInvQ] = useState('');

  const [history, setHistory] = useState<RecurringRunHistoryItem[]>([]);
  const [histPage, setHistPage] = useState(1);
  const [histPageSize, setHistPageSize] = useState(15);
  const [histTotal, setHistTotal] = useState(0);
  const [histPages, setHistPages] = useState(1);

  const [loading, setLoading] = useState(false);
  const [busyId, setBusyId] = useState<number | null>(null);
  const [runningDue, setRunningDue] = useState(false);
  const [modalOpen, setModalOpen] = useState(false);
  const [editingSchedule, setEditingSchedule] = useState<BillingScheduleItem | null>(null);
  const [savingSchedule, setSavingSchedule] = useState(false);

  const loadSchedulesAndForecast = useCallback(async () => {
    setLoading(true);
    try {
      const sp = new URLSearchParams({
        page: String(schedPage),
        pageSize: String(schedPageSize),
      });
      if (statusFilter !== 'all') sp.set('status', statusFilter);
      if (intervalFilter !== 'all') sp.set('interval', intervalFilter);
      if (q.trim()) sp.set('q', q.trim());

      const [schedRes, plansRes, forecastRes] = await Promise.all([
        apiFetch<{
          items?: BillingScheduleItem[];
          totalCount?: number;
          totalPages?: number;
          summary?: SchedulesSummary;
        }>(`/api/v1/recurring-schedules?${sp.toString()}`),
        apiFetch<{ items?: SubscriptionPlanItem[] }>('/api/v1/subscriptions/plans'),
        apiFetch<ForecastResponse>('/api/v1/recurring-schedules/forecast?months=6'),
      ]);

      setSchedules(schedRes.items || []);
      setSchedTotal(schedRes.totalCount || 0);
      setSchedPages(schedRes.totalPages || 1);
      if (schedRes.summary) setSummary(schedRes.summary);
      setPlans(plansRes.items || []);
      setForecast(forecastRes);
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Không thể tải danh sách thu phí định kỳ.', false);
    } finally {
      setLoading(false);
    }
  }, [schedPage, schedPageSize, statusFilter, intervalFilter, q, onFlash]);

  const loadInvoices = useCallback(async () => {
    try {
      const sp = new URLSearchParams({ page: String(invPage), pageSize: String(invPageSize) });
      if (invQ.trim()) sp.set('q', invQ.trim());
      const res = await apiFetch<{
        items?: RecurringInvoiceItem[];
        totalCount?: number;
        totalPages?: number;
      }>(`/api/v1/recurring-schedules/invoices?${sp.toString()}`);
      setInvoices(res.items || []);
      setInvTotal(res.totalCount || 0);
      setInvPages(res.totalPages || 1);
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Không thể tải hóa đơn định kỳ.', false);
    }
  }, [invPage, invPageSize, invQ, onFlash]);

  const loadHistory = useCallback(async () => {
    try {
      const res = await apiFetch<{
        items?: RecurringRunHistoryItem[];
        totalCount?: number;
        totalPages?: number;
      }>(`/api/v1/recurring-schedules/history?page=${histPage}&pageSize=${histPageSize}`);
      setHistory(res.items || []);
      setHistTotal(res.totalCount || 0);
      setHistPages(res.totalPages || 1);
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Không thể tải lịch sử chạy định kỳ.', false);
    }
  }, [histPage, histPageSize, onFlash]);

  useEffect(() => {
    loadSchedulesAndForecast();
  }, [loadSchedulesAndForecast, refreshTick]);

  useEffect(() => {
    loadInvoices();
  }, [loadInvoices, refreshTick]);

  useEffect(() => {
    loadHistory();
  }, [loadHistory, refreshTick]);

  useVinaPageExport(
    {
      title: 'Lịch thu phí Định kỳ & Thuê bao (Recurring Billing)',
      onExportExcel: () => downloadBinary('/api/v1/recurring-schedules/export.xlsx', 'minipay-recurring-billing.xlsx'),
      onExportPdf: () => downloadBinary('/api/v1/recurring-schedules/export.pdf', 'minipay-recurring-billing.pdf'),
    },
    []
  );

  const handleSaveSchedule = async (form: ScheduleFormValues) => {
    setSavingSchedule(true);
    try {
      const payload = {
        subscriptionPlanId: form.subscriptionPlanId,
        planCode: form.planCode,
        planName: form.planName,
        customerName: form.customerName,
        customerEmail: form.customerEmail,
        customerTaxCode: form.customerTaxCode,
        amountVnd: Number(form.amountVnd),
        intervalUnit: form.cycle.intervalUnit,
        intervalCount: form.cycle.intervalCount,
        dayOfMonth: form.cycle.dayOfMonth,
        autoRenew: form.cycle.autoRenew,
        autoIssuePaymentLink: form.cycle.autoIssuePaymentLink,
      };
      const url = form.id ? `/api/v1/recurring-schedules/${form.id}` : '/api/v1/recurring-schedules';
      const method = form.id ? 'PUT' : 'POST';
      const res = await apiFetch<{ message?: string }>(url, {
        method,
        body: JSON.stringify(payload),
      });
      onFlash(res.message || 'Đã lưu lịch thu phí định kỳ.', true);
      setModalOpen(false);
      setEditingSchedule(null);
      await loadSchedulesAndForecast();
      onChanged?.();
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Lưu lịch thu phí định kỳ thất bại.', false);
    } finally {
      setSavingSchedule(false);
    }
  };

  const handlePause = async (schedule: BillingScheduleItem, reason: string) => {
    setBusyId(schedule.id);
    try {
      const res = await apiFetch<{ message?: string }>(`/api/v1/subscriptions/${schedule.id}/pause`, {
        method: 'POST',
        body: JSON.stringify({ reason }),
      });
      onFlash(res.message || `Đã tạm dừng ${schedule.scheduleCode}.`, true);
      await loadSchedulesAndForecast();
      onChanged?.();
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Tạm dừng thuê bao thất bại.', false);
    } finally {
      setBusyId(null);
    }
  };

  const handleResume = async (schedule: BillingScheduleItem) => {
    setBusyId(schedule.id);
    try {
      const res = await apiFetch<{ message?: string }>(`/api/v1/subscriptions/${schedule.id}/resume`, {
        method: 'POST',
        body: JSON.stringify({}),
      });
      onFlash(res.message || `Đã kích hoạt lại ${schedule.scheduleCode}.`, true);
      await loadSchedulesAndForecast();
      onChanged?.();
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Kích hoạt lại thuê bao thất bại.', false);
    } finally {
      setBusyId(null);
    }
  };

  const handleRunNow = async (schedule: BillingScheduleItem) => {
    setBusyId(schedule.id);
    try {
      const res = await apiFetch<{ message?: string }>(`/api/v1/subscriptions/${schedule.id}/run-now`, {
        method: 'POST',
        body: JSON.stringify({}),
      });
      onFlash(res.message || `Đã phát hành hóa đơn định kỳ cho ${schedule.customerName}.`, true);
      await Promise.all([loadSchedulesAndForecast(), loadInvoices(), loadHistory()]);
      onChanged?.();
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Phát hành hóa đơn định kỳ thất bại.', false);
    } finally {
      setBusyId(null);
    }
  };

  const handleRunDue = async () => {
    setRunningDue(true);
    try {
      const res = await apiFetch<{ message?: string }>('/api/v1/recurring-schedules/run-due', {
        method: 'POST',
        body: JSON.stringify({}),
      });
      onFlash(res.message || 'Đã chạy phát hành hóa đơn đến hạn.', true);
      await Promise.all([loadSchedulesAndForecast(), loadInvoices(), loadHistory()]);
      onChanged?.();
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Chạy phát hành định kỳ thất bại.', false);
    } finally {
      setRunningDue(false);
    }
  };

  const maxForecastRev = useMemo(() => {
    if (!forecast?.timeline?.length) return 1;
    return Math.max(1, ...forecast.timeline.map((t) => Math.max(t.scheduledRevenueVnd, t.normalizedMrrVnd)));
  }, [forecast]);

  const scheduleColumns: ColumnDef<BillingScheduleItem>[] = [
    {
      key: 'scheduleCode',
      label: 'Mã lịch & Gói',
      render: (r) => (
        <div>
          <span className="txn-code">{r.scheduleCode}</span>
          <div className="muted" style={{ fontSize: 11 }}>{r.planCode}</div>
        </div>
      ),
    },
    {
      key: 'customerName',
      label: 'Khách hàng / Đối tác',
      render: (r) => (
        <div>
          <strong>{r.customerName}</strong>
          <div className="muted" style={{ fontSize: 11.5 }}>{r.planName}</div>
        </div>
      ),
    },
    {
      key: 'intervalUnit',
      label: 'Chu kỳ thu',
      render: (r) => (
        <div>
          <span className="badge primary">
            {r.intervalCount > 1 ? `Mỗi ${r.intervalCount} ` : ''}{INTERVAL_LABELS[r.intervalUnit] || r.intervalUnit}
          </span>
          <div className="muted" style={{ fontSize: 11, marginTop: 2 }}>
            Ngày {r.dayOfMonth} · {r.autoRenew ? 'Auto-Renew' : 'Thủ công'}
          </div>
        </div>
      ),
    },
    {
      key: 'amountVnd',
      label: 'Giá trị / Kỳ',
      align: 'right',
      render: (r) => <strong className="tnum">{fmtMoney(r.amountVnd)}</strong>,
    },
    {
      key: 'nextRunAtUtc',
      label: 'Kỳ phát hành tới',
      render: (r) => <span className="nowrap muted">{fmtDate(r.nextRunAtUtc)}</span>,
    },
    {
      key: 'totalBilledVnd',
      label: 'Đã chạy / Đã thu',
      align: 'right',
      render: (r) => (
        <div>
          <strong className="tnum">{fmtMoney(r.totalBilledVnd)}</strong>
          <div className="muted" style={{ fontSize: 11 }}>{r.totalRunsCount} kỳ</div>
        </div>
      ),
    },
    {
      key: 'status',
      label: 'Trạng thái',
      render: (r) => {
        const st = scheduleStatusBadge(r.status);
        return (
          <div>
            <span className={st.cls}>{st.label}</span>
            {r.status === 'Paused' && r.pauseReason && (
              <div className="muted" style={{ fontSize: 11, marginTop: 2 }}>{r.pauseReason}</div>
            )}
          </div>
        );
      },
    },
    {
      key: 'actions',
      label: 'Thao tác',
      render: (r) => {
        const busy = busyId === r.id;
        return (
          <div className="row" style={{ gap: 6 }}>
            <button
              type="button"
              className="btn xs"
              disabled={busy || r.status === 'Paused'}
              onClick={() => handleRunNow(r)}
            >
              {busy ? 'Đang chạy...' : 'Phát hành ngay'}
            </button>
            <button
              type="button"
              className="btn xs ghost"
              disabled={busy}
              onClick={() => {
                setEditingSchedule(r);
                setModalOpen(true);
              }}
            >
              Sửa
            </button>
            <PauseResumeSubscription
              schedule={r}
              busy={busy}
              onPause={handlePause}
              onResume={handleResume}
            />
          </div>
        );
      },
    },
  ];

  const invoiceColumns: ColumnDef<RecurringInvoiceItem>[] = [
    { key: 'invoiceCode', label: 'Mã hóa đơn', render: (r) => <span className="txn-code">{r.invoiceCode}</span> },
    { key: 'scheduleCode', label: 'Lịch thu', render: (r) => <span className="mono">{r.scheduleCode}</span> },
    { key: 'customerName', label: 'Khách hàng', render: (r) => <strong>{r.customerName}</strong> },
    { key: 'periodLabel', label: 'Kỳ cước', render: (r) => <span className="badge primary">{r.periodLabel}</span> },
    { key: 'totalAmountVnd', label: 'Tổng cộng (gồm VAT)', align: 'right', render: (r) => <strong className="tnum">{fmtMoney(r.totalAmountVnd)}</strong> },
    { key: 'issuedAtUtc', label: 'Ngày phát hành', render: (r) => <span className="nowrap muted">{fmtDate(r.issuedAtUtc)}</span> },
    {
      key: 'paymentLinkUrl',
      label: 'PayLink / VietQR',
      render: (r) =>
        r.paymentLinkUrl ? (
          <Link to={r.paymentLinkUrl} className="link-code">Mở VietQR</Link>
        ) : (
          <span className="muted">{r.paymentTxnRef || '—'}</span>
        ),
    },
    {
      key: 'status',
      label: 'Trạng thái',
      render: (r) => {
        const st = invoiceStatusBadge(r.status);
        return <span className={st.cls}>{st.label}</span>;
      },
    },
  ];

  const historyColumns: ColumnDef<RecurringRunHistoryItem>[] = [
    { key: 'runBatchCode', label: 'Mã đợt chạy', render: (r) => <span className="txn-code">{r.runBatchCode}</span> },
    { key: 'triggerMode', label: 'Chế độ', render: (r) => <span className="badge primary">{r.triggerMode}</span> },
    { key: 'generatedCount', label: 'Số HĐ sinh', align: 'right', render: (r) => `${r.generatedCount} / ${r.evaluatedCount}` },
    { key: 'totalBilledVnd', label: 'Tổng giá trị', align: 'right', render: (r) => <strong>{fmtMoney(r.totalBilledVnd)}</strong> },
    { key: 'summaryNote', label: 'Diễn giải', render: (r) => r.summaryNote },
    { key: 'executedBy', label: 'Người/Worker thực thi', render: (r) => <span className="mono">{r.executedBy}</span> },
    { key: 'executedAtUtc', label: 'Thời điểm (UTC)', render: (r) => <span className="nowrap muted">{fmtDate(r.executedAtUtc)}</span> },
  ];

  return (
    <>
      <div className="grid-4">
        <div className="kpi teal">
          <div className="kpi-lbl">Doanh thu Định kỳ Tháng (MRR)</div>
          <div className="kpi-val">{fmtMoney(summary.mrrVnd)}</div>
          <div className="kpi-sub">ARR ước tính: {fmtMoney(summary.arrVnd)}</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Thuê bao Hoạt động</div>
          <div className="kpi-val">{summary.activeCount} / {summary.totalSchedules}</div>
          <div className="kpi-sub">Tạm dừng: {summary.pausedCount} · Sắp tới 7 ngày: {summary.upcoming7dCount}</div>
        </div>
        <div className="kpi warn">
          <div className="kpi-lbl">Đến hạn Phát hành Ngay</div>
          <div className="kpi-val">{summary.dueCount}</div>
          <div className="kpi-sub">AutoRenewalWorker quét tự động mỗi 5 phút</div>
        </div>
        <div className="kpi info">
          <div className="kpi-lbl">Tổng Đã Phát hành</div>
          <div className="kpi-val">{fmtMoney(summary.totalBilledVnd)}</div>
          <div className="kpi-sub">{summary.totalInvoicesCount} hóa đơn định kỳ</div>
        </div>
      </div>

      {/* Forecast & Action Toolbar */}
      <div className="card">
        <div className="card-header">
          <div>
            <h3 className="card-title">Dự báo Dòng tiền Thuê bao 6 Tháng (MRR / ARR Forecast)</h3>
            <div className="muted">
              Tổng doanh thu dự kiến 6 tháng tới: <strong>{fmtMoney(forecast?.totalHorizonRevenueVnd || 0)}</strong> (chưa VAT)
            </div>
          </div>
          <div className="row">
            <button
              type="button"
              className="btn ghost sm"
              disabled={runningDue}
              onClick={handleRunDue}
            >
              {runningDue ? 'Đang phát hành...' : `Chạy kỳ đến hạn (${summary.dueCount})`}
            </button>
            <button
              type="button"
              className="btn sm"
              onClick={() => {
                setEditingSchedule(null);
                setModalOpen(true);
              }}
            >
              + Tạo Lịch thu Định kỳ
            </button>
          </div>
        </div>

        <div className="waterfall-list">
          {(forecast?.timeline || []).map((pt) => {
            const pct = Math.min(100, Math.round((pt.scheduledRevenueVnd / maxForecastRev) * 100));
            return (
              <div key={pt.month} className="waterfall-row">
                <div>
                  <strong>{pt.label}</strong>
                  <div className="muted" style={{ fontSize: 11.5 }}>{pt.expectedRenewals} kỳ gia hạn dự kiến</div>
                </div>
                <div className="wf-bar-wrap">
                  <div
                    className="wf-bar-fill"
                    style={{ width: `${Math.max(4, pct)}%`, background: 'var(--brand)' }}
                  />
                </div>
                <div style={{ textAlign: 'right' }}>
                  <strong className="tnum">{fmtMoney(pt.scheduledRevenueVnd)}</strong>
                  <div className="muted" style={{ fontSize: 11 }}>MRR chuẩn: {fmtMoney(pt.normalizedMrrVnd)}</div>
                </div>
              </div>
            );
          })}
        </div>
      </div>

      {/* Tabs */}
      <div className="detail-tabs">
        <button
          type="button"
          className={`detail-tab ${tab === 'schedules' ? 'active' : ''}`}
          onClick={() => setTab('schedules')}
        >
          Lịch thu định kỳ <span className="detail-tab-cnt">{summary.totalSchedules}</span>
        </button>
        <button
          type="button"
          className={`detail-tab ${tab === 'invoices' ? 'active' : ''}`}
          onClick={() => setTab('invoices')}
        >
          Hóa đơn đã phát hành <span className="detail-tab-cnt">{invTotal}</span>
        </button>
        <button
          type="button"
          className={`detail-tab ${tab === 'history' ? 'active' : ''}`}
          onClick={() => setTab('history')}
        >
          Lịch sử Auto-Run &amp; Gói cước <span className="detail-tab-cnt">{histTotal}</span>
        </button>
      </div>

      {tab === 'schedules' && (
        <DataTablePaged
          title="Danh sách Hợp đồng & Lịch thu phí Định kỳ"
          columns={scheduleColumns}
          items={schedules}
          totalCount={schedTotal}
          page={schedPage}
          pageSize={schedPageSize}
          totalPages={schedPages}
          loading={loading}
          search={q}
          onSearchChange={(val) => {
            setQ(val);
            setSchedPage(1);
          }}
          searchPlaceholder="Tìm mã lịch, khách hàng, gói cước..."
          onPageChange={setSchedPage}
          onPageSizeChange={(s) => {
            setSchedPageSize(s);
            setSchedPage(1);
          }}
          rowKey={(r) => r.id}
          filters={
            <>
              <select
                className="select"
                value={statusFilter}
                onChange={(e) => {
                  setStatusFilter(e.target.value);
                  setSchedPage(1);
                }}
              >
                <option value="all">Tất cả trạng thái</option>
                <option value="Active">Đang hoạt động</option>
                <option value="Paused">Đang tạm dừng</option>
              </select>
              <select
                className="select"
                value={intervalFilter}
                onChange={(e) => {
                  setIntervalFilter(e.target.value);
                  setSchedPage(1);
                }}
              >
                <option value="all">Tất cả chu kỳ</option>
                <option value="Weekly">Hàng tuần</option>
                <option value="Monthly">Hàng tháng</option>
                <option value="Quarterly">Hàng quý</option>
                <option value="Yearly">Hàng năm</option>
              </select>
            </>
          }
        />
      )}

      {tab === 'invoices' && (
        <DataTablePaged
          title="Hóa đơn Định kỳ & PayLink VietQR"
          columns={invoiceColumns}
          items={invoices}
          totalCount={invTotal}
          page={invPage}
          pageSize={invPageSize}
          totalPages={invPages}
          search={invQ}
          onSearchChange={(val) => {
            setInvQ(val);
            setInvPage(1);
          }}
          searchPlaceholder="Tìm mã hóa đơn, mã lịch, khách hàng..."
          onPageChange={setInvPage}
          onPageSizeChange={(s) => {
            setInvPageSize(s);
            setInvPage(1);
          }}
          rowKey={(r) => r.id}
        />
      )}

      {tab === 'history' && (
        <>
          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Danh mục Gói thuê bao (Subscription Plans)</h3>
              <span className="badge primary">{plans.length} gói đang cung cấp</span>
            </div>
            <div className="grid-4" style={{ marginBottom: 0 }}>
              {plans.map((p) => (
                <div key={p.id} className="card" style={{ marginBottom: 0, background: 'var(--surface-subtle)' }}>
                  <div className="row" style={{ justifyContent: 'space-between', marginBottom: 6 }}>
                    <span className="txn-code">{p.planCode}</span>
                    <span className="badge primary">{INTERVAL_LABELS[p.intervalUnit] || p.intervalUnit}</span>
                  </div>
                  <div style={{ fontWeight: 700, marginBottom: 4 }}>{p.planName}</div>
                  <div style={{ fontSize: 16, fontWeight: 800, color: 'var(--brand)', marginBottom: 6 }}>
                    {fmtMoney(p.amountVnd)}
                  </div>
                  <div className="muted" style={{ fontSize: 12 }}>{p.description}</div>
                </div>
              ))}
            </div>
          </div>

          <DataTablePaged
            title="Nhật ký Chạy Auto-Renewal & Phát hành Định kỳ"
            columns={historyColumns}
            items={history}
            totalCount={histTotal}
            page={histPage}
            pageSize={histPageSize}
            totalPages={histPages}
            onPageChange={setHistPage}
            onPageSizeChange={(s) => {
              setHistPageSize(s);
              setHistPage(1);
            }}
            rowKey={(r) => r.id}
          />
        </>
      )}

      <SubscriptionScheduleModal
        open={modalOpen}
        initial={editingSchedule}
        plans={plans}
        saving={savingSchedule}
        onClose={() => {
          setModalOpen(false);
          setEditingSchedule(null);
        }}
        onSave={handleSaveSchedule}
      />
    </>
  );
};

export default RecurringInvoicesPage;
