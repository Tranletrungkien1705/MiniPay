import React, { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { apiFetch, exportCurrentTable, fmtDate, fmtMoney } from '../api/client';
import { BackdropModal } from '../components/BackdropModal';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';
import { useVinaPageExport } from '../vinacore-ui';

export interface DunningRule {
  id: number;
  orgId: string;
  ruleCode: string;
  stageNo: number;
  stageLabel: string;
  minOverdueDays: number;
  maxOverdueDays: number | null;
  channel: string;
  lateFeePct: number;
  autoPaymentLink: boolean;
  escalateAction: string;
  isEnabled: boolean;
}

export interface DunningCandidate {
  paymentIntentId: number;
  invoiceRef: string;
  orderId: string;
  merchantName: string;
  orderInfo: string;
  paymentStatus: string;
  principalAmount: number;
  daysOverdue: number;
  matchedRuleCode: string | null;
  matchedStageNo: number | null;
  matchedStageLabel: string | null;
  channel: string;
  lateFeePct: number;
  lateFeeAmount: number;
  totalPayableAmount: number;
  autoPaymentLink: boolean;
  paymentLinkUrl: string;
  escalateAction: string;
  ruleEnabled: boolean;
  alreadySentForStage: boolean;
  actionable: boolean;
  isPaused?: boolean;
  pauseReason?: string;
  pausedAtUtc?: string | null;
}

export interface DunningExecutionLog {
  id: number;
  orgId: string;
  ruleCode: string;
  stageNo: number;
  invoiceRef: string;
  merchantName: string;
  principalAmount: number;
  lateFeeAmount: number;
  daysOverdue: number;
  channel: string;
  paymentLinkUrl: string;
  status: 'Sent' | 'Escalated' | 'Settled' | string;
  note: string;
  executedAtUtc: string;
}

interface CandidatesSummary {
  totalCandidates: number;
  actionableCount: number;
  totalPrincipalAmount: number;
  totalEstimatedLateFee: number;
}

interface LogsSummary {
  totalLogs: number;
  sentCount: number;
  escalatedCount: number;
  settledCount: number;
  totalPrincipalAmount: number;
  totalLateFeeAmount: number;
}

interface SweepResponse {
  dryRun: boolean;
  evaluatedCount: number;
  matchedCount: number;
  createdCount: number;
  skippedCount: number;
  pausedCount?: number;
  totalPrincipalAmount: number;
  totalLateFeeAmount: number;
  message: string;
}

interface ChaseHistoryResponse {
  invoiceRef: string;
  paymentIntentId: number | null;
  principalAmount: number;
  paymentStatus: string;
  isPaused: boolean;
  pauseReason: string;
  pausedAtUtc: string | null;
  pausedBy: string | null;
  logs: DunningExecutionLog[];
  audits: Array<{
    id: number;
    userEmail: string;
    action: string;
    detail: string;
    createdAt: string;
  }>;
}

interface DunningCenterPageProps {
  onFlash: (text: string, ok?: boolean) => void;
  refreshTick: number;
  onChanged?: () => void;
}

function stageTone(stageNo: number | null): string {
  switch (stageNo) {
    case 1:
      return 'info';
    case 2:
    case 3:
      return 'warn';
    case 4:
      return 'err';
    default:
      return '';
  }
}

function logStatusBadge(status: string): { label: string; cls: string } {
  switch (status) {
    case 'Settled':
      return { label: 'Đã thu (Settled)', cls: 'badge ok' };
    case 'Escalated':
      return { label: 'Chuyển cấp (Escalated)', cls: 'badge err' };
    case 'Sent':
    default:
      return { label: 'Đã gửi (Sent)', cls: 'badge info' };
  }
}

export const DunningCadenceEditor: React.FC<{
  rule: DunningRule | null;
  saving: boolean;
  onClose: () => void;
  onSave: (
    ruleId: number,
    payload: {
      stageLabel: string;
      minOverdueDays: number;
      maxOverdueDays: number | null;
      channel: string;
      lateFeePct: number;
      autoPaymentLink: boolean;
      escalateAction: string;
      isEnabled: boolean;
    }
  ) => Promise<void>;
}> = ({ rule, saving, onClose, onSave }) => {
  const [stageLabel, setStageLabel] = useState('');
  const [minOverdueDays, setMinOverdueDays] = useState(1);
  const [maxOverdueDays, setMaxOverdueDays] = useState<string>('');
  const [channel, setChannel] = useState('Email');
  const [lateFeePct, setLateFeePct] = useState(0);
  const [autoPaymentLink, setAutoPaymentLink] = useState(true);
  const [escalateAction, setEscalateAction] = useState('');
  const [isEnabled, setIsEnabled] = useState(true);

  useEffect(() => {
    if (!rule) return;
    setStageLabel(rule.stageLabel);
    setMinOverdueDays(rule.minOverdueDays);
    setMaxOverdueDays(rule.maxOverdueDays === null ? '' : String(rule.maxOverdueDays));
    setChannel(rule.channel);
    setLateFeePct(rule.lateFeePct);
    setAutoPaymentLink(rule.autoPaymentLink);
    setEscalateAction(rule.escalateAction);
    setIsEnabled(rule.isEnabled);
  }, [rule]);

  if (!rule) return null;

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    await onSave(rule.id, {
      stageLabel,
      minOverdueDays: Number(minOverdueDays),
      maxOverdueDays: maxOverdueDays.trim() === '' ? null : Number(maxOverdueDays),
      channel,
      lateFeePct: Number(lateFeePct),
      autoPaymentLink,
      escalateAction,
      isEnabled,
    });
  };

  return (
    <BackdropModal onClose={onClose}>
      <div className="modal" style={{ width: 'min(620px, 96vw)' }}>
        <div className="modal-head">
          <h3>Chỉnh sửa Nhịp nhắc nợ · {rule.ruleCode} (GĐ {rule.stageNo})</h3>
          <button type="button" className="btn gray xs" onClick={onClose}>Đóng</button>
        </div>
        <form onSubmit={handleSubmit}>
          <div className="modal-body">
            <div className="form-grid">
              <div className="field full">
                <label>Tên giai đoạn hiển thị *</label>
                <input
                  className="input"
                  required
                  value={stageLabel}
                  onChange={(e) => setStageLabel(e.target.value)}
                />
              </div>
              <div className="field">
                <label>Quá hạn từ (ngày) *</label>
                <input
                  type="number"
                  min={0}
                  className="input"
                  required
                  value={minOverdueDays}
                  onChange={(e) => setMinOverdueDays(Number(e.target.value))}
                />
              </div>
              <div className="field">
                <label>Đến tối đa (ngày — bỏ trống nếu không giới hạn)</label>
                <input
                  type="number"
                  min={0}
                  className="input"
                  value={maxOverdueDays}
                  onChange={(e) => setMaxOverdueDays(e.target.value)}
                  placeholder="Không giới hạn (+)"
                />
              </div>
              <div className="field">
                <label>Kênh gửi thông báo</label>
                <select className="select" value={channel} onChange={(e) => setChannel(e.target.value)}>
                  <option value="Email">Email</option>
                  <option value="Zalo">Zalo ZNS</option>
                  <option value="Sms">SMS Brandname</option>
                  <option value="Webhook">Webhook / Pháp chế</option>
                </select>
              </div>
              <div className="field">
                <label>Phí trễ hạn (%)</label>
                <input
                  type="number"
                  min={0}
                  max={100}
                  step={0.1}
                  className="input"
                  value={lateFeePct}
                  onChange={(e) => setLateFeePct(Number(e.target.value))}
                />
              </div>
              <div className="field full">
                <label>Hành động leo thang / Mô tả</label>
                <input
                  className="input"
                  value={escalateAction}
                  onChange={(e) => setEscalateAction(e.target.value)}
                />
              </div>
              <div className="field">
                <label style={{ display: 'flex', alignItems: 'center', gap: 8, cursor: 'pointer', margin: 0 }}>
                  <input
                    type="checkbox"
                    checked={autoPaymentLink}
                    onChange={(e) => setAutoPaymentLink(e.target.checked)}
                  />
                  <span>Tự sinh VietQR / PayLink</span>
                </label>
              </div>
              <div className="field">
                <label style={{ display: 'flex', alignItems: 'center', gap: 8, cursor: 'pointer', margin: 0 }}>
                  <input
                    type="checkbox"
                    checked={isEnabled}
                    onChange={(e) => setIsEnabled(e.target.checked)}
                  />
                  <span>Kích hoạt tầng nhắc nợ này</span>
                </label>
              </div>
            </div>
          </div>
          <div className="modal-foot">
            <button type="button" className="btn gray sm" onClick={onClose}>Hủy</button>
            <button type="submit" className="btn sm" disabled={saving}>
              {saving ? 'Đang lưu...' : 'Lưu nhịp nhắc nợ'}
            </button>
          </div>
        </form>
      </div>
    </BackdropModal>
  );
};

