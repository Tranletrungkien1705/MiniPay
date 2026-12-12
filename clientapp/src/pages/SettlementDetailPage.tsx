import React, { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, fmtProvider, statusBadgeInfo } from '../api/client';
import { useVinaPageExport } from '../vinacore-ui';

interface SettlementDetailPageProps {
  onFlash: (t: string, ok?: boolean) => void;
  refreshTick: number;
  onChanged: () => void;
}

type StlTab = 'waterfall' | 'payments' | 'payouts' | 'split_reserve' | 'ledger';

export const SettlementDetailPage: React.FC<SettlementDetailPageProps> = ({
  onFlash,
  refreshTick,
  onChanged,
}) => {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const [data, setData] = useState<any>(null);
  const [loading, setLoading] = useState(true);
  const [notFound, setNotFound] = useState(false);
  const [loadError, setLoadError] = useState('');
  const [activeTab, setActiveTab] = useState<StlTab>('waterfall');
  const [paySearch, setPaySearch] = useState('');
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    if (!id) return;
    setLoading(true);
    setNotFound(false);
    setLoadError('');
    try {
      const res = await apiFetch<any>(`/api/v1/settlements/${id}`);
      setData(res);
    } catch (e: any) {
      if (e?.status === 404) setNotFound(true);
      else setLoadError(e?.message || 'Máy chủ đang khởi động hoặc tạm thời gián đoạn. Vui lòng bấm Tải lại.');
      onFlash(e.message || 'Không thể tải chi tiết kỳ quyết toán.', false);
    } finally {
      setLoading(false);
    }
  }, [id, onFlash]);

  useEffect(() => {
    load();
  }, [load, refreshTick]);

  const batch = data?.batch;
  const payments: any[] = data?.payments || [];
  const payoutOrders: any[] = data?.payoutOrders || [];
  const splits: any[] = data?.splits || [];
  const reserves: any[] = data?.reserves || [];
  const ledger: any[] = data?.ledger || [];
  const auditLogs: any[] = data?.auditLogs || [];
  const payoutBankAccount = data?.payoutBankAccount || null;

  useVinaPageExport(
    {
      title: batch ? `Kỳ Quyết toán ${batch.settlementCode}` : 'Chi tiết Kỳ Quyết toán',
      onExportExcel: () => downloadBinary('/api/v1/settlements/export.xlsx', `minipay-quyet-toan-${batch?.settlementCode || id}.xlsx`),
      onExportPdf: () => downloadBinary('/api/v1/settlements/export.pdf', `minipay-quyet-toan-${batch?.settlementCode || id}.pdf`),
    },
    [batch?.settlementCode, id]
  );

  const runBatchAction = async (action: 'approve' | 'payout') => {
    if (!batch) return;
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/settlements/${batch.id}/${action}`, { method: 'POST' });
      onFlash(res.msg || 'Đã cập nhật kỳ quyết toán.', true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const releaseReserve = async (holdId: number) => {
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/escrow/reserves/${holdId}/release`, { method: 'POST' });
      onFlash(res.msg || 'Đã giải tỏa khoản ký quỹ về Available.', true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  if (loading && !batch) {
    return <div className="card" style={{ padding: 28, textAlign: 'center', color: '#64748b' }}>Đang tải chi tiết kỳ quyết toán #{id}...</div>;
  }

  if (loadError && !batch) {
    return (
      <div className="card" style={{ padding: 28 }}>
        <h3 style={{ marginTop: 0 }}>Tạm thời không tải được kỳ quyết toán #{id}</h3>
        <p className="muted">{loadError}</p>
        <div className="row" style={{ marginTop: 12 }}>
          <button type="button" className="btn sm" onClick={() => load()}>
            Thử tải lại
          </button>
          <button type="button" className="btn gray sm" onClick={() => navigate('/settlements')}>
            ← Quay lại danh sách Quyết toán
          </button>
        </div>
      </div>
    );
  }

  if (notFound || !batch) {
    return (
      <div className="card" style={{ padding: 28 }}>
        <h3 style={{ marginTop: 0 }}>Không tìm thấy kỳ quyết toán #{id}</h3>
        <p className="muted">Kỳ quyết toán không tồn tại hoặc không thuộc tổ chức (Merchant) hiện tại.</p>
        <button type="button" className="btn sm" onClick={() => navigate('/settlements')}>
          ← Quay lại danh sách Quyết toán
        </button>
      </div>
    );
  }

  const stInfo = statusBadgeInfo(batch.status);
  const gross = Number(batch.grossAmount || 0);
  const mdr = Number(batch.mdrFeeTotal || 0);
  const vat = Number(batch.vatTotal || 0);
  const refundDed = Number(batch.refundDeducted || 0);
  const cbDed = Number(batch.chargebackDeducted || 0);
  const resHeld = Number(batch.reserveHeld || 0);
  const resRel = Number(batch.reserveReleased || 0);
  const adj = Number(batch.adjustmentAmount || 0);
  const net = Number(batch.netPayoutAmount || 0);
  const baseDiv = Math.max(gross, 1);

  const waterfallRows = [
    { label: '1. Tổng doanh số thu hộ (Gross Volume)', amount: gross, sign: '+', color: '#00703c', pct: 100 },
    { label: '2. Trừ Phí xử lý MDR (Platform MDR Fee)', amount: -mdr, sign: '−', color: '#0284c7', pct: Math.min(100, (mdr / baseDiv) * 100) },
    { label: '3. Trừ Thuế GTGT trên phí (VAT 10%)', amount: -vat, sign: '−', color: '#0ea5e9', pct: Math.min(100, (vat / baseDiv) * 100) },
    { label: '4. Trừ Khấu trừ Hoàn tiền (Refund Deducted)', amount: -refundDed, sign: '−', color: '#d97706', pct: Math.min(100, (refundDed / baseDiv) * 100) },
    { label: '5. Trừ Khấu trừ Tranh chấp (Chargeback Deducted)', amount: -cbDed, sign: '−', color: '#dc2626', pct: Math.min(100, (cbDed / baseDiv) * 100) },
    { label: '6. Trừ Trích giữ Ký quỹ Dự phòng (Rolling Reserve Held)', amount: -resHeld, sign: '−', color: '#b45309', pct: Math.min(100, (resHeld / baseDiv) * 100) },
    { label: '7. Cộng Giải tỏa Ký quỹ Đáo hạn (Reserve Released)', amount: resRel, sign: '+', color: '#059669', pct: Math.min(100, (resRel / baseDiv) * 100) },
    { label: '8. Điều chỉnh kế toán (Adjustment Amount)', amount: adj, sign: adj >= 0 ? '+' : '−', color: '#64748b', pct: Math.min(100, (Math.abs(adj) / baseDiv) * 100) },
  ];

  const filteredPayments = paySearch.trim()
    ? payments.filter((p) =>
        `${p.txnRef} ${p.orderId} ${p.orderInfo} ${p.provider} ${p.bankCode}`.toLowerCase().includes(paySearch.trim().toLowerCase())
      )
    : payments;

  return (
    <div data-no-row-detail="true">
      <div className="detail-top-nav">
        <div className="detail-crumb">
          <button type="button" className="btn gray sm" onClick={() => navigate('/settlements')}>
            ← Quay lại
          </button>
          <span>/</span>
          <Link to="/settlements">Sổ cái &amp; chi trả cho đối tác</Link>
          <span>/</span>
          <strong className="mono">{batch.settlementCode}</strong>
        </div>
        <div className="row">
          {(batch.status === 'PendingReview' || batch.status === 'Open' || batch.status === 'CutOffLocked') && (
            <button type="button" className="btn ok sm" disabled={busy} onClick={() => runBatchAction('approve')}>
              Duyệt Kỳ Quyết toán
            </button>
          )}
          {batch.status === 'Approved' && (
            <button type="button" className="btn sm" disabled={busy} onClick={() => runBatchAction('payout')}>
              Giải ngân NAPAS 24/7
            </button>
          )}
        </div>
      </div>

      <div className="detail-hero">
        <div style={{ minWidth: 0, flex: '1 1 360px' }}>
          <h1 className="detail-hero-title">
            <span className="mono">{batch.settlementCode}</span>
            <span className={stInfo.cls}>{stInfo.label}</span>
            {batch.eInvoiceRef && <span className="badge info">HĐĐT: {batch.eInvoiceRef}</span>}
          </h1>
          <div className="detail-hero-meta">
            <span>Kỳ giao dịch: <strong>{fmtDate(batch.periodFrom)} → {fmtDate(batch.periodTo)}</strong></span>
            <span>·</span>
            <span>Cut-off: <strong>{fmtDate(batch.cutOffAt)}</strong></span>
            <span>·</span>
            <span>Số GD: <strong>{batch.txCount}</strong></span>
            <span>·</span>
            <span>Maker: <strong>{batch.makerUser}</strong></span>
            {batch.checkerUser && (
              <>
                <span>·</span>
                <span>Checker: <strong>{batch.checkerUser}</strong></span>
              </>
            )}
          </div>
        </div>
        {payoutBankAccount && (
          <div style={{ padding: '8px 12px', borderRadius: 10, background: '#f8fafc', border: '1px solid #e2e8f0', fontSize: 12.5 }}>
            <div className="muted">TK Thụ hưởng Quyết toán</div>
            <div><strong>{payoutBankAccount.bankCode}</strong> · <span className="mono">{payoutBankAccount.accountNumber}</span></div>
            <div className="muted">{payoutBankAccount.accountHolderName}</div>
          </div>
        )}
      </div>

      <div className="grid-4">
        <div className="kpi teal">
          <div className="kpi-lbl">Gross Volume</div>
          <div className="kpi-val">{fmtMoney(gross)}</div>
          <div className="kpi-sub">{batch.txCount} giao dịch thuộc kỳ</div>
        </div>
        <div className="kpi info">
          <div className="kpi-lbl">Phí MDR + VAT</div>
          <div className="kpi-val">{fmtMoney(mdr + vat)}</div>
          <div className="kpi-sub">MDR {fmtMoney(mdr)} · VAT {fmtMoney(vat)}</div>
        </div>
        <div className="kpi warn">
          <div className="kpi-lbl">Rolling Reserve</div>
          <div className="kpi-val">{fmtMoney(resHeld)}</div>
          <div className="kpi-sub">Giải tỏa trong kỳ: {fmtMoney(resRel)}</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Thực nhận (Net Payout)</div>
          <div className="kpi-val" style={{ color: '#059669' }}>{fmtMoney(net)}</div>
          <div className="kpi-sub">{batch.settledAt ? `Giải ngân: ${fmtDate(batch.settledAt)}` : 'Chờ giải ngân'}</div>
        </div>
      </div>

      <div className="detail-tabs" role="tablist">
        <button type="button" role="tab" aria-selected={activeTab === 'waterfall'} className={`detail-tab ${activeTab === 'waterfall' ? 'active' : ''}`} onClick={() => setActiveTab('waterfall')}>
          1. Waterfall Quyết toán (Gross → MDR → Reserve → Net)
        </button>
        <button type="button" role="tab" aria-selected={activeTab === 'payments'} className={`detail-tab ${activeTab === 'payments' ? 'active' : ''}`} onClick={() => setActiveTab('payments')}>
          2. Giao dịch thuộc kỳ <span className="detail-tab-cnt">{payments.length}</span>
        </button>
        <button type="button" role="tab" aria-selected={activeTab === 'payouts'} className={`detail-tab ${activeTab === 'payouts' ? 'active' : ''}`} onClick={() => setActiveTab('payouts')}>
          3. Lệnh Chi hộ NAPAS 24/7 &amp; 2FA QĐ2345 <span className="detail-tab-cnt">{payoutOrders.length}</span>
        </button>
        <button type="button" role="tab" aria-selected={activeTab === 'split_reserve'} className={`detail-tab ${activeTab === 'split_reserve' ? 'active' : ''}`} onClick={() => setActiveTab('split_reserve')}>
          4. Chia tiền Split &amp; Rolling Reserve <span className="detail-tab-cnt">{splits.length + reserves.length}</span>
        </button>
        <button type="button" role="tab" aria-selected={activeTab === 'ledger'} className={`detail-tab ${activeTab === 'ledger' ? 'active' : ''}`} onClick={() => setActiveTab('ledger')}>
          5. Sổ cái Kép &amp; Hóa đơn Phí <span className="detail-tab-cnt">{ledger.length}</span>
        </button>
      </div>

      {activeTab === 'waterfall' && (
        <>
          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Thác dòng tiền Quyết toán (Settlement Financial Waterfall)</h3>
              <span className="badge primary">Tỷ lệ Net / Gross: {gross > 0 ? ((net * 100) / gross).toFixed(2) : '0.00'}%</span>
            </div>
            <div className="waterfall-list">
              {waterfallRows.map((row) => (
                <div key={row.label} className="waterfall-row">
                  <div style={{ minWidth: 260, fontWeight: 600 }}>{row.label}</div>
                  <div className="wf-bar-wrap">
                    <div className="wf-bar-fill" style={{ width: `${Math.max(row.pct, row.amount !== 0 ? 2 : 0)}%`, background: row.color }} />
                  </div>
                  <div className="mono tnum" style={{ minWidth: 150, textAlign: 'right', fontWeight: 700, color: row.amount < 0 ? '#dc2626' : '#0f172a' }}>
                    {row.amount < 0 ? `− ${fmtMoney(Math.abs(row.amount))}` : row.amount > 0 ? `+ ${fmtMoney(row.amount)}` : fmtMoney(0)}
                  </div>
                </div>
              ))}
              <div className="waterfall-row total">
                <div style={{ fontSize: 15, color: '#00703c' }}>= SỐ TIỀN THỰC NHẬN GIẢI NGÂN (NET PAYOUT AMOUNT)</div>
                <div className="mono tnum" style={{ fontSize: 18, color: '#00703c' }}>{fmtMoney(net)}</div>
              </div>
            </div>
          </div>

          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Thông tin Phê duyệt &amp; Chu kỳ (SettlementBatch — 24 trường)</h3>
            </div>
            <div className="kv-grid">
              <div className="kv-item"><span className="kv-lbl">Mã Kỳ Quyết toán</span><span className="kv-val mono">{batch.settlementCode}</span></div>
              <div className="kv-item"><span className="kv-lbl">Trạng thái</span><span className="kv-val"><span className={stInfo.cls}>{stInfo.label}</span></span></div>
              <div className="kv-item"><span className="kv-lbl">Tổng số GD</span><span className="kv-val">{batch.txCount} giao dịch</span></div>
              <div className="kv-item"><span className="kv-lbl">Từ ngày (PeriodFrom)</span><span className="kv-val">{fmtDate(batch.periodFrom)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Đến ngày (PeriodTo)</span><span className="kv-val">{fmtDate(batch.periodTo)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Mốc Cut-off</span><span className="kv-val">{fmtDate(batch.cutOffAt)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Người lập (Maker)</span><span className="kv-val">{batch.makerUser}</span></div>
              <div className="kv-item"><span className="kv-lbl">Người duyệt (Checker)</span><span className="kv-val">{batch.checkerUser || 'Chưa duyệt'}</span></div>
              <div className="kv-item"><span className="kv-lbl">Số hóa đơn điện tử Phí (EInvoiceRef)</span><span className="kv-val mono">{batch.eInvoiceRef || 'Chưa phát hành'}</span></div>
              <div className="kv-item"><span className="kv-lbl">Ngày tạo kỳ</span><span className="kv-val">{fmtDate(batch.createdAt)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Thời điểm duyệt (ApprovedAt)</span><span className="kv-val">{fmtDate(batch.approvedAt)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Thời điểm giải ngân (SettledAt)</span><span className="kv-val">{fmtDate(batch.settledAt)}</span></div>
            </div>
          </div>
        </>
      )}

      {activeTab === 'payments' && (
        <div className="card" data-no-row-detail="true">
          <div className="card-header">
            <div className="row">
              <h3 className="card-title">Danh sách Giao dịch thuộc Kỳ Quyết toán ({filteredPayments.length})</h3>
              <input
                type="text"
                className="input"
                style={{ minWidth: 240 }}
                value={paySearch}
                onChange={(e) => setPaySearch(e.target.value)}
                placeholder="Lọc Mã GD, Mã đơn, Kênh..."
              />
            </div>
            <span className="muted">Nhấn vào dòng bất kỳ để mở Chi tiết Giao dịch</span>
          </div>
          <div className="table-wrap" data-no-row-detail="true">
            <table className="tbl">
              <thead>
                <tr>
                  <th>Mã GD</th>
                  <th>Mã đơn</th>
                  <th>Kênh / NH</th>
                  <th className="num">Gross</th>
                  <th className="num">MDR + VAT</th>
                  <th className="num">Net</th>
                  <th>Đối soát</th>
                  <th>Trạng thái</th>
                  <th>Thời gian</th>
                </tr>
              </thead>
              <tbody>
                {filteredPayments.length === 0 ? (
                  <tr><td colSpan={9} style={{ textAlign: 'center', padding: 24, color: '#64748b' }}>Chưa có giao dịch gắn với mã kỳ quyết toán này.</td></tr>
                ) : (
                  filteredPayments.map((p) => {
                    const st = statusBadgeInfo(p.status);
                    return (
                      <tr
                        key={p.id}
                        style={{ cursor: 'pointer' }}
                        onClick={() => navigate(`/payments/${p.id}`)}
                        onDoubleClick={() => navigate(`/payments/${p.id}`)}
                      >
                        <td><Link to={`/payments/${p.id}`} className="link-code" onClick={(e) => e.stopPropagation()}>{p.txnRef}</Link></td>
                        <td className="mono">{p.orderId}</td>
                        <td>{fmtProvider(p.provider)} · <strong>{p.bankCode || '—'}</strong></td>
                        <td className="num"><strong>{fmtMoney(p.amount)}</strong></td>
                        <td className="num muted">{fmtMoney((p.platformFeeAmount || 0) + (p.vatOnFeeAmount || 0))}</td>
                        <td className="num" style={{ color: '#059669', fontWeight: 700 }}>{fmtMoney(p.netAmount || p.amount)}</td>
                        <td>{p.isReconciled ? <span className="badge ok">Đã khớp</span> : <span className="badge warn">Chưa ĐS</span>}</td>
                        <td><span className={st.cls}>{st.label}</span></td>
                        <td className="nowrap muted">{fmtDate(p.paidAt || p.createdAt)}</td>
                      </tr>
                    );
                  })
                )}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {activeTab === 'payouts' && (
        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Lệnh Chi hộ NAPAS 24/7 &amp; Kiểm soát 2FA QĐ 2345/QĐ-NHNN ({payoutOrders.length})</h3>
            <span className="badge warn">Giao dịch ≥ 10.000.000 đ bắt buộc xác thực 2FA sinh trắc học</span>
          </div>
          <div className="table-wrap">
            <table className="tbl">
              <thead>
                <tr>
                  <th>Mã Lệnh Chi</th>
                  <th>Kênh / Loại</th>
                  <th>NH &amp; Số TK Nhận</th>
                  <th>Chủ tài khoản</th>
                  <th className="num">Số tiền Chi</th>
                  <th className="num">Phí lệnh</th>
                  <th>2FA QĐ2345</th>
                  <th>Trace NH</th>
                  <th>Maker / Checker</th>
                  <th>Trạng thái</th>
                </tr>
              </thead>
              <tbody>
                {payoutOrders.length === 0 ? (
                  <tr>
                    <td colSpan={10} style={{ textAlign: 'center', padding: 24, color: '#64748b' }}>
                      Chưa phát sinh lệnh chi hộ NAPAS 24/7 (cần duyệt &amp; giải ngân kỳ quyết toán).
                    </td>
                  </tr>
                ) : (
                  payoutOrders.map((po) => {
                    const st = statusBadgeInfo(po.status);
                    return (
                      <tr key={po.id}>
                        <td><span className="txn-code">{po.payoutCode}</span></td>
                        <td>
                          <span className="badge primary">{po.channel}</span>
                          <div className="muted" style={{ fontSize: 11, marginTop: 2 }}>{po.payoutType}</div>
                        </td>
                        <td>
                          <strong>{po.destBankCode}</strong> ({po.destBankBin})
                          <div className="mono">{po.destAccountNo}</div>
                        </td>
                        <td>{po.destAccountName}</td>
                        <td className="num"><strong>{fmtMoney(po.amount)}</strong></td>
                        <td className="num muted">{fmtMoney(po.feeAmount)}</td>
                        <td>
                          {po.requiresTwoFactor ? (
                            <span className="badge warn">Bắt buộc 2FA</span>
                          ) : (
                            <span className="badge ok">Miễn 2FA (&lt;10tr)</span>
                          )}
                        </td>
                        <td className="mono">{po.bankTraceNo || '—'}</td>
                        <td style={{ fontSize: 12 }}>
                          <div>M: {po.makerUser}</div>
                          <div className="muted">C: {po.checkerUser || '—'}</div>
                        </td>
                        <td><span className={st.cls}>{st.label}</span></td>
                      </tr>
                    );
                  })
                )}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {activeTab === 'split_reserve' && (
        <>
          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Lệnh Chia tiền Đa bên Marketplace (SplitDisbursement — {splits.length})</h3>
            </div>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr>
                    <th>Mã Lô Chia</th>
                    <th>Quy tắc</th>
                    <th>Nguồn</th>
                    <th className="num">Gross</th>
                    <th className="num">Merchant chính</th>
                    <th className="num">Đối tác phụ</th>
                    <th className="num">Phí sàn</th>
                    <th>Đối tác thụ hưởng</th>
                    <th>Trạng thái</th>
                  </tr>
                </thead>
                <tbody>
                  {splits.length === 0 ? (
                    <tr><td colSpan={9} style={{ textAlign: 'center', padding: 20, color: '#64748b' }}>Không có lệnh chia tiền đa bên gắn với kỳ quyết toán này.</td></tr>
                  ) : (
                    splits.map((sp) => (
                      <tr key={sp.id}>
                        <td><span className="txn-code">{sp.splitBatchCode}</span></td>
                        <td><span className="badge primary">{sp.ruleCode}</span></td>
                        <td className="mono">{sp.sourceRefCode}</td>
                        <td className="num">{fmtMoney(sp.grossAmount)}</td>
                        <td className="num" style={{ color: '#0f766e', fontWeight: 700 }}>{fmtMoney(sp.primaryMerchantAmount)}</td>
                        <td className="num"><strong>{fmtMoney(sp.partnerShareAmount)}</strong></td>
                        <td className="num muted">{fmtMoney(sp.platformFeeAmount)}</td>
                        <td>{sp.partnerName}</td>
                        <td><span className={`badge ${sp.status === 'Disbursed' ? 'ok' : 'warn'}`}>{sp.status}</span></td>
                      </tr>
                    ))
                  )}
                </tbody>
              </table>
            </div>
          </div>

          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Khoản Ký quỹ Dự phòng Rolling Reserve ({reserves.length})</h3>
            </div>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr>
                    <th>Mã Ký quỹ</th>
                    <th>Kỳ Quyết toán</th>
                    <th className="num">Số tiền giữ</th>
                    <th className="num">% Reserve</th>
                    <th>Ngày đáo hạn</th>
                    <th>Trạng thái</th>
                    <th>Thao tác</th>
                  </tr>
                </thead>
                <tbody>
                  {reserves.length === 0 ? (
                    <tr><td colSpan={7} style={{ textAlign: 'center', padding: 20, color: '#64748b' }}>Chưa phát sinh khoản ký quỹ Rolling Reserve cho kỳ này.</td></tr>
                  ) : (
                    reserves.map((r) => (
                      <tr key={r.id}>
                        <td><span className="txn-code">{r.holdCode}</span></td>
                        <td className="mono">{r.settlementBatchCode}</td>
                        <td className="num"><strong>{fmtMoney(r.holdAmount)}</strong></td>
                        <td className="num">{r.reservePercent}% ({r.holdDays}d)</td>
                        <td className="nowrap">{fmtDate(r.releaseDueAt)}</td>
                        <td>
                          <span className={`badge ${r.status === 'Released' ? 'ok' : r.status === 'Matured' ? 'err' : 'warn'}`}>
                            {r.status}
                          </span>
                        </td>
                        <td>
                          {r.status !== 'Released' ? (
                            <button type="button" className="btn ok xs" disabled={busy} onClick={() => releaseReserve(r.id)}>
                              Giải tỏa về Available
                            </button>
                          ) : (
                            <span className="muted">✓ {fmtDate(r.releasedAt)} ({r.releasedBy})</span>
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

      {activeTab === 'ledger' && (
        <>
          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Hóa đơn Điện tử Phí dịch vụ (TT78)</h3>
              <span className="badge info">{batch.eInvoiceRef || 'Dự thảo chờ phát hành'}</span>
            </div>
            <div className="kv-grid">
              <div className="kv-item"><span className="kv-lbl">Mã hóa đơn phí</span><span className="kv-val mono">{batch.eInvoiceRef || `INV-FEE-${batch.settlementCode}`}</span></div>
              <div className="kv-item"><span className="kv-lbl">Phí MDR trước thuế</span><span className="kv-val">{fmtMoney(mdr)}</span></div>
              <div className="kv-item"><span className="kv-lbl">Thuế VAT (10%) / Tổng hóa đơn phí</span><span className="kv-val">{fmtMoney(vat)} / <strong>{fmtMoney(mdr + vat)}</strong></span></div>
            </div>
          </div>

          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Bút toán Sổ cái Kép Kỳ Quyết toán ({ledger.length})</h3>
            </div>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr>
                    <th>Mã lô bút toán</th>
                    <th>Ngăn số dư / TK</th>
                    <th>Chiều</th>
                    <th className="num">Số tiền</th>
                    <th className="num">Số dư sau GD</th>
                    <th>Chứng từ</th>
                    <th>Diễn giải</th>
                    <th>Thời gian</th>
                  </tr>
                </thead>
                <tbody>
                  {ledger.length === 0 ? (
                    <tr><td colSpan={8} style={{ textAlign: 'center', padding: 20, color: '#64748b' }}>Chưa phát sinh bút toán sổ cái (ghi nhận khi giải ngân kỳ quyết toán).</td></tr>
                  ) : (
                    ledger.map((l) => (
                      <tr key={l.id}>
                        <td><span className="txn-code">{l.journalBatchId}</span></td>
                        <td>
                          <div><strong>{l.bucket}</strong></div>
                          <div className="mono muted" style={{ fontSize: 11 }}>{l.accountNo}</div>
                        </td>
                        <td><span className={`badge ${l.direction === 'Credit' ? 'ok' : 'warn'}`}>{l.direction}</span></td>
                        <td className="num"><strong>{fmtMoney(l.amount)}</strong></td>
                        <td className="num">{fmtMoney(l.balanceAfter)}</td>
                        <td className="txn-code">{l.refId}</td>
                        <td>{l.description}</td>
                        <td className="nowrap muted">{fmtDate(l.createdAt)}</td>
                      </tr>
                    ))
                  )}
                </tbody>
              </table>
            </div>
          </div>

          {auditLogs.length > 0 && (
            <div className="card">
              <div className="card-header">
                <h3 className="card-title">Lịch sử Kiểm toán Kỳ Quyết toán ({auditLogs.length})</h3>
              </div>
              <div className="table-wrap">
                <table className="tbl">
                  <thead>
                    <tr>
                      <th>Thời gian</th>
                      <th>Hành động</th>
                      <th>Người thực hiện</th>
                      <th>Chi tiết</th>
                    </tr>
                  </thead>
                  <tbody>
                    {auditLogs.map((a) => (
                      <tr key={a.id}>
                        <td className="nowrap muted">{fmtDate(a.createdAt)}</td>
                        <td><span className="badge info">{a.action}</span></td>
                        <td>{a.userEmail}</td>
                        <td>{a.detail}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}
        </>
      )}
    </div>
  );
};
