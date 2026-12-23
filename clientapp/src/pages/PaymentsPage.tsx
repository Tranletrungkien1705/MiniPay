import React, { useEffect, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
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

export const PaymentsPage: React.FC<PaymentsPageProps> = ({
  onFlash,
  refreshTick,
  onChanged,
  openCreateSignal,
}) => {
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const [items, setItems] = useState<any[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [totalPages, setTotalPages] = useState(1);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [q, setQ] = useState(searchParams.get('vietqr') || '');
  const [status, setStatus] = useState(searchParams.get('status') || '');
  const [provider, setProvider] = useState('');
  const [loading, setLoading] = useState(false);
  const [payLinkModal, setPayLinkModal] = useState<{
    payment: any;
    amount: number;
    stage: string;
  } | null>(null);

  const vietqrParam = searchParams.get('vietqr') || '';
  const amountParam = searchParams.get('amount') || '';
  const stageParam = searchParams.get('stage') || '';

  useEffect(() => {
    const s = searchParams.get('status') || '';
    const vq = searchParams.get('vietqr') || '';
    setStatus(s);
    if (vq) setQ(vq);
    setPage(1);
  }, [searchParams]);

  useEffect(() => {
    if (!vietqrParam) {
      setPayLinkModal(null);
      return;
    }
    let cancelled = false;
    (async () => {
      try {
        const res = await apiFetch<any>(`/api/v1/payments?q=${encodeURIComponent(vietqrParam)}&page=1&pageSize=15`);
        if (cancelled) return;
        const list: any[] = res.items || [];
        const match = list.find((x) => x.txnRef?.toLowerCase() === vietqrParam.toLowerCase()) || list[0];
        if (match) {
          const payable = Number(amountParam) > 0 ? Number(amountParam) : match.amount;
          setPayLinkModal({ payment: match, amount: payable, stage: stageParam });
        } else {
          onFlash(`Không tìm thấy giao dịch ${vietqrParam} từ VietQR PayLink.`, false);
        }
      } catch (e: any) {
        if (!cancelled) onFlash(e.message, false);
      }
    })();
    return () => { cancelled = true; };
  }, [vietqrParam, amountParam, stageParam]);

  const [createOpen, setCreateOpen] = useState(false);
  const [newAmount, setNewAmount] = useState('2500000');
  const [newOrderId, setNewOrderId] = useState('');
  const [newOrderInfo, setNewOrderInfo] = useState('');
  const [newProvider, setNewProvider] = useState('vietqr');
  const [newBankCode, setNewBankCode] = useState('VCB');
  const [createdQr, setCreatedQr] = useState<any>(null);
  const [busy, setBusy] = useState(false);
  const [gateways, setGateways] = useState<{ vnpay: boolean; momo: boolean } | null>(null);
  useEffect(() => { apiFetch<any>('/api/v1/payments/gateways').then(setGateways).catch(() => {}); }, []);
  const missing = gateways ? [!gateways.vnpay && 'VNPay', !gateways.momo && 'MoMo'].filter(Boolean).join(' và ') : '';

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

  const openDetail = (row: any) => {
    navigate(`/payments/${row.id}`);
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
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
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
    { key: 'txnRef', label: 'Mã GD', render: (r) => <span className="link-code">{r.txnRef}</span> },
    { key: 'orderId', label: 'Mã đơn', render: (r) => <span className="mono nowrap">{r.orderId}</span> },
    { key: 'provider', label: 'Kênh', render: (r) => fmtProvider(r.provider) },
    { key: 'bankCode', label: 'NH', render: (r) => r.bankCode || '—' },
    {
      key: 'orderInfo',
      label: 'Nội dung thanh toán',
      render: (r) => (
        <span style={{ display: 'inline-block', maxWidth: 165, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }} title={r.orderInfo}>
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
        <div className="row" onClick={(e) => e.stopPropagation()} onDoubleClick={(e) => e.stopPropagation()}>
          <button type="button" className="btn ghost xs" onClick={() => openDetail(r)}>Chi tiết</button>
          {(r.status === 'Pending' || r.status === 'Initiated' || r.status === 'Authorized') && (
            <button type="button" className="btn ok xs" disabled={busy} onClick={() => transition(r.id, 'capture')}>Capture</button>
          )}
        </div>
      ),
    },
  ];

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
      {missing && (
        <div className="gateway-notice" role="status">
          Cổng {missing} chưa cấu hình trên máy chủ, chưa thu tiền qua kênh này được. VietQR vẫn dùng bình thường.
        </div>
      )}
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
        onRowDoubleClick={openDetail}
        noRowDetail={true}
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
            {vietqrParam && (
              <button
                type="button"
                className="btn ghost sm"
                onClick={() => {
                  const next = new URLSearchParams(searchParams);
                  next.delete('vietqr');
                  next.delete('amount');
                  next.delete('stage');
                  setSearchParams(next);
                  setQ('');
                  setPayLinkModal(null);
                }}
              >
                PayLink: {vietqrParam} ✕
              </button>
            )}
          </>
        }
        actions={
          <button type="button" className="btn sm" onClick={() => { setCreatedQr(null); setCreateOpen(true); }}>
            + Tạo yêu cầu &amp; VietQR
          </button>
        }
      />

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
                      <option value="vnpay" disabled={gateways?.vnpay === false}>VNPay v2.1.0{gateways?.vnpay === false ? ' (chưa cấu hình)' : ''}</option>
                      <option value="momo" disabled={gateways?.momo === false}>Ví MoMo v2{gateways?.momo === false ? ' (chưa cấu hình)' : ''}</option>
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
                {createdQr?.id && (
                  <button
                    type="button"
                    className="btn ghost sm"
                    onClick={() => {
                      setCreateOpen(false);
                      navigate(`/payments/${createdQr.id}`);
                    }}
                  >
                    Mở trang Chi tiết GD →
                  </button>
                )}
                <button type="button" className="btn gray sm" onClick={() => setCreateOpen(false)}>Đóng</button>
                <button type="submit" className="btn sm" disabled={busy}>
                  {busy ? 'Đang khởi tạo...' : 'Tạo giao dịch & Mã QR'}
                </button>
              </div>
            </form>
          </div>
        </BackdropModal>
      )}
      {payLinkModal && (
        <BackdropModal onClose={() => setPayLinkModal(null)}>
          <div className="modal">
            <div className="modal-head">
              <h3>
                VietQR PayLink — {payLinkModal.payment.txnRef}
                {payLinkModal.stage ? ` (Nhắc nợ GĐ ${payLinkModal.stage})` : ''}
              </h3>
              <button type="button" className="btn gray xs" onClick={() => setPayLinkModal(null)}>Đóng</button>
            </div>
            <div className="modal-body">
              <div style={{ marginBottom: 10, fontSize: 13 }}>
                <div><strong>Nội dung:</strong> {payLinkModal.payment.orderInfo || payLinkModal.payment.orderId}</div>
                <div className="muted">
                  Số tiền cần thanh toán: <strong>{fmtMoney(payLinkModal.amount)}</strong>
                  {payLinkModal.amount !== payLinkModal.payment.amount && (
                    <> (Gốc {fmtMoney(payLinkModal.payment.amount)} + phí trễ hạn)</>
                  )}
                </div>
              </div>
              {payLinkModal.payment.vietQrPayload ? (
                <VietQrCard
                  payload={payLinkModal.payment.vietQrPayload}
                  txnRef={payLinkModal.payment.txnRef}
                  amount={payLinkModal.amount}
                  bankCode={payLinkModal.payment.bankCode}
                  mdrFee={payLinkModal.payment.platformFeeAmount}
                  vatFee={payLinkModal.payment.vatOnFeeAmount}
                  netAmount={payLinkModal.payment.netAmount}
                  onCopy={() => onFlash('Đã sao chép chuỗi VietQR EMVCo CRC16.', true)}
                />
              ) : (
                <div className="muted">Giao dịch này chưa có chuỗi VietQR EMVCo. Nhấn "Mở trang Chi tiết GD" để xem đầy đủ thông tin.</div>
              )}
            </div>
            <div className="modal-foot">
              <button
                type="button"
                className="btn ghost sm"
                onClick={() => {
                  const id = payLinkModal.payment.id;
                  setPayLinkModal(null);
                  navigate(`/payments/${id}`);
                }}
              >
                Mở trang Chi tiết GD →
              </button>
              <button type="button" className="btn gray sm" onClick={() => setPayLinkModal(null)}>Đóng</button>
            </div>
          </div>
        </BackdropModal>
      )}
    </>
  );
};
