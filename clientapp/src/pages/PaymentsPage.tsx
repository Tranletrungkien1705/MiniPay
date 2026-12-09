import React, { useEffect, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, fmtProvider, statusBadgeInfo } from '../api/client';
import { BackdropModal } from '../components/BackdropModal';
import { DataTablePaged, ColumnDef } from '../components/DataTablePaged';
import { VietQrCard } from '../components/VietQrModal';
import { useVinaPageExport } from '../vinacore-ui';

interface PaymentsPageProps {
  onFlash: (t: string, ok?: boolean) => void;
  refreshTick: number;
  onChanged: () => void;
  openCreateSignal: number;
}

const STATE_STEPS = ['Initiated', 'Pending', 'Authorized', 'Paid', 'SettledToBank'];

export const PaymentsPage: React.FC<PaymentsPageProps> = ({
  onFlash,
  refreshTick,
  onChanged,
  openCreateSignal,
}) => {
  const [searchParams, setSearchParams] = useSearchParams();
  const [items, setItems] = useState<any[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [totalPages, setTotalPages] = useState(1);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [q, setQ] = useState('');
  const [status, setStatus] = useState(searchParams.get('status') || '');
  const [provider, setProvider] = useState('');
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    const s = searchParams.get('status') || '';
    setStatus(s);
    setPage(1);
  }, [searchParams]);

  const [detail, setDetail] = useState<any>(null);
  const [createOpen, setCreateOpen] = useState(false);
  const [newAmount, setNewAmount] = useState('2500000');
  const [newOrderId, setNewOrderId] = useState('');
  const [newOrderInfo, setNewOrderInfo] = useState('');
  const [newProvider, setNewProvider] = useState('vietqr');
  const [newBankCode, setNewBankCode] = useState('VCB');
  const [createdQr, setCreatedQr] = useState<any>(null);
  const [busy, setBusy] = useState(false);

  const load = async () => {
    setLoading(true);
    try {
      const sp = new URLSearchParams({
        page: String(page),
        pageSize: String(pageSize),
      });
      if (q.trim()) sp.set('q', q.trim());
      if (status) sp.set('status', status);
      if (provider) sp.set('provider', provider);
      const res = await apiFetch<any>(`/api/v1/payments?${sp.toString()}`);
      setItems(res.items || []);
      setTotalCount(res.totalCount || 0);
      setTotalPages(res.totalPages || 1);
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    load();
  }, [page, pageSize, status, provider, refreshTick]);

  useEffect(() => {
    const t = setTimeout(() => {
      setPage(1);
      load();
    }, 220);
    return () => clearTimeout(t);
  }, [q]);

  useEffect(() => {
    if (openCreateSignal > 0) {
      setCreatedQr(null);
      setCreateOpen(true);
    }
  }, [openCreateSignal]);

  const openDetail = async (row: any) => {
    try {
      const res = await apiFetch<any>(`/api/v1/payments/${row.id}`);
      setDetail(res);
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const transition = async (id: number, action: 'authorize' | 'capture' | 'cancel' | 'settle-to-bank') => {
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/payments/${id}/${action}`, {
        method: 'POST',
        body: action === 'capture' ? JSON.stringify({}) : undefined,
      });
      onFlash(res.msg || 'Đã cập nhật trạng thái giao dịch.', true);
      await load();
      onChanged();
      if (detail?.payment?.id === id) await openDetail({ id });
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const requestRefund = async (p: any) => {
    const amtStr = window.prompt(`Nhập số tiền hoàn (tối đa ${fmtMoney(p.amount - (p.refundedAmount || 0))}):`, String(p.amount - (p.refundedAmount || 0)));
    if (!amtStr) return;
    const amt = Number(amtStr.replace(/[^\d]/g, ''));
    const reason = window.prompt('Lý do hoàn tiền:', 'Khách hàng yêu cầu hoàn tiền');
    try {
      const res = await apiFetch<any>('/api/v1/refunds', {
        method: 'POST',
        body: JSON.stringify({ paymentIntentId: p.id, amount: amt, reasonCode: 'RF-CUST-CANCEL', reasonNote: reason || 'Hoàn tiền' }),
      });
      onFlash(res.msg || 'Đã tạo yêu cầu hoàn tiền (Chờ duyệt).', true);
      await openDetail(p);
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const openChargeback = async (p: any) => {
    const note = window.prompt('Mô tả khiếu nại / yêu cầu tra soát:', 'Chủ thẻ yêu cầu tra soát giao dịch');
    if (note === null) return;
    try {
      const res = await apiFetch<any>('/api/v1/chargebacks', {
        method: 'POST',
        body: JSON.stringify({ paymentIntentId: p.id, disputeAmount: p.amount, reasonCode: 'CB-10.4', evidenceSummary: note }),
      });
      onFlash(res.msg || 'Đã mở hồ sơ Chargeback.', true);
      await openDetail(p);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const handleCreatePayment = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    try {
      const res = await apiFetch<any>('/api/v1/payments', {
        method: 'POST',
        body: JSON.stringify({
          amount: Number(newAmount),
          orderId: newOrderId.trim() || undefined,
          orderInfo: newOrderInfo.trim() || undefined,
          provider: newProvider,
          bankCode: newBankCode,
          idempotencyKey: `UI-${Date.now()}`,
        }),
      });
      setCreatedQr(res);
      onFlash(`Đã tạo yêu cầu thanh toán ${res.txnRef} kèm VietQR EMVCo CRC16.`, true);
      await load();
      onChanged();
    } catch (err: any) {
      onFlash(err.message, false);
    } finally {
      setBusy(false);
    }
  };

  const columns: ColumnDef<any>[] = [
    { key: 'txnRef', label: 'Mã GD', render: (r) => <span className="txn-code">{r.txnRef}</span> },
    { key: 'orderId', label: 'Mã đơn', render: (r) => <span className="mono nowrap">{r.orderId}</span> },
    { key: 'provider', label: 'Kênh', render: (r) => fmtProvider(r.provider) },
    { key: 'bankCode', label: 'NH', render: (r) => r.bankCode || '—' },
    {
      key: 'orderInfo',
      label: 'Nội dung thanh toán',
      render: (r) => (
        <span style={{ display: 'inline-block', maxWidth: 230, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }} title={r.orderInfo}>
          {r.orderInfo}
        </span>
      ),
    },
    { key: 'amount', label: 'Số tiền', align: 'right', render: (r) => <strong>{fmtMoney(r.amount)}</strong> },
    { key: 'netAmount', label: 'Thực nhận (Net)', align: 'right', render: (r) => <span className="muted">{fmtMoney(r.netAmount || r.amount)}</span> },
    {
      key: 'status',
      label: 'Trạng thái',
      render: (r) => {
        const st = statusBadgeInfo(r.status);
        return <span className={st.cls}>{st.label}</span>;
      },
    },
    { key: 'createdAt', label: 'Thời gian', render: (r) => <span className="nowrap muted">{fmtDate(r.createdAt)}</span> },
    {
      key: 'actions',
      label: 'Thao tác',
      render: (r) => (
        <div className="row" onClick={(e) => e.stopPropagation()}>
          <button type="button" className="btn ghost xs" onClick={() => openDetail(r)}>Chi tiết</button>
          {(r.status === 'Pending' || r.status === 'Initiated' || r.status === 'Authorized') && (
            <button type="button" className="btn ok xs" onClick={() => transition(r.id, 'capture')}>Capture</button>
          )}
        </div>
      ),
    },
  ];

  const curPay = detail?.payment;
  const stepIdx = curPay ? STATE_STEPS.indexOf(curPay.status) : -1;

  useVinaPageExport(
    {
      title: 'Danh sách Giao dịch & Mã VietQR',
      onExportExcel: () => downloadBinary(`/api/v1/export/payments.xlsx?status=${encodeURIComponent(status)}&provider=${encodeURIComponent(provider)}`, 'minipay-giao-dich.xlsx'),
      onExportPdf: () => downloadBinary(`/api/v1/export/payments.pdf?status=${encodeURIComponent(status)}&provider=${encodeURIComponent(provider)}`, 'minipay-giao-dich.pdf'),
    },
    [status, provider]
  );

  return (
    <>
      <DataTablePaged
        title="Quản lý Giao dịch Thu hộ & Máy trạng thái (Pay-in)"
        columns={columns}
        items={items}
        totalCount={totalCount}
        page={page}
        pageSize={pageSize}
        totalPages={totalPages}
        loading={loading}
        search={q}
        onSearchChange={setQ}
        searchPlaceholder="Tìm Mã GD, Mã đơn, Nội dung..."
        onPageChange={setPage}
        onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
        onRowClick={openDetail}
        rowKey={(r) => r.id}
        filters={
          <>
            <select className="select" value={status} onChange={(e) => { const v = e.target.value; setStatus(v); setPage(1); setSearchParams(v ? { status: v } : {}); }}>
              <option value="">Tất cả trạng thái</option>
              <option value="Initiated">Khởi tạo (Initiated)</option>
              <option value="Pending">Chờ thanh toán (Pending)</option>
              <option value="Authorized">Đã ủy quyền (Authorized)</option>
              <option value="Paid">Đã thanh toán (Paid)</option>
              <option value="SettledToBank">Đã quyết toán NH (SettledToBank)</option>
              <option value="PartiallyRefunded">Hoàn một phần</option>
              <option value="Refunded">Đã hoàn tiền</option>
              <option value="Disputed">Đang tranh chấp</option>
              <option value="Failed">Thất bại</option>
              <option value="Cancelled">Đã hủy</option>
            </select>
            <select className="select" value={provider} onChange={(e) => { setProvider(e.target.value); setPage(1); }}>
              <option value="">Tất cả kênh</option>
              <option value="vietqr">VietQR</option>
              <option value="bank_qr">Bank QR</option>
              <option value="vnpay">VNPay</option>
              <option value="momo">MoMo</option>
              <option value="bank_transfer">Chuyển khoản B2B</option>
              <option value="cod_settlement">Đối soát COD</option>
            </select>
          </>
        }
        actions={
          <button type="button" className="btn sm" onClick={() => { setCreatedQr(null); setCreateOpen(true); }}>
            + Tạo yêu cầu &amp; VietQR
          </button>
        }
      />

      {curPay && (
        <BackdropModal variant="drawer" onClose={() => setDetail(null)}>
          <div className="drawer">
            <div className="drawer-head">
              <div>
                <h2>Chi tiết Giao dịch <span className="txn-code">{curPay.txnRef}</span></h2>
                <div className="muted">Đơn hàng: {curPay.orderId} · {fmtProvider(curPay.provider)} · {curPay.bankCode || 'VCB'}</div>
              </div>
              <button type="button" className="btn gray sm" onClick={() => setDetail(null)}>Đóng</button>
            </div>
            <div className="drawer-body">
              <div className="timeline-steps">
                {STATE_STEPS.map((st, idx) => (
                  <span key={st} className={`tl-step ${stepIdx > idx ? 'done' : stepIdx === idx ? 'current' : ''}`}>
                    {st}
                  </span>
                ))}
                {!STATE_STEPS.includes(curPay.status) && (
                  <span className="tl-step current">{curPay.status}</span>
                )}
              </div>

              {curPay.vietQrPayload && (
                <div style={{ marginBottom: 14 }}>
                  <VietQrCard
                    payload={curPay.vietQrPayload}
                    txnRef={curPay.txnRef}
                    amount={curPay.amount}
                    bankCode={curPay.bankCode}
                    mdrFee={curPay.platformFeeAmount}
                    vatFee={curPay.vatOnFeeAmount}
                    netAmount={curPay.netAmount}
                    onCopy={() => onFlash('Đã sao chép chuỗi VietQR EMVCo CRC16.', true)}
                  />
                </div>
              )}

              <div className="card" style={{ padding: 12 }}>
                <div className="grid-2" style={{ marginBottom: 0, gap: 8 }}>
                  <div><span className="muted">Số tiền Gross:</span> <strong>{fmtMoney(curPay.amount)}</strong></div>
                  <div><span className="muted">Phí MDR + VAT:</span> <strong>{fmtMoney((curPay.platformFeeAmount || 0) + (curPay.vatOnFeeAmount || 0))}</strong></div>
                  <div><span className="muted">Thực nhận (Net):</span> <strong style={{ color: '#059669' }}>{fmtMoney(curPay.netAmount || curPay.amount)}</strong></div>
                  <div><span className="muted">Đã hoàn:</span> <strong>{fmtMoney(curPay.refundedAmount || 0)}</strong></div>
                  <div><span className="muted">Mã tham chiếu NH:</span> <span className="mono">{curPay.vnpTransactionNo || '—'}</span></div>
                  <div><span className="muted">Đối soát 1-1:</span> <strong>{curPay.isReconciled ? 'Đã khớp sao kê' : 'Chưa đối soát'}</strong></div>
                </div>
              </div>

              {(detail.refunds?.length > 0 || detail.chargebacks?.length > 0) && (
                <div className="card" style={{ padding: 12 }}>
                  <strong>Lịch sử Hoàn tiền / Khiếu nại liên quan</strong>
                  <ul style={{ margin: '8px 0 0', paddingLeft: 18, fontSize: 12.5 }}>
                    {detail.refunds?.map((rf: any) => (
                      <li key={rf.id}>Hoàn tiền {rf.refundCode} ({rf.refundType}): {fmtMoney(rf.amount)} — <strong>{rf.status}</strong></li>
                    ))}
                    {detail.chargebacks?.map((cb: any) => (
                      <li key={cb.id}>Chargeback {cb.caseCode} ({cb.reasonCode}): {fmtMoney(cb.disputeAmount)} — <strong>{cb.status}</strong></li>
                    ))}
                  </ul>
                </div>
              )}
            </div>
            <div className="drawer-foot">
              <button
                type="button"
                className="btn ghost sm"
                onClick={() => downloadBinary(`/api/v1/export/payments/${curPay.id}/receipt.pdf`, `bien-lai-${curPay.txnRef}.pdf`).catch((e) => onFlash(e.message, false))}
              >
                In Biên lai PDF
              </button>
              {(curPay.status === 'Initiated' || curPay.status === 'Pending') && (
                <button type="button" className="btn gray sm" disabled={busy} onClick={() => transition(curPay.id, 'authorize')}>
                  Ủy quyền (Authorize)
                </button>
              )}
              {(curPay.status === 'Initiated' || curPay.status === 'Pending' || curPay.status === 'Authorized') && (
                <>
                  <button type="button" className="btn ok sm" disabled={busy} onClick={() => transition(curPay.id, 'capture')}>
                    Capture / Thu tiền
                  </button>
                  <button type="button" className="btn danger sm" disabled={busy} onClick={() => transition(curPay.id, 'cancel')}>
                    Hủy GD
                  </button>
                </>
              )}
              {curPay.status === 'Paid' && (
                <button type="button" className="btn sm" disabled={busy} onClick={() => transition(curPay.id, 'settle-to-bank')}>
                  Quyết toán NH
                </button>
              )}
              {(curPay.status === 'Paid' || curPay.status === 'PartiallyRefunded' || curPay.status === 'SettledToBank') && (
                <>
                  <button type="button" className="btn ghost sm" onClick={() => requestRefund(curPay)}>
                    Yêu cầu Hoàn tiền
                  </button>
                  <button type="button" className="btn danger sm" onClick={() => openChargeback(curPay)}>
                    Mở Chargeback
                  </button>
                </>
              )}
            </div>
          </div>
        </BackdropModal>
      )}

      {createOpen && (
        <BackdropModal onClose={() => setCreateOpen(false)}>
          <div className="modal">
            <div className="modal-head">
              <h3>Tạo Yêu cầu Thanh toán &amp; Sinh VietQR EMVCo CRC16</h3>
              <button type="button" className="btn gray xs" onClick={() => setCreateOpen(false)}>Đóng</button>
            </div>
            <form onSubmit={handleCreatePayment}>
              <div className="modal-body">
                <div className="form-grid">
                  <div className="field">
                    <label>Số tiền (VND) *</label>
                    <input type="number" min={1000} required className="input" value={newAmount} onChange={(e) => setNewAmount(e.target.value)} />
                  </div>
                  <div className="field">
                    <label>Kênh thanh toán</label>
                    <select className="select" value={newProvider} onChange={(e) => setNewProvider(e.target.value)}>
                      <option value="vietqr">VietQR (NAPAS 24/7)</option>
                      <option value="vnpay">VNPay v2.1.0</option>
                      <option value="momo">Ví MoMo v2</option>
                      <option value="bank_transfer">Chuyển khoản B2B</option>
                    </select>
                  </div>
                  <div className="field">
                    <label>Ngân hàng</label>
                    <select className="select" value={newBankCode} onChange={(e) => setNewBankCode(e.target.value)}>
                      <option value="VCB">VCB — Vietcombank</option>
                      <option value="TCB">TCB — Techcombank</option>
                      <option value="MB">MB — MB Bank</option>
                      <option value="BIDV">BIDV</option>
                      <option value="ACB">ACB</option>
                      <option value="VPBank">VPBank</option>
                    </select>
                  </div>
                  <div className="field">
                    <label>Mã đơn hàng (tùy chọn)</label>
                    <input type="text" className="input" value={newOrderId} onChange={(e) => setNewOrderId(e.target.value)} placeholder="VD: ORD-2026-99" />
                  </div>
                  <div className="field full">
                    <label>Nội dung thanh toán</label>
                    <input type="text" className="input" value={newOrderInfo} onChange={(e) => setNewOrderInfo(e.target.value)} placeholder="VD: Thanh toán đơn hàng TMĐT" />
                  </div>
                </div>

                {createdQr && (
                  <div style={{ marginTop: 14 }}>
                    <VietQrCard
                      payload={createdQr.qrContent}
                      txnRef={createdQr.txnRef}
                      amount={createdQr.amount}
                      bankCode={createdQr.bankCode}
                      mdrFee={createdQr.platformFeeAmount}
                      vatFee={createdQr.vatOnFeeAmount}
                      netAmount={createdQr.netAmount}
                      onCopy={() => onFlash('Đã sao chép chuỗi VietQR EMVCo CRC16.', true)}
                    />
                  </div>
                )}
              </div>
              <div className="modal-foot">
                <button type="button" className="btn gray sm" onClick={() => setCreateOpen(false)}>Đóng</button>
                <button type="submit" className="btn sm" disabled={busy}>
                  {busy ? 'Đang khởi tạo...' : 'Tạo giao dịch & Mã QR'}
                </button>
              </div>
            </form>
          </div>
        </BackdropModal>
      )}
    </>
  );
};
