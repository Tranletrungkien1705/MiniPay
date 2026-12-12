import React, { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, fmtProvider, statusBadgeInfo } from '../api/client';
import { VietQrCard } from '../components/VietQrModal';
import { useVinaPageExport } from '../vinacore-ui';

interface PaymentDetailPageProps {
  onFlash: (t: string, ok?: boolean) => void;
  refreshTick: number;
  onChanged: () => void;
}

type PayTab = 'overview' | 'ledger' | 'reconcile' | 'refunds' | 'webhooks';

const STATE_STEPS = ['Initiated', 'Pending', 'Authorized', 'Paid', 'SettledToBank'];

export const PaymentDetailPage: React.FC<PaymentDetailPageProps> = ({
  onFlash,
  refreshTick,
  onChanged,
}) => {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const [data, setData] = useState<any>(null);
  const [loading, setLoading] = useState(true);
  const [notFound, setNotFound] = useState(false);
  const [activeTab, setActiveTab] = useState<PayTab>('overview');
  const [busy, setBusy] = useState(false);

  // Inline Refund form state (ZERO window.prompt)
  const [refundAmount, setRefundAmount] = useState('');
  const [refundReasonCode, setRefundReasonCode] = useState('RF-CUST-CANCEL');
  const [refundChannel, setRefundChannel] = useState('Gateway');
  const [refundBankCode, setRefundBankCode] = useState('VCB');
  const [refundAccountNo, setRefundAccountNo] = useState('');
  const [refundNote, setRefundNote] = useState('Khách hàng yêu cầu hoàn tiền');

  // Inline Reject Refund state
  const [rejectingRefundId, setRejectingRefundId] = useState<number | null>(null);
  const [rejectReason, setRejectReason] = useState('Không đủ điều kiện hoàn tiền');

  // Inline Chargeback form state (ZERO window.prompt)
  const [cbAmount, setCbAmount] = useState('');
  const [cbReasonCode, setCbReasonCode] = useState('CB-10.4');
  const [cbNetworkRef, setCbNetworkRef] = useState('');
  const [cbSummary, setCbSummary] = useState('Chủ thẻ yêu cầu tra soát giao dịch');

  // Inline Chargeback Evidence/Resolve state
  const [editingCbId, setEditingCbId] = useState<number | null>(null);
  const [cbActionText, setCbActionText] = useState('Đính kèm hóa đơn TT78 & biên bản giao nhận POD');

  // Inline Simulate Webhook state
  const [whEventType, setWhEventType] = useState('payment.paid');
  const [whHttpCode, setWhHttpCode] = useState(200);

  const load = useCallback(async () => {
    if (!id) return;
    setLoading(true);
    setNotFound(false);
    try {
      const res = await apiFetch<any>(`/api/v1/payments/${id}`);
      setData(res);
      const p = res?.payment;
      if (p) {
        const remain = Math.max(0, Number(p.amount || 0) - Number(p.refundedAmount || 0));
        setRefundAmount(String(remain));
        setRefundChannel(p.provider === 'vietqr' || p.provider === 'bank_qr' ? 'Payout247' : 'Gateway');
        setRefundBankCode(p.bankCode || 'VCB');
        setCbAmount(String(p.amount || 0));
      }
    } catch (e: any) {
      if (e?.status === 404) setNotFound(true);
      onFlash(e.message || 'Không thể tải chi tiết giao dịch.', false);
    } finally {
      setLoading(false);
    }
  }, [id, onFlash]);

  useEffect(() => {
    load();
  }, [load, refreshTick]);

  const pay = data?.payment;
  const refunds: any[] = data?.refunds || [];
  const chargebacks: any[] = data?.chargebacks || [];
  const ledger: any[] = data?.ledger || [];
  const reconcileDetails: any[] = data?.reconcileDetails || [];
  const reconcileBatch = data?.reconcileBatch || null;
  const settlementBatch = data?.settlementBatch || null;
  const feeAudits: any[] = data?.feeAudits || [];
  const webhooks: any[] = data?.webhooks || [];
  const auditLogs: any[] = data?.auditLogs || [];
  const reasonCodes: any[] = data?.reasonCodes || [];

  const refundReasons = reasonCodes.filter((r) => r.category === 'Refund');
  const cbReasons = reasonCodes.filter((r) => r.category === 'Chargeback');

  useVinaPageExport(
    {
      title: pay ? `Chi tiết Giao dịch ${pay.txnRef}` : 'Chi tiết Giao dịch',
      onExportExcel: () => downloadBinary('/api/v1/export/payments.xlsx', `minipay-giao-dich-${pay?.txnRef || id}.xlsx`),
      onExportPdf: () =>
        pay
          ? downloadBinary(`/api/v1/export/payments/${pay.id}/receipt.pdf`, `bien-lai-${pay.txnRef}.pdf`)
          : downloadBinary('/api/v1/export/payments.pdf', 'minipay-giao-dich.pdf'),
    },
    [pay?.id, pay?.txnRef]
  );

  const transition = async (action: 'authorize' | 'capture' | 'cancel' | 'settle-to-bank') => {
    if (!pay) return;
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/payments/${pay.id}/${action}`, {
        method: 'POST',
        body: action === 'capture' ? JSON.stringify({}) : undefined,
      });
      onFlash(res.msg || 'Đã cập nhật trạng thái giao dịch.', true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const submitRefund = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!pay) return;
    const amt = Number(refundAmount);
    if (!amt || amt <= 0) {
      onFlash('Số tiền hoàn phải lớn hơn 0 VND.', false);
      return;
    }
    setBusy(true);
    try {
      const res = await apiFetch<any>('/api/v1/refunds', {
        method: 'POST',
        body: JSON.stringify({
          paymentIntentId: pay.id,
          amount: amt,
          reasonCode: refundReasonCode,
          reasonNote: refundNote.trim() || 'Hoàn tiền theo yêu cầu',
          refundChannel,
          targetBankCode: refundChannel === 'Payout247' ? refundBankCode : undefined,
          targetAccountNo: refundChannel === 'Payout247' ? refundAccountNo.trim() || undefined : undefined,
        }),
      });
      onFlash(res.msg || 'Đã tạo yêu cầu hoàn tiền (Chờ duyệt Checker).', true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const refundAction = async (rfId: number, action: 'approve' | 'execute' | 'reject', reason?: string) => {
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/refunds/${rfId}/${action}`, {
        method: 'POST',
        body: action === 'reject' ? JSON.stringify({ reason: reason || 'Từ chối yêu cầu hoàn tiền' }) : undefined,
      });
      onFlash(res.msg || 'Đã cập nhật yêu cầu hoàn tiền.', true);
      setRejectingRefundId(null);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const submitChargeback = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!pay) return;
    setBusy(true);
    try {
      const res = await apiFetch<any>('/api/v1/chargebacks', {
        method: 'POST',
        body: JSON.stringify({
          paymentIntentId: pay.id,
          disputeAmount: Number(cbAmount) || pay.amount,
          reasonCode: cbReasonCode,
          networkCaseRef: cbNetworkRef.trim() || undefined,
          evidenceSummary: cbSummary.trim() || 'Chủ thẻ yêu cầu tra soát giao dịch',
        }),
      });
      onFlash(res.msg || 'Đã mở hồ sơ khiếu nại Chargeback.', true);
      setCbNetworkRef('');
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const submitCbEvidence = async (cbId: number) => {
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/chargebacks/${cbId}/submit-evidence`, {
        method: 'POST',
        body: JSON.stringify({ evidenceSummary: cbActionText.trim() || 'Đã nộp đủ chứng từ kháng cáo' }),
      });
      onFlash(res.msg || 'Đã nộp chứng từ kháng cáo.', true);
      setEditingCbId(null);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const resolveCb = async (cbId: number, won: boolean) => {
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/chargebacks/${cbId}/resolve`, {
        method: 'POST',
        body: JSON.stringify({ won, note: cbActionText.trim() || (won ? 'Thắng kiện Chargeback' : 'Thua kiện Chargeback') }),
      });
      onFlash(res.msg || 'Đã cập nhật kết quả tranh chấp.', true);
      setEditingCbId(null);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const runFeeAudit = async () => {
    setBusy(true);
    try {
      const res = await apiFetch<any>('/api/v1/fee-audit/run', { method: 'POST' });
      onFlash(res.msg || 'Đã chạy kiểm toán phí MDR.', true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const resolveFeeAudit = async (auditId: number) => {
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/fee-audit/${auditId}/resolve`, { method: 'POST' });
      onFlash(res.msg || 'Đã xử lý sai lệch phí.', true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const simulateWebhook = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!pay) return;
    setBusy(true);
    try {
      const res = await apiFetch<any>('/api/v1/webhooks/simulate', {
        method: 'POST',
        body: JSON.stringify({
          eventType: whEventType,
          refId: pay.txnRef,
          amount: pay.amount,
          simulateHttpStatus: whHttpCode,
        }),
      });
      onFlash(res.msg || 'Đã gửi mô phỏng Outbound Webhook.', true);
      await load();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const retryWebhook = async (whId: number) => {
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/webhooks/outbound/${whId}/retry`, {
        method: 'POST',
        body: JSON.stringify({ forceFail: false }),
      });
      onFlash(res.msg || 'Đã gửi lại Webhook thành công.', true);
      await load();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  if (loading && !pay) {
    return <div className="card" style={{ padding: 28, textAlign: 'center', color: '#64748b' }}>Đang tải hồ sơ giao dịch #{id}...</div>;
  }

  if (notFound || !pay) {
    return (
      <div className="card" style={{ padding: 28 }}>
        <h3 style={{ marginTop: 0 }}>Không tìm thấy giao dịch #{id}</h3>
        <p className="muted">Giao dịch không tồn tại hoặc không thuộc tổ chức (Merchant) hiện tại.</p>
        <button type="button" className="btn sm" onClick={() => navigate('/payments')}>
          ← Quay lại danh sách Giao dịch
        </button>
      </div>
    );
  }

  const stInfo = statusBadgeInfo(pay.status);
  const stepIdx = STATE_STEPS.indexOf(pay.status);
  const remainingRefundable = Math.max(0, Number(pay.amount || 0) - Number(pay.refundedAmount || 0));
  const canRefundOrDispute = ['Paid', 'PartiallyRefunded', 'SettledToBank'].includes(pay.status);
  const totalDebit = ledger.filter((l) => l.direction === 'Debit').reduce((s, l) => s + Number(l.amount || 0), 0);
  const totalCredit = ledger.filter((l) => l.direction === 'Credit').reduce((s, l) => s + Number(l.amount || 0), 0);

  return (
    <div data-no-row-detail="true">
      <div className="detail-top-nav">
        <div className="detail-crumb">
          <button type="button" className="btn gray sm" onClick={() => navigate('/payments')}>
            ← Quay lại danh sách
          </button>
          <span>/</span>
          <Link to="/payments">Giao dịch &amp; Mã VietQR</Link>
          <span>/</span>
          <strong className="mono">{pay.txnRef}</strong>
        </div>
        <div className="row">
          <button
            type="button"
            className="btn ghost sm"
            onClick={() => downloadBinary(`/api/v1/export/payments/${pay.id}/receipt.pdf`, `bien-lai-${pay.txnRef}.pdf`).catch((e) => onFlash(e.message, false))}
          >
            In Biên lai PDF
          </button>
          {(pay.status === 'Initiated' || pay.status === 'Pending') && (
            <button type="button" className="btn gray sm" disabled={busy} onClick={() => transition('authorize')}>
              Ủy quyền (Authorize)
            </button>
          )}
          {(pay.status === 'Initiated' || pay.status === 'Pending' || pay.status === 'Authorized') && (
            <>
              <button type="button" className="btn ok sm" disabled={busy} onClick={() => transition('capture')}>
                Capture / Thu tiền
              </button>
              <button type="button" className="btn danger sm" disabled={busy} onClick={() => transition('cancel')}>
                Hủy GD
              </button>
            </>
          )}
          {pay.status === 'Paid' && (
            <button type="button" className="btn sm" disabled={busy} onClick={() => transition('settle-to-bank')}>
              Quyết toán NH
            </button>
          )}
        </div>
      </div>

      <div className="detail-hero">
        <div style={{ minWidth: 0, flex: '1 1 360px' }}>
          <h1 className="detail-hero-title">
            <span className="mono">{pay.txnRef}</span>
            <span className={stInfo.cls}>{stInfo.label}</span>
            {pay.isReconciled && <span className="badge ok">✓ Đã đối soát 1-1</span>}
          </h1>
          <div className="detail-hero-meta">
            <span>Đơn hàng: <strong className="mono">{pay.orderId}</strong></span>
            <span>·</span>
            <span>Kênh: <strong>{fmtProvider(pay.provider)}</strong></span>
            <span>·</span>
            <span>Ngân hàng: <strong>{pay.bankCode || 'VCB'}</strong></span>
            <span>·</span>
            <span>Tạo lúc: <strong>{fmtDate(pay.createdAt)}</strong></span>
          </div>
          {pay.orderInfo && (
            <div style={{ marginTop: 6, fontSize: 13, color: '#334155' }}>
              Nội dung: <strong>{pay.orderInfo}</strong>
            </div>
          )}
        </div>
        <div className="row" style={{ gap: 8 }}>
          {settlementBatch && (
            <Link to={`/settlements/${settlementBatch.id}`} className="btn ghost sm">
              Kỳ QT: {settlementBatch.settlementCode} →
            </Link>
          )}
          {reconcileBatch && (
            <Link to={`/reconcile/${reconcileBatch.id}`} className="btn ghost sm">
              Lô ĐS: {reconcileBatch.batchCode} →
            </Link>
          )}
        </div>
      </div>

      <div className="grid-4">
        <div className="kpi teal">
          <div className="kpi-lbl">Giá trị Gross</div>
          <div className="kpi-val">{fmtMoney(pay.amount)}</div>
          <div className="kpi-sub">Đã thu: {fmtMoney(pay.receivedAmount)}</div>
        </div>
        <div className="kpi info">
          <div className="kpi-lbl">Phí MDR Cổng</div>
          <div className="kpi-val">{fmtMoney(pay.platformFeeAmount)}</div>
          <div className="kpi-sub">Biểu phí kênh {fmtProvider(pay.provider)}</div>
        </div>
        <div className="kpi warn">
          <div className="kpi-lbl">Thuế VAT trên phí</div>
          <div className="kpi-val">{fmtMoney(pay.vatOnFeeAmount)}</div>
          <div className="kpi-sub">VAT 10% phí dịch vụ</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Thực nhận (Net)</div>
          <div className="kpi-val" style={{ color: '#059669' }}>{fmtMoney(pay.netAmount || pay.amount)}</div>
          <div className="kpi-sub">Đã hoàn: {fmtMoney(pay.refundedAmount)}</div>
        </div>
      </div>

      <div className="detail-tabs" role="tablist">
        <button type="button" role="tab" aria-selected={activeTab === 'overview'} className={`detail-tab ${activeTab === 'overview' ? 'active' : ''}`} onClick={() => setActiveTab('overview')}>
          1. Tổng quan &amp; VietQR EMVCo
        </button>
        <button type="button" role="tab" aria-selected={activeTab === 'ledger'} className={`detail-tab ${activeTab === 'ledger' ? 'active' : ''}`} onClick={() => setActiveTab('ledger')}>
          2. Sổ cái Kép (Ledger Legs) <span className="detail-tab-cnt">{ledger.length}</span>
        </button>
        <button type="button" role="tab" aria-selected={activeTab === 'reconcile'} className={`detail-tab ${activeTab === 'reconcile' ? 'active' : ''}`} onClick={() => setActiveTab('reconcile')}>
          3. Đối soát &amp; Phí MDR (Fee Audit) <span className="detail-tab-cnt">{reconcileDetails.length + feeAudits.length}</span>
        </button>
        <button type="button" role="tab" aria-selected={activeTab === 'refunds'} className={`detail-tab ${activeTab === 'refunds' ? 'active' : ''}`} onClick={() => setActiveTab('refunds')}>
          4. Hoàn tiền &amp; Chargebacks <span className="detail-tab-cnt">{refunds.length + chargebacks.length}</span>
        </button>
        <button type="button" role="tab" aria-selected={activeTab === 'webhooks'} className={`detail-tab ${activeTab === 'webhooks' ? 'active' : ''}`} onClick={() => setActiveTab('webhooks')}>
          5. Webhook IPN Logs &amp; Audit <span className="detail-tab-cnt">{webhooks.length + auditLogs.length}</span>
        </button>
      </div>

      {activeTab === 'overview' && (
        <>
          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Tiến trình Máy trạng thái Giao dịch (Payment State Machine)</h3>
              <span className={stInfo.cls}>{stInfo.label}</span>
            </div>
            <div className="timeline-steps" style={{ marginBottom: 14 }}>
              {STATE_STEPS.map((st, idx) => (
                <span key={st} className={`tl-step ${stepIdx > idx ? 'done' : stepIdx === idx ? 'current' : ''}`}>
                  {idx + 1}. {st}
                </span>
              ))}
              {!STATE_STEPS.includes(pay.status) && (
                <span className="tl-step current">{pay.status}</span>
              )}
            </div>

            {pay.vietQrPayload ? (
              <VietQrCard
                payload={pay.vietQrPayload}
                txnRef={pay.txnRef}
                amount={pay.amount}
                bankCode={pay.bankCode}
                mdrFee={pay.platformFeeAmount}
                vatFee={pay.vatOnFeeAmount}
                netAmount={pay.netAmount}
                onCopy={() => onFlash('Đã sao chép chuỗi VietQR EMVCo CRC16.', true)}
              />
            ) : (
              <div className="muted" style={{ padding: '10px 12px', background: '#f8fafc', borderRadius: 8, border: '1px solid #e2e8f0' }}>
                Giao dịch này sử dụng kênh <strong>{fmtProvider(pay.provider)}</strong> và không có chuỗi QR EMVCo đính kèm.
              </div>
            )}
          </div>

          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Hồ sơ Thuộc tính Đầy đủ (PaymentIntent)</h3>
              <span className="muted">ID #{pay.id}</span>
            </div>
            <div className="kv-grid">
              <div className="kv-item"><span className="kv-lbl">Mã Giao dịch (TxnRef)</span><span className="kv-val mono">{pay.txnRef}</span></div>
              <div className="kv-item"><span className="kv-lbl">Mã Đơn hàng (OrderId)</span><span className="kv-val mono">{pay.orderId}</span></div>
              <div className="kv-item"><span className="kv-lbl">Kênh / Cổng thanh toán</span><span className="kv-val">{fmtProvider(pay.provider)} ({pay.provider})</span></div>
              <div className="kv-item"><span className="kv-lbl">Ngân hàng (BankCode)</span><span className="kv-val">{pay.bankCode || '—'}</span></div>
              <div className="kv-item"><span className="kv-lbl">Mã tham chiếu NH (VnpTransactionNo)</span><span className="kv-val mono">{pay.vnpTransactionNo || '—'}</span></div>
              <div className="kv-item"><span className="kv-lbl">Mã phản hồi (ResponseCode)</span><span className="kv-val mono">{pay.responseCode || '—'}</span></div>
              <div className="kv-item"><span className="kv-lbl">Idempotency Key</span><span className="kv-val mono">{pay.idempotencyKey || '—'}</span></div>
              <div className="kv-item"><span className="kv-lbl">Số tiền Gross</span><span className="kv-val">{fmtMoney(pay.amount)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Số tiền thực thu (Received)</span><span className="kv-val">{fmtMoney(pay.receivedAmount)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Phí MDR / VAT / Net</span><span className="kv-val">{fmtMoney(pay.platformFeeAmount)} / {fmtMoney(pay.vatOnFeeAmount)} / {fmtMoney(pay.netAmount)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Đã hoàn tiền / Còn có thể hoàn</span><span className="kv-val">{fmtMoney(pay.refundedAmount)} / {fmtMoney(remainingRefundable)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Lý do hoàn gần nhất</span><span className="kv-val">{pay.refundReason || '—'}</span></div>
              <div className="kv-item"><span className="kv-lbl">Ngày khởi tạo</span><span className="kv-val">{fmtDate(pay.createdAt)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Thời điểm Ủy quyền (AuthorizedAt)</span><span className="kv-val">{fmtDate(pay.authorizedAt)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Thời điểm Thu tiền (PaidAt)</span><span className="kv-val">{fmtDate(pay.paidAt)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Thời điểm Quyết toán (SettledAt)</span><span className="kv-val">{fmtDate(pay.settledAt)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Thời điểm Hoàn tiền (RefundedAt)</span><span className="kv-val">{fmtDate(pay.refundedAt)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Hết hạn QR / Link (ExpiresAt)</span><span className="kv-val">{fmtDate(pay.expiresAt)}</span></div>
              <div className="kv-item">
                <span className="kv-lbl">Đối soát Sao kê 1-1</span>
                <span className="kv-val">
                  {reconcileBatch ? (
                    <Link to={`/reconcile/${reconcileBatch.id}`} className="link-code">
                      {reconcileBatch.batchCode} ({reconcileBatch.bankCode}) →
                    </Link>
                  ) : pay.isReconciled ? 'Đã khớp sao kê' : 'Chưa đối soát'}
                </span>
              </div>
              <div className="kv-item">
                <span className="kv-lbl">Kỳ Quyết toán T+N</span>
                <span className="kv-val">
                  {settlementBatch ? (
                    <Link to={`/settlements/${settlementBatch.id}`} className="link-code">
                      {settlementBatch.settlementCode} ({settlementBatch.status}) →
                    </Link>
                  ) : 'Chưa đưa vào kỳ quyết toán'}
                </span>
              </div>
              <div className="kv-item"><span className="kv-lbl">Nội dung thanh toán</span><span className="kv-val">{pay.orderInfo || '—'}</span></div>
            </div>
          </div>
        </>
      )}

      {activeTab === 'ledger' && (
        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Bút toán Sổ cái Kép (Double-Entry Ledger Legs)</h3>
            <div className="row">
              <span className="badge ok">Tổng Ghi Có (Credit): {fmtMoney(totalCredit)}</span>
              <span className="badge warn">Tổng Ghi Nợ (Debit): {fmtMoney(totalDebit)}</span>
            </div>
          </div>
          <div className="table-wrap">
            <table className="tbl">
              <thead>
                <tr>
                  <th>Mã lô bút toán</th>
                  <th>Ngăn số dư / TK</th>
                  <th>Chiều</th>
                  <th className="num">Số tiền</th>
                  <th className="num">Số dư trước</th>
                  <th className="num">Số dư sau</th>
                  <th>Chứng từ</th>
                  <th>Diễn giải</th>
                  <th>Thời gian</th>
                </tr>
              </thead>
              <tbody>
                {ledger.length === 0 ? (
                  <tr>
                    <td colSpan={9} style={{ textAlign: 'center', padding: 24, color: '#64748b' }}>
                      Chưa phát sinh bút toán sổ cái kép cho giao dịch này (chỉ ghi nhận sau khi Capture / Hoàn tiền / Tranh chấp).
                    </td>
                  </tr>
                ) : (
                  ledger.map((l) => (
                    <tr key={l.id}>
                      <td><span className="txn-code">{l.journalBatchId}</span></td>
                      <td>
                        <div><strong>{l.bucket}</strong></div>
                        <div className="mono muted" style={{ fontSize: 11 }}>{l.accountNo}</div>
                      </td>
                      <td>
                        <span className={`badge ${l.direction === 'Credit' ? 'ok' : 'warn'}`}>{l.direction}</span>
                      </td>
                      <td className="num"><strong>{fmtMoney(l.amount)}</strong></td>
                      <td className="num muted">{fmtMoney(l.balanceBefore)}</td>
                      <td className="num"><strong>{fmtMoney(l.balanceAfter)}</strong></td>
                      <td>
                        <span className="txn-code">{l.refId}</span>
                        <div className="muted" style={{ fontSize: 11 }}>{l.refType}</div>
                      </td>
                      <td>{l.description}</td>
                      <td className="nowrap muted">{fmtDate(l.createdAt)}</td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {activeTab === 'reconcile' && (
        <>
          <div className="grid-2">
            <div className="card">
              <div className="card-header">
                <h3 className="card-title">Liên kết Kỳ Quyết toán (Settlement Batch)</h3>
              </div>
              {settlementBatch ? (
                <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(2, minmax(0, 1fr))' }}>
                  <div className="kv-item">
                    <span className="kv-lbl">Mã Kỳ Quyết toán</span>
                    <span className="kv-val">
                      <Link to={`/settlements/${settlementBatch.id}`} className="link-code">{settlementBatch.settlementCode} →</Link>
                    </span>
                  </div>
                  <div className="kv-item">
                    <span className="kv-lbl">Trạng thái kỳ</span>
                    <span className="kv-val"><span className={statusBadgeInfo(settlementBatch.status).cls}>{statusBadgeInfo(settlementBatch.status).label}</span></span>
                  </div>
                  <div className="kv-item"><span className="kv-lbl">Gross toàn kỳ</span><span className="kv-val">{fmtMoney(settlementBatch.grossAmount)}</span></div>
                  <div className="kv-item"><span className="kv-lbl">Thực nhận Net toàn kỳ</span><span className="kv-val" style={{ color: '#059669' }}>{fmtMoney(settlementBatch.netPayoutAmount)}</span></div>
                </div>
              ) : (
                <div className="muted">Giao dịch này chưa được gom vào Kỳ Quyết toán T+N.</div>
              )}
            </div>

            <div className="card">
              <div className="card-header">
                <h3 className="card-title">Liên kết Đợt Đối soát Sao kê Ngân hàng</h3>
              </div>
              {reconcileBatch ? (
                <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(2, minmax(0, 1fr))' }}>
                  <div className="kv-item">
                    <span className="kv-lbl">Mã Đợt Đối soát</span>
                    <span className="kv-val">
                      <Link to={`/reconcile/${reconcileBatch.id}`} className="link-code">{reconcileBatch.batchCode} →</Link>
                    </span>
                  </div>
                  <div className="kv-item">
                    <span className="kv-lbl">Trạng thái lô</span>
                    <span className="kv-val"><span className={statusBadgeInfo(reconcileBatch.status).cls}>{statusBadgeInfo(reconcileBatch.status).label}</span></span>
                  </div>
                  <div className="kv-item"><span className="kv-lbl">Ngân hàng / Số TK</span><span className="kv-val">{reconcileBatch.bankCode} · {reconcileBatch.accountNo || '—'}</span></div>
                  <div className="kv-item"><span className="kv-lbl">Tỷ lệ khớp lô</span><span className="kv-val">{reconcileBatch.matchedCount}/{reconcileBatch.totalRecords} dòng</span></div>
                </div>
              ) : (
                <div className="muted">Chưa có đợt sao kê ngân hàng nào gắn với giao dịch này.</div>
              )}
            </div>
          </div>

          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Chi tiết Dòng Sao kê Đối soát (ReconcileDetail)</h3>
            </div>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr>
                    <th>Lô đối soát</th>
                    <th>Mã GD NH</th>
                    <th>Thời gian NH</th>
                    <th className="num">Tiền sao kê</th>
                    <th className="num">Tiền hệ thống</th>
                    <th>Kết quả</th>
                    <th>Diễn giải / Xử lý</th>
                  </tr>
                </thead>
                <tbody>
                  {reconcileDetails.length === 0 ? (
                    <tr><td colSpan={7} style={{ textAlign: 'center', padding: 22, color: '#64748b' }}>Chưa có dòng sao kê đối soát nào cho giao dịch này.</td></tr>
                  ) : (
                    reconcileDetails.map((d) => {
                      const st = statusBadgeInfo(d.matchStatus);
                      return (
                        <tr key={d.id}>
                          <td><Link to={`/reconcile/${d.batchId}`} className="link-code">Lô #{d.batchId} →</Link></td>
                          <td><span className="txn-code">{d.bankTxnNo}</span></td>
                          <td className="nowrap muted">{fmtDate(d.txnTime)}</td>
                          <td className="num"><strong>{fmtMoney(d.amount)}</strong></td>
                          <td className="num">{d.systemAmount ? fmtMoney(d.systemAmount) : '—'}</td>
                          <td><span className={st.cls}>{st.label}</span></td>
                          <td>
                            <div>{d.discrepancyReason}</div>
                            {d.resolutionAction && (
                              <div className="muted" style={{ fontSize: 11.5 }}>
                                Xử lý: <strong>{d.resolutionAction}</strong> bởi {d.resolvedBy} ({fmtDate(d.resolvedAt)})
                              </div>
                            )}
                          </td>
                        </tr>
                      );
                    })
                  )}
                </tbody>
              </table>
            </div>
          </div>

          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Kiểm toán Phí Ngân hàng &amp; MDR (BankFeeAuditItem)</h3>
              <button type="button" className="btn ghost sm" disabled={busy} onClick={runFeeAudit}>
                Chạy Kiểm toán Phí MDR
              </button>
            </div>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr>
                    <th>Mã Audit</th>
                    <th>NH / Kênh</th>
                    <th className="num">Giá trị GD</th>
                    <th className="num">Phí chuẩn MDR</th>
                    <th className="num">Giá vốn COGS</th>
                    <th className="num">Phí thực thu</th>
                    <th className="num">Chênh lệch</th>
                    <th>Trạng thái</th>
                    <th>Thao tác</th>
                  </tr>
                </thead>
                <tbody>
                  {feeAudits.length === 0 ? (
                    <tr><td colSpan={9} style={{ textAlign: 'center', padding: 22, color: '#64748b' }}>Chưa có bản ghi kiểm toán phí cho giao dịch này. Nhấn &ldquo;Chạy Kiểm toán Phí MDR&rdquo; để đối chiếu.</td></tr>
                  ) : (
                    feeAudits.map((a) => (
                      <tr key={a.id}>
                        <td><span className="txn-code">{a.auditCode}</span></td>
                        <td>{a.bankCode} / {a.channelCode}</td>
                        <td className="num">{fmtMoney(a.txAmount)}</td>
                        <td className="num">{fmtMoney(a.expectedFeeVnd)}</td>
                        <td className="num muted">{fmtMoney(a.expectedCogsVnd)}</td>
                        <td className="num"><strong>{fmtMoney(a.actualChargedFeeVnd)}</strong></td>
                        <td className="num" style={{ color: a.varianceVnd > 0 ? '#dc2626' : '#059669', fontWeight: 700 }}>
                          {a.varianceVnd > 0 ? `+${fmtMoney(a.varianceVnd)}` : fmtMoney(a.varianceVnd)}
                        </td>
                        <td>
                          <span className={`badge ${a.auditStatus === 'Matched' || a.auditStatus === 'Resolved' ? 'ok' : 'err'}`}>
                            {a.auditStatus}
                          </span>
                        </td>
                        <td>
                          {a.auditStatus !== 'Matched' && a.auditStatus !== 'Resolved' ? (
                            <button type="button" className="btn ok xs" disabled={busy} onClick={() => resolveFeeAudit(a.id)}>
                              Xác nhận xử lý
                            </button>
                          ) : (
                            <span className="muted">—</span>
                          )}
                        </td>
                      </tr>
                    ))
                  )}
                </tbody>
              </table>
            </div>
          </div>
        </>
      )}

      {activeTab === 'refunds' && (
        <>
          <div className="grid-2">
            <div className="card">
              <div className="card-header">
                <h3 className="card-title">Tạo Yêu cầu Hoàn tiền (Maker-Checker)</h3>
                <span className="badge info">Tối đa: {fmtMoney(remainingRefundable)}</span>
              </div>
              {canRefundOrDispute && remainingRefundable > 0 ? (
                <form onSubmit={submitRefund} className="form-grid">
                  <div className="field">
                    <label>Số tiền hoàn (VND) *</label>
                    <input
                      type="number"
                      className="input"
                      min={1000}
                      max={remainingRefundable}
                      required
                      value={refundAmount}
                      onChange={(e) => setRefundAmount(e.target.value)}
                    />
                  </div>
                  <div className="field">
                    <label>Mã lý do hoàn tiền</label>
                    <select className="select" value={refundReasonCode} onChange={(e) => setRefundReasonCode(e.target.value)}>
                      {refundReasons.length > 0 ? (
                        refundReasons.map((rc) => (
                          <option key={rc.code} value={rc.code}>{rc.code} — {rc.titleVi}</option>
                        ))
                      ) : (
                        <>
                          <option value="RF-CUST-CANCEL">RF-CUST-CANCEL — Khách hàng hủy đơn</option>
                          <option value="RF-DUP-PAY">RF-DUP-PAY — Thanh toán trùng lặp</option>
                          <option value="RF-MERCHANT-OOS">RF-MERCHANT-OOS — Hết hàng / không giao được</option>
                        </>
                      )}
                    </select>
                  </div>
                  <div className="field">
                    <label>Kênh hoàn tiền</label>
                    <select className="select" value={refundChannel} onChange={(e) => setRefundChannel(e.target.value)}>
                      <option value="Gateway">Hoàn qua Cổng thanh toán (Gateway)</option>
                      <option value="Payout247">Chi hoàn NAPAS 24/7 (Payout247)</option>
                    </select>
                  </div>
                  {refundChannel === 'Payout247' && (
                    <>
                      <div className="field">
                        <label>Ngân hàng nhận hoàn</label>
                        <select className="select" value={refundBankCode} onChange={(e) => setRefundBankCode(e.target.value)}>
                          <option value="VCB">VCB — Vietcombank</option>
                          <option value="TCB">TCB — Techcombank</option>
                          <option value="MB">MB — MB Bank</option>
                          <option value="BIDV">BIDV</option>
                          <option value="ACB">ACB</option>
                        </select>
                      </div>
                      <div className="field full">
                        <label>Số tài khoản khách nhận hoàn</label>
                        <input type="text" className="input" value={refundAccountNo} onChange={(e) => setRefundAccountNo(e.target.value)} placeholder="VD: 0011009988776" />
                      </div>
                    </>
                  )}
                  <div className="field full">
                    <label>Diễn giải lý do hoàn tiền *</label>
                    <input type="text" className="input" required value={refundNote} onChange={(e) => setRefundNote(e.target.value)} />
                  </div>
                  <div className="field full" style={{ alignItems: 'flex-end' }}>
                    <button type="submit" className="btn sm" disabled={busy}>
                      {busy ? 'Đang gửi...' : 'Gửi Yêu cầu Hoàn tiền (Chờ duyệt Checker)'}
                    </button>
                  </div>
                </form>
              ) : (
                <div className="muted">
                  {remainingRefundable <= 0
                    ? 'Giao dịch này đã được hoàn đủ 100% giá trị.'
                    : `Không thể tạo yêu cầu hoàn tiền ở trạng thái hiện tại (${pay.status}).`}
                </div>
              )}
            </div>

            <div className="card">
              <div className="card-header">
                <h3 className="card-title">Mở Hồ sơ Khiếu nại / Chargeback</h3>
                <span className="badge warn">Tạm giữ DisputeHold</span>
              </div>
              {canRefundOrDispute ? (
                <form onSubmit={submitChargeback} className="form-grid">
                  <div className="field">
                    <label>Số tiền tranh chấp (VND) *</label>
                    <input
                      type="number"
                      className="input"
                      min={1000}
                      max={pay.amount}
                      required
                      value={cbAmount}
                      onChange={(e) => setCbAmount(e.target.value)}
                    />
                  </div>
                  <div className="field">
                    <label>Mã lý do Chargeback</label>
                    <select className="select" value={cbReasonCode} onChange={(e) => setCbReasonCode(e.target.value)}>
                      {cbReasons.length > 0 ? (
                        cbReasons.map((rc) => (
                          <option key={rc.code} value={rc.code}>{rc.code} — {rc.titleVi}</option>
                        ))
                      ) : (
                        <>
                          <option value="CB-10.4">CB-10.4 — Gian lận thẻ không hiện diện</option>
                          <option value="CB-13.1">CB-13.1 — Không nhận được hàng/dịch vụ</option>
                          <option value="CB-4853">CB-4853 — Tranh chấp chất lượng dịch vụ</option>
                        </>
                      )}
                    </select>
                  </div>
                  <div className="field full">
                    <label>Mã tra soát ngân hàng (tùy chọn)</label>
                    <input type="text" className="input" value={cbNetworkRef} onChange={(e) => setCbNetworkRef(e.target.value)} placeholder="VD: DISP-2026-8812" />
                  </div>
                  <div className="field full">
                    <label>Tóm tắt khiếu nại &amp; yêu cầu chứng từ *</label>
                    <textarea rows={2} className="textarea" required value={cbSummary} onChange={(e) => setCbSummary(e.target.value)} />
                  </div>
                  <div className="field full" style={{ alignItems: 'flex-end' }}>
                    <button type="submit" className="btn danger sm" disabled={busy}>
                      {busy ? 'Đang mở hồ sơ...' : 'Mở Hồ sơ Chargeback'}
                    </button>
                  </div>
                </form>
              ) : (
                <div className="muted">Chỉ mở được hồ sơ tranh chấp cho giao dịch đã thanh toán (Paid / SettledToBank).</div>
              )}
            </div>
          </div>

          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Danh sách Yêu cầu Hoàn tiền ({refunds.length})</h3>
            </div>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr>
                    <th>Mã hoàn tiền</th>
                    <th>Loại / Kênh</th>
                    <th className="num">Số tiền hoàn</th>
                    <th>Lý do</th>
                    <th>Maker / Checker</th>
                    <th>Trạng thái</th>
                    <th>Thao tác</th>
                  </tr>
                </thead>
                <tbody>
                  {refunds.length === 0 ? (
                    <tr><td colSpan={7} style={{ textAlign: 'center', padding: 20, color: '#64748b' }}>Chưa có yêu cầu hoàn tiền nào.</td></tr>
                  ) : (
                    refunds.map((rf) => {
                      const st = statusBadgeInfo(rf.status);
                      return (
                        <React.Fragment key={rf.id}>
                          <tr>
                            <td><span className="txn-code">{rf.refundCode}</span></td>
                            <td>{rf.refundType} · <span className="muted">{rf.refundChannel || 'Gateway'}</span></td>
                            <td className="num"><strong>{fmtMoney(rf.amount)}</strong></td>
                            <td>
                              <div><span className="badge">{rf.reasonCode}</span></div>
                              <div className="muted" style={{ fontSize: 12, marginTop: 2 }}>{rf.reasonNote}</div>
                            </td>
                            <td style={{ fontSize: 12 }}>
                              <div>M: {rf.makerUser || '—'}</div>
                              <div className="muted">C: {rf.checkerUser || '—'}</div>
                            </td>
                            <td><span className={st.cls}>{st.label}</span></td>
                            <td>
                              <div className="row">
                                {rf.status === 'Requested' && (
                                  <>
                                    <button type="button" className="btn ok xs" disabled={busy} onClick={() => refundAction(rf.id, 'approve')}>Duyệt</button>
                                    <button type="button" className="btn danger xs" disabled={busy} onClick={() => { setRejectingRefundId(rf.id); setRejectReason('Không đủ điều kiện hoàn tiền'); }}>Từ chối</button>
                                  </>
                                )}
                                {rf.status === 'Approved' && (
                                  <button type="button" className="btn xs" disabled={busy} onClick={() => refundAction(rf.id, 'execute')}>Giải ngân hoàn</button>
                                )}
                                {rf.status === 'Refunded' && <span className="muted">✓ {fmtDate(rf.completedAt)}</span>}
                              </div>
                            </td>
                          </tr>
                          {rejectingRefundId === rf.id && (
                            <tr className="inline-resolve-row">
                              <td colSpan={7}>
                                <div className="row" style={{ gap: 8 }}>
                                  <strong style={{ fontSize: 12.5 }}>Lý do từ chối {rf.refundCode}:</strong>
                                  <input
                                    type="text"
                                    className="input"
                                    style={{ flex: 1, minWidth: 220 }}
                                    value={rejectReason}
                                    onChange={(e) => setRejectReason(e.target.value)}
                                  />
                                  <button type="button" className="btn danger xs" disabled={busy} onClick={() => refundAction(rf.id, 'reject', rejectReason)}>
                                    Xác nhận từ chối
                                  </button>
                                  <button type="button" className="btn gray xs" onClick={() => setRejectingRefundId(null)}>
                                    Hủy
                                  </button>
                                </div>
                              </td>
                            </tr>
                          )}
                        </React.Fragment>
                      );
                    })
                  )}
                </tbody>
              </table>
            </div>
          </div>

          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Hồ sơ Khiếu nại &amp; Chargebacks ({chargebacks.length})</h3>
            </div>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr>
                    <th>Mã hồ sơ</th>
                    <th>Mã NH / Lý do</th>
                    <th className="num">Số tiền tranh chấp</th>
                    <th>Chứng từ / Ghi chú</th>
                    <th>Hạn SLA</th>
                    <th>Trạng thái</th>
                    <th>Thao tác</th>
                  </tr>
                </thead>
                <tbody>
                  {chargebacks.length === 0 ? (
                    <tr><td colSpan={7} style={{ textAlign: 'center', padding: 20, color: '#64748b' }}>Chưa có hồ sơ Chargeback nào.</td></tr>
                  ) : (
                    chargebacks.map((cb) => {
                      const st = statusBadgeInfo(cb.status);
                      const isOpen = !['Won', 'Lost'].includes(cb.status);
                      return (
                        <React.Fragment key={cb.id}>
                          <tr>
                            <td><span className="txn-code">{cb.caseCode}</span></td>
                            <td>
                              <div className="mono">{cb.networkCaseRef || '—'}</div>
                              <span className="badge">{cb.reasonCode}</span>
                            </td>
                            <td className="num"><strong>{fmtMoney(cb.disputeAmount)}</strong></td>
                            <td style={{ maxWidth: 260, fontSize: 12.5 }}>
                              <div>{cb.evidenceSummary || '—'}</div>
                              {cb.resolutionNote && <div className="muted" style={{ marginTop: 2 }}>KQ: {cb.resolutionNote}</div>}
                            </td>
                            <td className="nowrap muted">{fmtDate(cb.slaDeadlineAt)}</td>
                            <td><span className={st.cls}>{st.label}</span></td>
                            <td>
                              <div className="row">
                                {isOpen && (
                                  <button
                                    type="button"
                                    className="btn ghost xs"
                                    onClick={() => {
                                      setEditingCbId(editingCbId === cb.id ? null : cb.id);
                                      setCbActionText(cb.evidenceSummary || 'Đính kèm hóa đơn TT78 & biên bản giao nhận');
                                    }}
                                  >
                                    Xử lý hồ sơ
                                  </button>
                                )}
                                <button
                                  type="button"
                                  className="btn gray xs"
                                  onClick={() => downloadBinary(`/api/v1/chargebacks/${cb.id}/evidence-pack.pdf`, `evidence-${cb.caseCode}.pdf`).catch((e) => onFlash(e.message, false))}
                                >
                                  PDF Hồ sơ
                                </button>
                              </div>
                            </td>
                          </tr>
                          {editingCbId === cb.id && (
                            <tr className="inline-resolve-row">
                              <td colSpan={7}>
                                <div className="row" style={{ gap: 8 }}>
                                  <input
                                    type="text"
                                    className="input"
                                    style={{ flex: 1, minWidth: 240 }}
                                    value={cbActionText}
                                    onChange={(e) => setCbActionText(e.target.value)}
                                    placeholder="Tóm tắt chứng từ hoặc ghi chú kết quả..."
                                  />
                                  <button type="button" className="btn ghost xs" disabled={busy} onClick={() => submitCbEvidence(cb.id)}>Nộp chứng từ NH</button>
                                  <button type="button" className="btn ok xs" disabled={busy} onClick={() => resolveCb(cb.id, true)}>Chốt Thắng kiện</button>
                                  <button type="button" className="btn danger xs" disabled={busy} onClick={() => resolveCb(cb.id, false)}>Chốt Thua kiện</button>
                                  <button type="button" className="btn gray xs" onClick={() => setEditingCbId(null)}>Đóng</button>
                                </div>
                              </td>
                            </tr>
                          )}
                        </React.Fragment>
                      );
                    })
                  )}
                </tbody>
              </table>
            </div>
          </div>
        </>
      )}

      {activeTab === 'webhooks' && (
        <>
          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Nhật ký Outbound Webhook IPN ({webhooks.length})</h3>
              <form onSubmit={simulateWebhook} className="row">
                <select className="select" value={whEventType} onChange={(e) => setWhEventType(e.target.value)}>
                  <option value="payment.paid">payment.paid</option>
                  <option value="payment.settled">payment.settled</option>
                  <option value="refund.completed">refund.completed</option>
                  <option value="chargeback.opened">chargeback.opened</option>
                </select>
                <select className="select" value={whHttpCode} onChange={(e) => setWhHttpCode(Number(e.target.value))}>
                  <option value={200}>HTTP 200 (OK)</option>
                  <option value={504}>HTTP 504 (Timeout → Retry)</option>
                  <option value={500}>HTTP 500 (Error → Retry)</option>
                </select>
                <button type="submit" className="btn sm" disabled={busy}>Gửi thử Webhook</button>
              </form>
            </div>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr>
                    <th>Mã sự kiện</th>
                    <th>Loại sự kiện</th>
                    <th>Target URL</th>
                    <th>HMAC-SHA256</th>
                    <th className="num">HTTP / ms</th>
                    <th>Thử lại</th>
                    <th>Trạng thái</th>
                    <th>Thao tác</th>
                  </tr>
                </thead>
                <tbody>
                  {webhooks.length === 0 ? (
                    <tr><td colSpan={8} style={{ textAlign: 'center', padding: 20, color: '#64748b' }}>Chưa có log Outbound Webhook nào gắn với mã {pay.txnRef}.</td></tr>
                  ) : (
                    webhooks.map((w) => (
                      <tr key={w.id}>
                        <td><span className="txn-code">{w.eventCode}</span></td>
                        <td><span className="badge primary">{w.eventType}</span></td>
                        <td className="mono" style={{ maxWidth: 220, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }} title={w.targetUrl}>{w.targetUrl}</td>
                        <td className="mono muted" style={{ fontSize: 11 }}>{String(w.signature || '').slice(0, 22)}...</td>
                        <td className="num">{w.httpStatusCode} / {w.latencyMs}ms</td>
                        <td>{w.attemptCount}/{w.maxAttempts}</td>
                        <td>
                          <span className={`badge ${w.status === 'Delivered' ? 'ok' : w.status === 'DeadLetter' ? 'err' : 'warn'}`}>
                            {w.status}
                          </span>
                        </td>
                        <td>
                          {w.status !== 'Delivered' ? (
                            <button type="button" className="btn ok xs" disabled={busy} onClick={() => retryWebhook(w.id)}>Retry</button>
                          ) : (
                            <span className="muted">{fmtDate(w.lastAttemptAt)}</span>
                          )}
                        </td>
                      </tr>
                    ))
                  )}
                </tbody>
              </table>
            </div>
          </div>

          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Nhật ký Kiểm toán Bất biến (Audit Log — {auditLogs.length})</h3>
            </div>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr>
                    <th>Thời gian</th>
                    <th>Hành động</th>
                    <th>Đối tượng</th>
                    <th>Người thực hiện</th>
                    <th>Vai trò</th>
                    <th>Chi tiết</th>
                  </tr>
                </thead>
                <tbody>
                  {auditLogs.length === 0 ? (
                    <tr><td colSpan={6} style={{ textAlign: 'center', padding: 20, color: '#64748b' }}>Chưa có bản ghi Audit Log cho giao dịch này.</td></tr>
                  ) : (
                    auditLogs.map((a) => (
                      <tr key={a.id}>
                        <td className="nowrap muted">{fmtDate(a.createdAt)}</td>
                        <td><span className="badge info">{a.action}</span></td>
                        <td><span className="txn-code">{a.entityName}</span> · <span className="mono">{a.entityId}</span></td>
                        <td>{a.userEmail}</td>
                        <td><span className="badge">{a.role}</span></td>
                        <td>{a.detail}</td>
                      </tr>
                    ))
                  )}
                </tbody>
              </table>
            </div>
          </div>
        </>
      )}
    </div>
  );
};
