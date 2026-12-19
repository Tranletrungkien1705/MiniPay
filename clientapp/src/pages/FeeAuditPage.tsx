import React, { useCallback, useEffect, useRef, useState } from 'react';
import { apiFetch, downloadBinary, fmtDate, fmtMoney } from '../api/client';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';
import { useVinaPageExport } from '../vinacore-ui';

export const FeeAuditPage: React.FC<{ onFlash: (t: string, ok?: boolean) => void; refreshTick: number }> = ({
  onFlash,
  refreshTick,
}) => {
  const [summary, setSummary] = useState<any>({ totalAudited: 0, matchedCount: 0, overchargedCount: 0, totalVarianceVnd: 0 });
  const [itemsData, setItemsData] = useState<any>({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 });
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [q, setQ] = useState('');
  const [debouncedQ, setDebouncedQ] = useState('');
  const [status, setStatus] = useState('');
  const [loading, setLoading] = useState(false);
  const reqSeqRef = useRef(0);
  const mountedRef = useRef(true);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
      reqSeqRef.current += 1;
    };
  }, []);

  useEffect(() => {
    if (q === debouncedQ) return;
    const t = setTimeout(() => {
      setDebouncedQ(q);
      setPage(1);
    }, 220);
    return () => clearTimeout(t);
  }, [q, debouncedQ]);

  const load = useCallback(async () => {
    const reqId = ++reqSeqRef.current;
    setLoading(true);
    try {
      const sp = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      if (debouncedQ.trim()) sp.set('q', debouncedQ.trim());
      if (status) sp.set('status', status);
      const res = await apiFetch<any>(`/api/v1/fee-audit?${sp.toString()}`);
      if (!mountedRef.current || reqId !== reqSeqRef.current) return;
      setSummary(res.summary || {});
      setItemsData(res.items || { items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 });
    } catch (e: any) {
      if (!mountedRef.current || reqId !== reqSeqRef.current) return;
      onFlash(e.message, false);
    } finally {
      if (mountedRef.current && reqId === reqSeqRef.current) {
        setLoading(false);
      }
    }
  }, [page, pageSize, debouncedQ, status, onFlash]);

  useEffect(() => {
    load();
    return () => {
      reqSeqRef.current += 1;
    };
  }, [load, refreshTick]);

  const runAudit = async () => {
    try {
      const res = await apiFetch<any>('/api/v1/fee-audit/run', { method: 'POST' });
      onFlash(res.msg, true);
      await load();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const resolveVariance = async (id: number) => {
    try {
      const res = await apiFetch<any>(`/api/v1/fee-audit/${id}/resolve`, { method: 'POST' });
      onFlash(res.msg, true);
      await load();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const columns: ColumnDef<any>[] = [
    { key: 'auditCode', label: 'Mã Audit', render: (r) => <span className="txn-code">{r.auditCode}</span> },
    { key: 'paymentTxnRef', label: 'Mã GD', render: (r) => <span className="txn-code">{r.paymentTxnRef}</span> },
    { key: 'bankCode', label: 'NH', render: (r) => <strong>{r.bankCode}</strong> },
    { key: 'channelCode', label: 'Kênh', render: (r) => <span className="badge primary">{r.channelCode}</span> },
    { key: 'txAmount', label: 'Giá trị GD', align: 'right', render: (r) => fmtMoney(r.txAmount) },
    { key: 'expectedFeeVnd', label: 'Phí chuẩn MDR', align: 'right', render: (r) => fmtMoney(r.expectedFeeVnd) },
    { key: 'actualChargedFeeVnd', label: 'Phí NH thực thu', align: 'right', render: (r) => <strong>{fmtMoney(r.actualChargedFeeVnd)}</strong> },
    {
      key: 'varianceVnd',
      label: 'Chênh lệch',
      align: 'right',
      render: (r) => (
        <strong style={{ color: r.varianceVnd > 0 ? '#dc2626' : r.varianceVnd < 0 ? '#d97706' : '#059669' }}>
          {r.varianceVnd > 0 ? `+${fmtMoney(r.varianceVnd)}` : fmtMoney(r.varianceVnd)}
        </strong>
      ),
    },
    {
      key: 'auditStatus',
      label: 'Kết quả',
      render: (r) => (
        <span className={`badge ${r.auditStatus === 'Matched' || r.auditStatus === 'Resolved' ? 'ok' : r.auditStatus === 'Overcharged' ? 'err' : 'warn'}`}>
          {r.auditStatus}
        </span>
      ),
    },
    { key: 'auditedAt', label: 'Thời gian', render: (r) => <span className="nowrap muted">{fmtDate(r.auditedAt)}</span> },
    {
      key: 'actions',
      label: 'Xử lý',
      render: (r) =>
        r.auditStatus === 'Overcharged' || r.auditStatus === 'Undercharged' ? (
          <button type="button" className="btn ok xs" onClick={() => resolveVariance(r.id)}>Chốt truy thu</button>
        ) : (
          <span className="muted">✓ Chuẩn</span>
        ),
    },
  ];

  useVinaPageExport(
    {
      title: 'Kiểm toán Phí Ngân hàng & Chiết khấu Kênh (MDR)',
      onExportExcel: () => downloadBinary('/api/v1/fee-audit/export.xlsx', 'minipay-fee-audit.xlsx'),
      onExportPdf: () => downloadBinary('/api/v1/fee-audit/export.pdf', 'minipay-fee-audit.pdf'),
    },
    []
  );

  return (
    <>
      <div className="grid-4">
        <div className="kpi teal">
          <div className="kpi-lbl">Tổng GD Kiểm toán Phí</div>
          <div className="kpi-val">{summary.totalAudited || 0}</div>
          <div className="kpi-sub">Đối chiếu biểu phí MDR &amp; COGS</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Khớp Biểu phí Chuẩn</div>
          <div className="kpi-val">{summary.matchedCount || 0}</div>
          <div className="kpi-sub">0đ sai lệch phí ngân hàng</div>
        </div>
        <div className="kpi err">
          <div className="kpi-lbl">GD Bị Thu Thừa Phí</div>
          <div className="kpi-val">{summary.overchargedCount || 0}</div>
          <div className="kpi-sub">Vượt trần / tính sai công thức</div>
        </div>
        <div className="kpi warn">
          <div className="kpi-lbl">Tổng Chênh lệch Phí</div>
          <div className="kpi-val">{fmtMoney(summary.totalVarianceVnd)}</div>
          <div className="kpi-sub">Cần truy thu / đối soát lại NH</div>
        </div>
      </div>

      <DataTablePaged
        title="Kiểm toán Tự động Phí Ngân hàng & Chiết khấu Kênh (Automated Bank Fee Audit)"
        columns={columns}
        items={itemsData.items || []}
        totalCount={itemsData.totalCount || 0}
        page={page}
        pageSize={pageSize}
        totalPages={itemsData.totalPages || 1}
        loading={loading}
        search={q}
        onSearchChange={setQ}
        searchPlaceholder="Tìm mã Audit, mã GD, ngân hàng..."
        onPageChange={setPage}
        onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
        rowKey={(r) => r.id}
        filters={
          <>
            <select className="select" value={status} onChange={(e) => { setStatus(e.target.value); setPage(1); }}>
              <option value="">Tất cả kết quả</option>
              <option value="Matched">Matched</option>
              <option value="Overcharged">Overcharged (Thu thừa)</option>
              <option value="Undercharged">Undercharged</option>
              <option value="Resolved">Resolved (Đã xử lý)</option>
            </select>
            <button type="button" className="btn sm" onClick={runAudit}>Chạy Kiểm toán Phí Tự động</button>
          </>
        }
      />
    </>
  );
};