export const DunningSchedulesPage: React.FC<{
  rules?: DunningRule[];
  onFlash?: (text: string, ok?: boolean) => void;
  onUpdated?: () => Promise<void> | void;
}> = ({ rules: externalRules, onFlash, onUpdated }) => {
  const [localRules, setLocalRules] = useState<DunningRule[]>([]);
  const [togglingId, setTogglingId] = useState<number | null>(null);
  const [editingRule, setEditingRule] = useState<DunningRule | null>(null);
  const [savingEdit, setSavingEdit] = useState(false);

  const loadOwnRules = useCallback(async () => {
    try {
      const res = await apiFetch<{ items?: DunningRule[] }>('/api/v1/dunning/schedules');
      setLocalRules(res.items || []);
    } catch (e: unknown) {
      onFlash?.((e as Error)?.message || 'Không thể tải lịch trình nhắc nợ.', false);
    }
  }, [onFlash]);

  useEffect(() => {
    if (!externalRules) {
      loadOwnRules();
    }
  }, [externalRules, loadOwnRules]);

  const rules = externalRules ?? localRules;

  const handleToggle = async (rule: DunningRule) => {
    setTogglingId(rule.id);
    try {
      const res = await apiFetch<{ item?: DunningRule; message?: string }>(
        `/api/v1/dunning/schedules/${rule.id}/toggle`,
        { method: 'PUT' }
      );
      if (res.item && !externalRules) {
        setLocalRules((prev) => prev.map((r) => (r.id === rule.id ? res.item! : r)));
      }
      await onUpdated?.();
      onFlash?.(res.message || `Đã cập nhật trạng thái ${rule.ruleCode}.`, true);
    } catch (e: unknown) {
      onFlash?.((e as Error)?.message || 'Không thể bật/tắt quy tắc nhắc nợ.', false);
    } finally {
      setTogglingId(null);
    }
  };

  const handleSaveCadence = async (
    ruleId: number,
    payload: {
      stageLabel: string;
      minOverdueDays: number;
      maxOverdueDays: number | null;
      channel: string;
      lateFeePct: number;
      autoPaymentLink: boolean;
      escalateAction: string;
      isEnabled: boolean;
    }
  ) => {
    setSavingEdit(true);
    try {
      const res = await apiFetch<{ item?: DunningRule; message?: string }>(
        `/api/v1/dunning/schedules/${ruleId}`,
        { method: 'PUT', body: JSON.stringify(payload) }
      );
      if (res.item && !externalRules) {
        setLocalRules((prev) => prev.map((r) => (r.id === ruleId ? res.item! : r)));
      }
      setEditingRule(null);
      await onUpdated?.();
      onFlash?.(res.message || 'Đã cập nhật cấu hình nhịp nhắc nợ.', true);
    } catch (e: unknown) {
      onFlash?.((e as Error)?.message || 'Cập nhật nhịp nhắc nợ thất bại.', false);
    } finally {
      setSavingEdit(false);
    }
  };

  return (
    <div className="card">
      <div className="card-header">
        <div>
          <h3 className="card-title">Lịch trình Nhắc nợ Tự động 4 Giai đoạn (Multi-Stage Dunning Schedules)</h3>
          <div className="muted">Chỉnh sửa nhịp ngày quá hạn, kênh gửi, mức phí trễ và bật/tắt từng tầng nhắc hạn</div>
        </div>
        <span className="badge primary">
          Đang kích hoạt {rules.filter((r) => r.isEnabled).length}/{rules.length} giai đoạn
        </span>
      </div>

      <div className="grid-4" style={{ marginBottom: 0 }}>
        {rules.map((rule) => (
          <div
            key={rule.id}
            className="card"
            style={{
              marginBottom: 0,
              background: rule.isEnabled ? '#ffffff' : '#f8fafc',
              borderColor: rule.isEnabled ? 'var(--brand-border)' : 'var(--border)',
              opacity: rule.isEnabled ? 1 : 0.78,
              display: 'flex',
              flexDirection: 'column',
              justifyContent: 'space-between',
              gap: 10,
            }}
          >
            <div>
              <div className="row" style={{ justifyContent: 'space-between', marginBottom: 6 }}>
                <span className={`badge ${stageTone(rule.stageNo)}`}>Giai đoạn {rule.stageNo}</span>
                <span className="txn-code">{rule.ruleCode}</span>
              </div>
              <div style={{ fontWeight: 700, fontSize: 13.5, marginBottom: 6 }}>{rule.stageLabel}</div>
              <div className="row" style={{ gap: 6, marginBottom: 8 }}>
                <span className="badge">
                  T+{rule.minOverdueDays}
                  {rule.maxOverdueDays !== null ? `..${rule.maxOverdueDays}` : '+'} ngày
                </span>
                <span className="badge primary">{rule.channel}</span>
                <span className="badge warn">Phí {rule.lateFeePct}%</span>
                {rule.autoPaymentLink && <span className="badge ok">Auto PayLink</span>}
              </div>
              <div className="muted" style={{ fontSize: 12 }}>{rule.escalateAction}</div>
            </div>

            <div className="row" style={{ justifyContent: 'space-between', paddingTop: 8, borderTop: '1px solid #f1f5f9', gap: 6 }}>
              <span className={`badge ${rule.isEnabled ? 'ok' : ''}`}>
                {rule.isEnabled ? 'Đang bật' : 'Đã tắt'}
              </span>
              <div className="row" style={{ gap: 6 }}>
                <button
                  type="button"
                  className="btn xs ghost"
                  onClick={() => setEditingRule(rule)}
                >
                  Sửa nhịp
                </button>
                <button
                  type="button"
                  className={`btn xs ${rule.isEnabled ? 'gray' : 'ok'}`}
                  disabled={togglingId === rule.id}
                  onClick={() => handleToggle(rule)}
                >
                  {togglingId === rule.id ? 'Đang lưu...' : rule.isEnabled ? 'Tắt' : 'Bật'}
                </button>
              </div>
            </div>
          </div>
        ))}
      </div>

      <DunningCadenceEditor
        rule={editingRule}
        saving={savingEdit}
        onClose={() => setEditingRule(null)}
        onSave={handleSaveCadence}
      />
    </div>
  );
};

