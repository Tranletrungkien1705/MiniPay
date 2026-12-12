import React, { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, statusBadgeInfo } from '../api/client';
import { useVinaPageExport } from '../vinacore-ui';

interface ReconcileDetailPageProps {
  onFlash: (t: string, ok?: boolean) => void;
  refreshTick: number;
  onChanged: () => void;
}

const RESOLUTION_ACTIONS = [
  { value: 'FeeAdjustment', label: 'FeeAdjustment — Điều chỉnh chênh lệch phí NH' },
  { value: 'LinkPayment', label: 'LinkPayment — Ghép thủ công với giao dịch hệ thống' },
  { value: 'ManualReceipt', label: 'ManualReceipt — Ghi nhận phiếu thu ngoại lệ' },
  { value: 'SuspenseHold', label: 'SuspenseHold — Treo tài khoản chờ tra soát (Suspense)' },
];

export const ReconcileDetailPage: React.FC<ReconcileDetailPageProps> = ({
  onFlash,
  refreshTick,
  onChanged,
}) => {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const [batch, setBatch] = useState<any>(null);
  const [loading, setLoading] = useState(true);
  const [notFound, setNotFound] = useState(false);
  const [busy, setBusy] = useState(false);

  const [q, setQ] = useState('');
  const [matchFilter, setMatchFilter] = useState<'ALL' | 'Matched' | 'AmountMismatch' | 'NotFound'>('ALL');

  // Inline per-row exception resolution (ZERO window.prompt)
  const [resolvingRowId, setResolvingRowId] = useState<number | null>(null);
  const [resAction, setResAction] = useState('FeeAdjustment');
  const [resNote, setResNote] = useState('Đã đối chiếu chứng từ sao kê ngân hàng');

  const load = useCallback(async () => {
    if (!id) return;
    setLoading(true);
    setNotFound(false);
    try {
      const res = await apiFetch<any>(`/api/reconcile/batches/${id}`);
      setBatch(res);
    } catch (e: any) {
      if (e?.status === 404) setNotFound(true);
      onFlash(e.message || 'Không thể tải chi tiết đợt đối soát.', false);
    } finally {
      setLoading(false);
    }
  }, [id, onFlash]);

  useEffect(() => {
    load();
  }, [load, refreshTick]);

  useVinaPageExport(
    {
      title: batch ? `Đối soát Sao kê ${batch.batchCode}` : 'Chi tiết Đối soát Sao kê',
      onExportExcel: () => downloadBinary('/api/v1/reconcile/batches/export.xlsx', `minipay-doi-soat-${batch?.batchCode || id}.xlsx`),
      onExportPdf: () => downloadBinary('/api/v1/reconcile/batches/export.pdf', `minipay-doi-soat-${batch?.batchCode || id}.pdf`),
    },
    [batch?.batchCode, id]
  );

  const reRun = async () => {
    if (!batch) return;
    setBusy(true);
    try {
      await apiFetch(`/api/reconcile/batches/${batch.id}/re-run`, { method: 'POST' });
      onFlash('Đã chạy lại đối soát tự động toàn bộ sao kê.', true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const approveBatch = async () => {
    if (!batch) return;
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/reconcile/batches/${batch.id}/approve`, { method: 'POST' });
      onFlash(res.msg || 'Đã phê duyệt Maker-Checker đợt đối soát.', true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const submitResolve = async (detailId: number) => {
    if (!batch) return;
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/reconcile/batches/${batch.id}/details/${detailId}/resolve`, {
        method: 'POST',
        body: JSON.stringify({ resolutionAction: resAction, note: resNote.trim() || 'Đã xử lý sai lệch đối soát' }),
      });
      onFlash(res.msg || 'Đã xử lý sai lệch dòng sao kê.', true);
      setResolvingRowId(null);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  if (loading && !batch) {
    return <div className="card" style={{ padding: 28, textAlign: 'center', color: '#64748b' }}>Đang tải workbench đối soát #{id}...</div>;
  }

  if (notFound || !batch) {
    return (
      <div className="card" style={{ padding: 28 }}>
        <h3 style={{ marginTop: 0 }}>Không tìm thấy đợt đối soát #{id}</h3>
        <p className="muted">Đợt đối soát không tồn tại hoặc không thuộc tổ chức (Merchant) hiện tại.</p>
        <button type="button" className="btn sm" onClick={() => navigate('/reconcile')}>
          ← Quay lại danh sách Đối soát
        </button>
      </div>
    );
  }

  const details: any[] = batch.details || [];
  const total = Math.max(Number(batch.totalRecords || details.length), 1);
  const matched = Number(batch.matchedCount || 0);
  const mismatched = Number(batch.mismatchedCount || 0);
  const unmatched = Number(batch.unmatchedCount || 0);
  const pendingExceptions = mismatched + unmatched;
  const matchRate = Math.round((matched * 1000) / total) / 10;
  const varianceAmt = Number(batch.totalAmount || 0) - Number(batch.matchedAmount || 0);
  const stInfo = statusBadgeInfo(batch.status);

  const filteredDetails = details.filter((d) => {
    if (matchFilter !== 'ALL' && d.matchStatus !== matchFilter) return false;
    if (q.trim()) {
      const ql = q.trim().toLowerCase();
      const hay = `${d.bankTxnNo || ''} ${d.txnRef || ''} ${d.remark || ''} ${d.senderAccount || ''} ${d.discrepancyReason || ''}`.toLowerCase();
      if (!hay.includes(ql)) return false;
    }
    return true;
  });

  return (
    <div data-no-row-detail="true">
      <div className="detail-top-nav">
        <div className="detail-crumb">
          <button type="button" className="btn gray sm" onClick={() => navigate('/reconcile')}>
            ← Quay lại danh sách
          </button>
          <span>/</span>
          <Link to="/reconcile">Đối soát Sao kê NH</Link>
          <span>/</span>
          <strong className="mono">{batch.batchCode}</strong>
        </div>
        <div className="row">
          <button type="button" className="btn ghost sm" disabled={busy} onClick={reRun}>
            Chạy lại Đối soát (Re-run)
          </button>
          {!batch.approvedAt ? (
            <button
              type="button"
              className="btn ok sm"
              disabled={busy || pendingExceptions > 0}
              title={pendingExceptions > 0 ? `Cần xử lý hết ${pendingExceptions} dòng lệch trước khi phê duyệt Maker-Checker` : 'Phê duyệt Maker-Checker đợt đối soát'}
              onClick={approveBatch}
            >
              ✓ Phê duyệt Maker-Checker
            </button>
          ) : (
            <span className="badge ok">✓ Đã duyệt bởi {batch.approvedBy} ({fmtDate(batch.approvedAt)})</span>
          )}
        </div>
      </div>

      <div className="detail-hero">
        <div style={{ minWidth: 0, flex: '1 1 380px' }}>
          <h1 className="detail-hero-title">
            <span className="mono">{batch.batchCode}</span>
            <span className={stInfo.cls}>{stInfo.label}</span>
            <span className="badge primary">{batch.bankCode}</span>
            <span className="badge">{batch.sourceType || 'JSON'}</span>
          </h1>
          <div className="detail-hero-meta">
            <span>Số TK: <strong className="mono">{batch.accountNo || '—'}</strong></span>
            <span>·</span>
            <span>Ngày sao kê: <strong>{fmtDate(batch.statementDate).slice(0, 10)}</strong></span>
            <span>·</span>
            <span>Tạo lúc: <strong>{fmtDate(batch.createdAt)}</strong></span>
            {batch.fileName && (
              <>
                <span>·</span>
                <span>Tệp nguồn: <strong className="mono">{batch.fileName}</strong></span>
              </>
            )}
          </div>
          {batch.note && <div style={{ marginTop: 6, fontSize: 13, color: '#334155' }}>Ghi chú: {batch.note}</div>}
        </div>
      </div>

      <div className="grid-4">
        <div className="kpi teal">
          <div className="kpi-lbl">Tổng sao kê ngân hàng</div>
          <div className="kpi-val">{fmtMoney(batch.totalAmount)}</div>
          <div className="kpi-sub">{batch.totalRecords} dòng giao dịch</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Khớp chuẩn (Matched)</div>
          <div className="kpi-val" style={{ color: '#059669' }}>{matched} / {batch.totalRecords} ({matchRate}%)</div>
          <div className="kpi-sub">Giá trị khớp: {fmtMoney(batch.matchedAmount)}</div>
        </div>
        <div className="kpi warn">
          <div className="kpi-lbl">Lệch số tiền (Mismatch)</div>
          <div className="kpi-val" style={{ color: '#d97706' }}>{mismatched}</div>
          <div className="kpi-sub">Chênh lệch giá trị: {fmtMoney(varianceAmt)}</div>
        </div>
        <div className="kpi err">
          <div className="kpi-lbl">Chưa thấy trên hệ thống</div>
          <div className="kpi-val" style={{ color: '#dc2626' }}>{unmatched}</div>
          <div className="kpi-sub">{pendingExceptions === 0 ? 'Sẵn sàng duyệt Maker-Checker' : `Còn ${pendingExceptions} ngoại lệ cần xử lý`}</div>
        </div>
      </div>

      <div className="card" style={{ padding: '12px 16px' }}>
        <div className="row" style={{ justifyContent: 'space-between', marginBottom: 4 }}>
          <strong style={{ fontSize: 13 }}>Thanh tiến độ Đối chiếu 2 Chiều (Ngân hàng ↔ MiniPay)</strong>
          <span className="muted">
            Khớp: <strong>{matched}</strong> · Lệch tiền: <strong>{mismatched}</strong> · Chưa thấy: <strong>{unmatched}</strong>
          </span>
        </div>
        <div className="match-bar" aria-label="Tỷ lệ đối soát">
          <div className="match-seg-ok" style={{ width: `${(matched / total) * 100}%` }} />
          <div className="match-seg-warn" style={{ width: `${(mismatched / total) * 100}%` }} />
          <div className="match-seg-err" style={{ width: `${(unmatched / total) * 100}%` }} />
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <div className="row">
            <h3 className="card-title">Bàn làm việc Đối chiếu Sai lệch 2 Chiều ({filteredDetails.length}/{details.length})</h3>
            <input
              type="text"
              className="input"
              style={{ minWidth: 250 }}
              value={q}
              onChange={(e) => setQ(e.target.value)}
              placeholder="Tìm Mã GD NH, TxnRef, TK gửi, diễn giải..."
            />
          </div>
          <div className="row">
            <button type="button" className={`btn xs ${matchFilter === 'ALL' ? '' : 'gray'}`} onClick={() => setMatchFilter('ALL')}>
              Tất cả ({details.length})
            </button>
            <button type="button" className={`btn xs ${matchFilter === 'Matched' ? 'ok' : 'gray'}`} onClick={() => setMatchFilter('Matched')}>
              Khớp chuẩn ({matched})
            </button>
            <button type="button" className={`btn xs ${matchFilter === 'AmountMismatch' ? '' : 'gray'}`} onClick={() => setMatchFilter('AmountMismatch')}>
              Lệch tiền ({mismatched})
            </button>
            <button type="button" className={`btn xs ${matchFilter === 'NotFound' ? 'danger' : 'gray'}`} onClick={() => setMatchFilter('NotFound')}>
              Chưa thấy ({unmatched})
            </button>
          </div>
        </div>

        <div className="table-wrap" data-no-row-detail="true">
          <table className="tbl" style={{ fontSize: 12.2 }}>
            <thead>
              <tr>
                <th>Mã GD NH</th>
                <th>Nội dung &amp; TK gửi</th>
                <th className="num">Sao kê</th>
                <th>Hệ thống (GD)</th>
                <th className="num">Hệ thống</th>
                <th className="num">Lệch</th>
                <th>Kết quả</th>
                <th>Diễn giải &amp; Xử lý</th>
              </tr>
            </thead>
            <tbody>
              {filteredDetails.length === 0 ? (
                <tr>
                  <td colSpan={8} style={{ textAlign: 'center', padding: 24, color: '#64748b' }}>
                    Không có dòng sao kê nào khớp bộ lọc hiện tại.
                  </td>
                </tr>
              ) : (
                filteredDetails.map((d) => {
                  const st = statusBadgeInfo(d.matchStatus);
                  const diff = d.systemAmount !== null && d.systemAmount !== undefined ? Number(d.amount || 0) - Number(d.systemAmount || 0) : null;
                  const isEditing = resolvingRowId === d.id;
                  return (
                    <React.Fragment key={d.id}>
                      <tr>
                        <td>
                          <div className="txn-code">{d.bankTxnNo}</div>
                          <div className="muted" style={{ fontSize: 11 }}>{fmtDate(d.txnTime)}</div>
                        </td>
                        <td style={{ maxWidth: 220 }}>
                          <div style={{ fontSize: 12.5 }}>{d.remark || '—'}</div>
                          {d.senderAccount && <div className="mono muted" style={{ fontSize: 11 }}>TK gửi: {d.senderAccount}</div>}
                        </td>
                        <td className="num"><strong>{fmtMoney(d.amount)}</strong></td>
                        <td>
                          {d.paymentIntentId ? (
                            <Link to={`/payments/${d.paymentIntentId}`} className="link-code">
                              {d.txnRef || `GD #${d.paymentIntentId}`} →
                            </Link>
                          ) : (
                            <span className="mono muted">{d.txnRef || 'Chưa gắn GD'}</span>
                          )}
                        </td>
                        <td className="num">{d.systemAmount !== null && d.systemAmount !== undefined ? fmtMoney(d.systemAmount) : '—'}</td>
                        <td className="num" style={{ fontWeight: 700, color: diff && diff !== 0 ? '#dc2626' : '#059669' }}>
                          {diff === null ? '—' : diff === 0 ? '0 đ' : `${diff > 0 ? '+' : ''}${fmtMoney(diff)}`}
                        </td>
                        <td><span className={st.cls}>{st.label}</span></td>
                        <td>
                          <div style={{ fontSize: 12, marginBottom: 4 }}>{d.discrepancyReason}</div>
                          {d.matchStatus !== 'Matched' ? (
                            <button
                              type="button"
                              className="btn ok xs"
                              onClick={() => {
                                if (isEditing) {
                                  setResolvingRowId(null);
                                } else {
                                  setResolvingRowId(d.id);
                                  setResAction(d.matchStatus === 'NotFound' ? 'ManualReceipt' : 'FeeAdjustment');
                                  setResNote('Đã đối chiếu chứng từ sao kê ngân hàng');
                                }
                              }}
                            >
                              {isEditing ? 'Đóng form' : 'Xử lý lệch'}
                            </button>
                          ) : d.resolutionAction ? (
                            <div className="muted" style={{ fontSize: 11 }}>
                              ✓ {d.resolutionAction} · {d.resolvedBy} ({fmtDate(d.resolvedAt)})
                            </div>
                          ) : null}
                        </td>
                      </tr>
                      {isEditing && (
                        <tr className="inline-resolve-row">
                          <td colSpan={8}>
                            <div className="form-grid" style={{ alignItems: 'end', gap: 10 }}>
                              <div className="field">
                                <label>Hành động xử lý ngoại lệ ({d.bankTxnNo})</label>
                                <select className="select" value={resAction} onChange={(e) => setResAction(e.target.value)}>
                                  {RESOLUTION_ACTIONS.map((a) => (
                                    <option key={a.value} value={a.value}>{a.label}</option>
                                  ))}
                                </select>
                              </div>
                              <div className="field">
                                <label>Diễn giải kế toán *</label>
                                <input
                                  type="text"
                                  className="input"
                                  value={resNote}
                                  onChange={(e) => setResNote(e.target.value)}
                                  placeholder="Nhập lý do điều chỉnh / chứng từ đối chiếu..."
                                />
                              </div>
                              <div className="field full" style={{ flexDirection: 'row', justifyContent: 'flex-end', gap: 8 }}>
                                <button type="button" className="btn gray xs" onClick={() => setResolvingRowId(null)}>
                                  Hủy
                                </button>
                                <button type="button" className="btn ok xs" disabled={busy} onClick={() => submitResolve(d.id)}>
                                  {busy ? 'Đang xử lý...' : 'Xác nhận Xử lý Sai lệch'}
                                </button>
                              </div>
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
    </div>
  );
};