export const PauseDunningToggle: React.FC<{
  invoiceIdOrRef: string | number;
  invoiceRef: string;
  isPaused: boolean;
  pauseReason?: string;
  onChanged?: () => Promise<void> | void;
  onFlash?: (text: string, ok?: boolean) => void;
}> = ({ invoiceIdOrRef, invoiceRef, isPaused, pauseReason, onChanged, onFlash }) => {
  const [busy, setBusy] = useState(false);
  const [modalOpen, setModalOpen] = useState(false);
  const [reason, setReason] = useState(pauseReason || 'Khách hàng cam kết thanh toán gia hạn 3 ngày');

  const submitToggle = async (nextPaused: boolean, note?: string) => {
    setBusy(true);
    try {
      const res = await apiFetch<{ message?: string }>(
        `/api/v1/invoices/${encodeURIComponent(String(invoiceIdOrRef))}/dunning/pause`,
        {
          method: 'POST',
          body: JSON.stringify({ paused: nextPaused, reason: note }),
        }
      );
      onFlash?.(res.message || 'Đã cập nhật trạng thái tạm dừng nhắc nợ.', true);
      setModalOpen(false);
      await onChanged?.();
    } catch (e: unknown) {
      onFlash?.((e as Error)?.message || 'Không thể cập nhật tạm dừng nhắc nợ.', false);
    } finally {
      setBusy(false);
    }
  };

  if (isPaused) {
    return (
      <button
        type="button"
        className="btn xs ok"
        disabled={busy}
        title={pauseReason || 'Mở lại nhắc nợ tự động'}
        onClick={() => submitToggle(false)}
      >
        {busy ? 'Đang mở...' : 'Mở nhắc nợ'}
      </button>
    );
  }

  return (
    <>
      <button
        type="button"
        className="btn xs gray"
        disabled={busy}
        onClick={() => setModalOpen(true)}
      >
        Tạm dừng
      </button>

      {modalOpen && (
        <BackdropModal onClose={() => setModalOpen(false)}>
          <div className="modal" style={{ width: 'min(460px, 95vw)' }}>
            <div className="modal-head">
              <h3>Tạm dừng Nhắc nợ · {invoiceRef}</h3>
              <button type="button" className="btn gray xs" onClick={() => setModalOpen(false)}>Đóng</button>
            </div>
            <div className="modal-body">
              <div className="muted" style={{ marginBottom: 8 }}>
                Khi tạm dừng, hệ thống sẽ bỏ qua hóa đơn này trong các đợt quét Dunning tự động.
              </div>
              <div className="field">
                <label>Lý do tạm dừng nhắc nợ</label>
                <input
                  className="input"
                  value={reason}
                  onChange={(e) => setReason(e.target.value)}
                  placeholder="VD: Đang đối soát chứng từ chuyển khoản với ngân hàng..."
                />
              </div>
            </div>
            <div className="modal-foot">
              <button type="button" className="btn gray sm" onClick={() => setModalOpen(false)}>Hủy</button>
              <button
                type="button"
                className="btn danger sm"
                disabled={busy}
                onClick={() => submitToggle(true, reason)}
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

export const ChaseHistoryDrawer: React.FC<{
  invoiceRef: string | null;
  onClose: () => void;
  onChanged?: () => Promise<void> | void;
  onFlash?: (text: string, ok?: boolean) => void;
}> = ({ invoiceRef, onClose, onChanged, onFlash }) => {
  const [data, setData] = useState<ChaseHistoryResponse | null>(null);
  const [loading, setLoading] = useState(false);

  const loadHistory = useCallback(async () => {
    if (!invoiceRef) return;
    setLoading(true);
    try {
      const res = await apiFetch<ChaseHistoryResponse>(
        `/api/v1/dunning/invoices/${encodeURIComponent(invoiceRef)}/history`
      );
      setData(res);
    } catch (e: unknown) {
      onFlash?.((e as Error)?.message || 'Không thể tải lịch sử truy thu hóa đơn.', false);
    } finally {
      setLoading(false);
    }
  }, [invoiceRef, onFlash]);

  useEffect(() => {
    if (invoiceRef) loadHistory();
  }, [invoiceRef, loadHistory]);

  if (!invoiceRef) return null;

  return (
    <BackdropModal variant="drawer" onClose={onClose}>
      <aside className="drawer">
        <div className="drawer-head">
          <div>
            <div style={{ fontSize: 11, fontWeight: 700, textTransform: 'uppercase', color: 'var(--brand)' }}>
              Hồ sơ Truy thu Công nợ (Chase History)
            </div>
            <h2>{invoiceRef}</h2>
          </div>
          <button type="button" className="btn gray xs" onClick={onClose}>Đóng</button>
        </div>

        <div className="drawer-body" style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
          {loading ? (
            <div className="muted" style={{ padding: 20, textAlign: 'center' }}>Đang tải lịch sử truy thu...</div>
          ) : data ? (
            <>
              <div className="card" style={{ marginBottom: 0, background: 'var(--surface-subtle)' }}>
                <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
                  <div>
                    <div className="muted">Giá trị gốc</div>
                    <strong style={{ fontSize: 17 }}>{fmtMoney(data.principalAmount)}</strong>
                  </div>
                  <div className="row">
                    <span className={`badge ${data.isPaused ? 'warn' : 'ok'}`}>
                      {data.isPaused ? 'Đang tạm dừng nhắc' : 'Đang theo dõi nhắc tự động'}
                    </span>
                    <PauseDunningToggle
                      invoiceIdOrRef={data.paymentIntentId ?? data.invoiceRef}
                      invoiceRef={data.invoiceRef}
                      isPaused={data.isPaused}
                      pauseReason={data.pauseReason}
                      onFlash={onFlash}
                      onChanged={async () => {
                        await loadHistory();
                        await onChanged?.();
                      }}
                    />
                  </div>
                </div>
                {data.isPaused && data.pauseReason && (
                  <div className="flash warn" style={{ marginBottom: 0, fontSize: 12 }}>
                    <span>Lý do tạm dừng: {data.pauseReason} ({data.pausedBy || '—'})</span>
                  </div>
                )}
              </div>

              <div>
                <h4 style={{ margin: '0 0 8px', fontSize: 13.5 }}>Lịch sử Gửi nhắc &amp; PayLink ({data.logs.length})</h4>
                {data.logs.length === 0 ? (
                  <div className="muted">Chưa có lượt nhắc nợ nào được phát hành cho hóa đơn này.</div>
                ) : (
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                    {data.logs.map((l) => {
                      const b = logStatusBadge(l.status);
                      return (
                        <div key={l.id} className="card" style={{ marginBottom: 0, padding: 12 }}>
                          <div className="row" style={{ justifyContent: 'space-between', marginBottom: 4 }}>
                            <span className={`badge ${stageTone(l.stageNo)}`}>GĐ {l.stageNo} · {l.ruleCode}</span>
                            <span className={b.cls}>{b.label}</span>
                          </div>
                          <div style={{ fontSize: 12.5, marginBottom: 4 }}>{l.note}</div>
                          <div className="row" style={{ justifyContent: 'space-between', fontSize: 11.5 }} >
                            <span className="muted">
                              Kênh: <strong>{l.channel}</strong> · T+{l.daysOverdue} · Phí trễ: {fmtMoney(l.lateFeeAmount)}
                            </span>
                            <span className="muted">{fmtDate(l.executedAtUtc)}</span>
                          </div>
                          {l.paymentLinkUrl && (
                            <div style={{ marginTop: 6 }}>
                              <Link to={l.paymentLinkUrl} className="link-code">Mở VietQR PayLink →</Link>
                            </div>
                          )}
                        </div>
                      );
                    })}
                  </div>
                )}
              </div>

              {data.audits.length > 0 && (
                <div>
                  <h4 style={{ margin: '0 0 8px', fontSize: 13.5 }}>Nhật ký Kiểm toán (Audit Trail)</h4>
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
                    {data.audits.map((a) => (
                      <div key={a.id} style={{ padding: '8px 10px', borderRadius: 8, background: '#f8fafc', border: '1px solid var(--border)', fontSize: 12 }}>
                        <div className="row" style={{ justifyContent: 'space-between' }}>
                          <strong>{a.action}</strong>
                          <span className="muted">{fmtDate(a.createdAt)}</span>
                        </div>
                        <div className="muted">{a.detail} · bởi {a.userEmail}</div>
                      </div>
                    ))}
                  </div>
                </div>
              )}
            </>
          ) : null}
        </div>

        <div className="drawer-foot">
          <button type="button" className="btn gray sm" onClick={onClose}>Đóng</button>
        </div>
      </aside>
    </BackdropModal>
  );
};

export const DunningCenterPage: React.FC<DunningCenterPageProps> = ({
  onFlash,
  refreshTick,
  onChanged,
}) => {
  const [rules, setRules] = useState<DunningRule[]>([]);
  const [candidates, setCandidates] = useState<DunningCandidate[]>([]);
  const [candidatesSummary, setCandidatesSummary] = useState<CandidatesSummary>({
    totalCandidates: 0,
    actionableCount: 0,
    totalPrincipalAmount: 0,
    totalEstimatedLateFee: 0,
  });

  const [logs, setLogs] = useState<DunningExecutionLog[]>([]);
  const [logsSummary, setLogsSummary] = useState<LogsSummary>({
    totalLogs: 0,
    sentCount: 0,
    escalatedCount: 0,
    settledCount: 0,
    totalPrincipalAmount: 0,
    totalLateFeeAmount: 0,
  });
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [totalCount, setTotalCount] = useState(0);
  const [totalPages, setTotalPages] = useState(1);
  const [stageFilter, setStageFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [q, setQ] = useState('');

  const [loadingLogs, setLoadingLogs] = useState(false);
  const [loadingTop, setLoadingTop] = useState(false);
  const [runningMode, setRunningMode] = useState<'' | 'dry' | 'live'>('');
  const [actingLogId, setActingLogId] = useState<number | null>(null);
  const [lastSweep, setLastSweep] = useState<SweepResponse | null>(null);
  const [chaseInvoiceRef, setChaseInvoiceRef] = useState<string | null>(null);

  const loadRulesAndCandidates = useCallback(async () => {
    setLoadingTop(true);
    try {
      const [rulesRes, candRes] = await Promise.all([
        apiFetch<{ items?: DunningRule[] }>('/api/v1/dunning/schedules'),
        apiFetch<{ items?: DunningCandidate[]; summary?: CandidatesSummary }>('/api/v1/dunning/candidates'),
      ]);
      setRules(rulesRes.items || []);
      setCandidates(candRes.items || []);
      if (candRes.summary) setCandidatesSummary(candRes.summary);
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Không thể tải cấu hình và danh sách công nợ quá hạn.', false);
    } finally {
      setLoadingTop(false);
    }
  }, [onFlash]);

  const loadLogs = useCallback(async () => {
    setLoadingLogs(true);
    try {
      const sp = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      if (stageFilter) sp.set('stage', stageFilter);
      if (statusFilter) sp.set('status', statusFilter);
      if (q.trim()) sp.set('q', q.trim());

      const res = await apiFetch<{
        items?: DunningExecutionLog[];
        totalCount?: number;
        totalPages?: number;
        summary?: LogsSummary;
      }>(`/api/v1/dunning/logs?${sp.toString()}`);

      setLogs(res.items || []);
      setTotalCount(res.totalCount || 0);
      setTotalPages(res.totalPages || 1);
      if (res.summary) setLogsSummary(res.summary);
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Không thể tải nhật ký nhắc nợ quá hạn.', false);
    } finally {
      setLoadingLogs(false);
    }
  }, [page, pageSize, stageFilter, statusFilter, q, onFlash]);

  useEffect(() => {
    loadRulesAndCandidates();
  }, [loadRulesAndCandidates, refreshTick]);

  useEffect(() => {
    loadLogs();
  }, [loadLogs, refreshTick]);

  const handleRunSweep = async (dryRun: boolean) => {
    setRunningMode(dryRun ? 'dry' : 'live');
    try {
      const res = dryRun
        ? await apiFetch<SweepResponse>('/api/v1/dunning/run-preview', { method: 'POST', body: JSON.stringify({}) })
        : await apiFetch<SweepResponse>('/api/v1/dunning/run', { method: 'POST', body: JSON.stringify({ dryRun: false }) });
      setLastSweep(res);
      onFlash(res.message, true);
      if (!dryRun) {
        await Promise.all([loadRulesAndCandidates(), loadLogs()]);
        onChanged?.();
      }
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Thực thi quét nhắc nợ thất bại.', false);
    } finally {
      setRunningMode('');
    }
  };

  const handleLogAction = async (log: DunningExecutionLog, action: 'escalate' | 'settle') => {
    setActingLogId(log.id);
    try {
      const res = await apiFetch<{ message?: string }>(`/api/v1/dunning/logs/${log.id}/${action}`, {
        method: 'POST',
        body: JSON.stringify({}),
      });
      onFlash(res.message || 'Cập nhật hồ sơ nhắc nợ thành công.', true);
      await Promise.all([loadRulesAndCandidates(), loadLogs()]);
      onChanged?.();
    } catch (e: unknown) {
      onFlash((e as Error)?.message || 'Không thể cập nhật trạng thái nhật ký nhắc nợ.', false);
    } finally {
      setActingLogId(null);
    }
  };

  const exportRows = () =>
    logs.map((l) => [
      fmtDate(l.executedAtUtc),
      l.invoiceRef,
      l.merchantName,
      `GĐ ${l.stageNo} (${l.ruleCode})`,
      `${l.daysOverdue} ngày`,
      l.channel,
      fmtMoney(l.principalAmount),
      fmtMoney(l.lateFeeAmount),
      l.status,
      l.note,
    ]);

  useVinaPageExport(
    {
      title: 'Nhật ký Nhắc nợ Quá hạn & Thu hồi Công nợ (Dunning)',
      onExportExcel: () =>
        exportCurrentTable(
          'xlsx',
          'Nhật ký Nhắc nợ Quá hạn (MiniPay Dunning)',
          ['Thời gian (UTC)', 'Mã hóa đơn', 'Đối tác', 'Giai đoạn', 'Quá hạn', 'Kênh', 'Gốc', 'Phí trễ', 'Trạng thái', 'Ghi chú'],
          exportRows(),
          'minipay-dunning-logs'
        ),
      onExportPdf: () =>
        exportCurrentTable(
          'pdf',
          'Nhật ký Nhắc nợ Quá hạn (MiniPay Dunning)',
          ['Thời gian (UTC)', 'Mã hóa đơn', 'Đối tác', 'Giai đoạn', 'Quá hạn', 'Kênh', 'Gốc', 'Phí trễ', 'Trạng thái', 'Ghi chú'],
          exportRows(),
          'minipay-dunning-logs'
        ),
    },
    [logs]
  );

  const logColumns: ColumnDef<DunningExecutionLog>[] = [
    {
      key: 'executedAtUtc',
      label: 'Thời gian (UTC)',
      render: (r) => <span className="nowrap muted">{fmtDate(r.executedAtUtc)}</span>,
    },
    {
      key: 'invoiceRef',
      label: 'Mã hóa đơn',
      render: (r) => (
        <button
          type="button"
          className="link-code"
          style={{ border: 'none', background: 'transparent', padding: 0, cursor: 'pointer' }}
          onClick={() => setChaseInvoiceRef(r.invoiceRef)}
        >
          {r.invoiceRef}
        </button>
      ),
    },
    {
      key: 'merchantName',
      label: 'Đối tác / Khách hàng',
      render: (r) => <strong>{r.merchantName}</strong>,
    },
    {
      key: 'stageNo',
      label: 'Giai đoạn',
      render: (r) => (
        <span className={`badge ${stageTone(r.stageNo)}`}>
          GĐ {r.stageNo} · {r.ruleCode}
        </span>
      ),
    },
    {
      key: 'daysOverdue',
      label: 'Quá hạn',
      align: 'right',
      render: (r) => <strong className="tnum">T+{r.daysOverdue}</strong>,
    },
    {
      key: 'channel',
      label: 'Kênh',
      render: (r) => <span className="badge primary">{r.channel}</span>,
    },
    {
      key: 'principalAmount',
      label: 'Gốc quá hạn',
      align: 'right',
      render: (r) => fmtMoney(r.principalAmount),
    },
    {
      key: 'lateFeeAmount',
      label: 'Phí trễ hạn',
      align: 'right',
      render: (r) => (
        <strong style={{ color: r.lateFeeAmount > 0 ? '#d97706' : '#64748b' }}>
          {fmtMoney(r.lateFeeAmount)}
        </strong>
      ),
    },
    {
      key: 'paymentLinkUrl',
      label: 'PayLink / VietQR',
      render: (r) =>
        r.paymentLinkUrl ? (
          <Link to={r.paymentLinkUrl} className="link-code">
            Mở PayLink
          </Link>
        ) : (
          <span className="muted">Không áp dụng</span>
        ),
    },
    {
      key: 'status',
      label: 'Trạng thái',
      render: (r) => {
        const b = logStatusBadge(r.status);
        return <span className={b.cls}>{b.label}</span>;
      },
    },
    {
      key: 'actions',
      label: 'Thao tác',
      render: (r) => {
        const busy = actingLogId === r.id;
        return (
          <div className="row" style={{ gap: 6 }}>
            <button
              type="button"
              className="btn xs ghost"
              onClick={() => setChaseInvoiceRef(r.invoiceRef)}
            >
              Lịch sử
            </button>
            {r.status === 'Sent' && (
              <button
                type="button"
                className="btn xs danger"
                disabled={busy}
                onClick={() => handleLogAction(r, 'escalate')}
              >
                Escalate
              </button>
            )}
            {(r.status === 'Sent' || r.status === 'Escalated') && (
              <button
                type="button"
                className="btn xs ok"
                disabled={busy}
                onClick={() => handleLogAction(r, 'settle')}
              >
                Đã thu
              </button>
            )}
            {r.status === 'Settled' && <span className="muted">✓ Hoàn tất</span>}
          </div>
        );
      },
    },
  ];

  return (
    <>
      {/* 1. KPI Strip */}
      <div className="grid-4">
        <div className="kpi warn">
          <div className="kpi-lbl">Hóa đơn Quá hạn</div>
          <div className="kpi-val">{candidatesSummary.totalCandidates}</div>
          <div className="kpi-sub">
            Gốc: {fmtMoney(candidatesSummary.totalPrincipalAmount)} · Chờ gửi: {candidatesSummary.actionableCount}
          </div>
        </div>
        <div className="kpi err">
          <div className="kpi-lbl">Phí Trễ hạn Dự kiến / Đã áp</div>
          <div className="kpi-val">{fmtMoney(candidatesSummary.totalEstimatedLateFee + logsSummary.totalLateFeeAmount)}</div>
          <div className="kpi-sub">Đã ghi sổ: {fmtMoney(logsSummary.totalLateFeeAmount)}</div>
        </div>
        <div className="kpi info">
          <div className="kpi-lbl">Đã gửi Nhắc (Sent)</div>
          <div className="kpi-val">{logsSummary.sentCount}</div>
          <div className="kpi-sub">Tổng lượt đã chạy: {logsSummary.totalLogs}</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Chuyển cấp / Đã thu hồi</div>
          <div className="kpi-val">
            {logsSummary.escalatedCount} / {logsSummary.settledCount}
          </div>
          <div className="kpi-sub">Escalated / Settled</div>
        </div>
      </div>

      {/* 2. 4-Stage Progressive Rule Cards with Cadence Editor */}
      <DunningSchedulesPage
        rules={rules}
        onFlash={onFlash}
        onUpdated={loadRulesAndCandidates}
      />

      {/* 3. Overdue Candidates Preview & Sweep Actions */}
      <div className="card">
        <div className="card-header">
          <div>
            <h3 className="card-title">Hóa đơn / Khoản phải thu Quá hạn (Overdue Aging Candidates)</h3>
            <div className="muted">Đối chiếu tuổi nợ hiện tại, tạm dừng nhắc nợ theo thỏa thuận và xem lịch sử truy thu</div>
          </div>
          <div className="row">
            <button
              type="button"
              className="btn sm ghost"
              disabled={runningMode !== '' || loadingTop}
              onClick={() => handleRunSweep(true)}
            >
              {runningMode === 'dry' ? 'Đang kiểm tra...' : 'Run Preview (Dry-Run)'}
            </button>
            <button
              type="button"
              className="btn sm"
              disabled={runningMode !== '' || loadingTop}
              onClick={() => handleRunSweep(false)}
            >
              {runningMode === 'live' ? 'Đang chạy Dunning...' : 'Chạy Dunning & Gửi PayLink'}
            </button>
          </div>
        </div>

        {lastSweep && (
          <div className="flash ok" style={{ marginBottom: 12 }}>
            <div>
              <strong>{lastSweep.dryRun ? 'Kết quả Run Preview:' : 'Kết quả Thực thi:'}</strong> {lastSweep.message}{' '}
              <span className="muted">
                (Đánh giá: {lastSweep.evaluatedCount} · Khớp mới: {lastSweep.matchedCount} · Bỏ qua trùng: {lastSweep.skippedCount} · Tạm dừng: {lastSweep.pausedCount ?? 0} · Tổng phí trễ: {fmtMoney(lastSweep.totalLateFeeAmount)})
              </span>
            </div>
            <button type="button" className="btn xs gray" onClick={() => setLastSweep(null)}>
              Đóng
            </button>
          </div>
        )}

        <div className="table-wrap">
          <table className="tbl">
            <thead>
              <tr>
                <th>Mã hóa đơn / GD</th>
                <th>Đối tác &amp; Nội dung</th>
                <th className="num">Tuổi nợ</th>
                <th>Giai đoạn khớp</th>
                <th>Kênh</th>
                <th className="num">Gốc quá hạn</th>
                <th className="num">Phí trễ</th>
                <th>PayLink / VietQR</th>
                <th>Trạng thái xử lý</th>
                <th>Thao tác</th>
              </tr>
            </thead>
            <tbody>
              {loadingTop ? (
                <tr>
                  <td colSpan={10} style={{ textAlign: 'center', padding: 24, color: '#64748b' }}>
                    Đang tổng hợp tuổi nợ quá hạn...
                  </td>
                </tr>
              ) : candidates.length === 0 ? (
                <tr>
                  <td colSpan={10} style={{ textAlign: 'center', padding: 24, color: '#64748b' }}>
                    Không có hóa đơn quá hạn chưa tất toán.
                  </td>
                </tr>
              ) : (
                candidates.map((c) => (
                  <tr key={c.paymentIntentId}>
                    <td>
                      <span className="txn-code">{c.invoiceRef}</span>
                      <div className="muted" style={{ fontSize: 11 }}>{c.paymentStatus}</div>
                    </td>
                    <td>
                      <strong>{c.merchantName}</strong>
                      <div className="muted" style={{ fontSize: 11.5 }}>{c.orderInfo}</div>
                    </td>
                    <td className="num">
                      <span className={`badge ${stageTone(c.matchedStageNo)}`}>T+{c.daysOverdue} ngày</span>
                    </td>
                    <td>
                      {c.matchedStageNo ? (
                        <div>
                          <span className={`badge ${stageTone(c.matchedStageNo)}`}>GĐ {c.matchedStageNo}</span>
                          <div className="muted" style={{ fontSize: 11, marginTop: 2 }}>{c.matchedRuleCode}</div>
                        </div>
                      ) : (
                        <span className="muted">Chưa khớp</span>
                      )}
                    </td>
                    <td>
                      <span className="badge primary">{c.channel}</span>
                    </td>
                    <td className="num">{fmtMoney(c.principalAmount)}</td>
                    <td className="num">
                      <strong style={{ color: c.lateFeeAmount > 0 ? '#d97706' : '#64748b' }}>
                        {fmtMoney(c.lateFeeAmount)}
                      </strong>
                      {c.lateFeePct > 0 && <div className="muted" style={{ fontSize: 11 }}>({c.lateFeePct}%)</div>}
                    </td>
                    <td>
                      {c.paymentLinkUrl ? (
                        <Link to={c.paymentLinkUrl} className="link-code">
                          VietQR PayLink
                        </Link>
                      ) : (
                        <span className="muted">Chuyển pháp chế</span>
                      )}
                    </td>
                    <td>
                      {c.isPaused ? (
                        <div>
                          <span className="badge warn">Đang tạm dừng</span>
                          {c.pauseReason && <div className="muted" style={{ fontSize: 11 }}>{c.pauseReason}</div>}
                        </div>
                      ) : !c.ruleEnabled ? (
                        <span className="badge">Tầng đang tắt</span>
                      ) : c.alreadySentForStage ? (
                        <span className="badge ok">Đã gửi GĐ {c.matchedStageNo}</span>
                      ) : (
                        <span className="badge warn">Sẵn sàng gửi</span>
                      )}
                    </td>
                    <td>
                      <div className="row" style={{ gap: 6 }}>
                        <PauseDunningToggle
                          invoiceIdOrRef={c.paymentIntentId}
                          invoiceRef={c.invoiceRef}
                          isPaused={Boolean(c.isPaused)}
                          pauseReason={c.pauseReason}
                          onFlash={onFlash}
                          onChanged={loadRulesAndCandidates}
                        />
                        <button
                          type="button"
                          className="btn xs ghost"
                          onClick={() => setChaseInvoiceRef(c.invoiceRef)}
                        >
                          Lịch sử
                        </button>
                      </div>
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      {/* 4. Execution Logs Table */}
      <DataTablePaged
        title="Nhật ký Thực thi Nhắc nợ & Chuyển cấp Thu hồi (Dunning Execution Logs)"
        columns={logColumns}
        items={logs}
        totalCount={totalCount}
        page={page}
        pageSize={pageSize}
        totalPages={totalPages}
        loading={loadingLogs}
        search={q}
        onSearchChange={(val) => {
          setQ(val);
          setPage(1);
        }}
        searchPlaceholder="Tìm mã hóa đơn, đối tác, mã quy tắc..."
        onPageChange={setPage}
        onPageSizeChange={(s) => {
          setPageSize(s);
          setPage(1);
        }}
        rowKey={(r) => r.id}
        filters={
          <>
            <select
              className="select"
              value={stageFilter}
              onChange={(e) => {
                setStageFilter(e.target.value);
                setPage(1);
              }}
            >
              <option value="">Tất cả giai đoạn</option>
              <option value="1">Giai đoạn 1 (T+1..3)</option>
              <option value="2">Giai đoạn 2 (T+4..7)</option>
              <option value="3">Giai đoạn 3 (T+8..14)</option>
              <option value="4">Giai đoạn 4 (T+15+)</option>
            </select>
            <select
              className="select"
              value={statusFilter}
              onChange={(e) => {
                setStatusFilter(e.target.value);
                setPage(1);
              }}
            >
              <option value="">Tất cả trạng thái</option>
              <option value="Sent">Sent (Đã gửi)</option>
              <option value="Escalated">Escalated (Chuyển cấp)</option>
              <option value="Settled">Settled (Đã thu)</option>
            </select>
          </>
        }
      />

      <ChaseHistoryDrawer
        invoiceRef={chaseInvoiceRef}
        onClose={() => setChaseInvoiceRef(null)}
        onFlash={onFlash}
        onChanged={async () => {
          await Promise.all([loadRulesAndCandidates(), loadLogs()]);
          onChanged?.();
        }}
      />
    </>
  );
};

export default DunningCenterPage;
