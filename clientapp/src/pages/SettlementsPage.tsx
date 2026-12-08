import React, { useEffect, useState } from 'react';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, statusBadgeInfo } from '../api/client';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';

export const SettlementsPage: React.FC<{ onFlash: (t: string, ok?: boolean) => void; refreshTick: number; onChanged: () => void }> = ({
  onFlash,
  refreshTick,
  onChanged,
}) => {
  const [subTab, setSubTab] = useState<'batches' | 'payouts' | 'ledger'>('batches');
  const [batches, setBatches] = useState<any>({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 });
  const [payouts, setPayouts] = useState<any>({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 });
  const [ledger, setLedger] = useState<any>({ accounts: [], entries: { items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 } });
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [busy, setBusy] = useState(false);

  const load = async () => {
    try {
      if (subTab === 'batches') {
        setBatches(await apiFetch(`/api/v1/settlements?page=${page}&pageSize=${pageSize}`));
      } else if (subTab === 'payouts') {
        setPayouts(await apiFetch(`/api/v1/payouts?page=${page}&pageSize=${pageSize}`));
      } else {
        setLedger(await apiFetch(`/api/v1/ledger?page=${page}&pageSize=${pageSize}`));
      }
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  useEffect(() => {
    load();
  }, [subTab, page, pageSize, refreshTick]);

  const generateBatch = async () => {
    setBusy(true);
    try {
      const res = await apiFetch<any>('/api/v1/settlements/generate', { method: 'POST' });
      onFlash(res.msg, true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const batchAction = async (id: number, action: 'approve' | 'payout') => {
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/settlements/${id}/${action}`, { method: 'POST' });
      onFlash(res.msg, true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const batchCols: ColumnDef<any>[] = [
    { key: 'settlementCode', label: 'Mã Kỳ Quyết toán', render: (r) => <span className="txn-code">{r.settlementCode}</span> },
    { key: 'txCount', label: 'Số GD', align: 'right', render: (r) => r.txCount },
    { key: 'grossAmount', label: 'Gross Volume', align: 'right', render: (r) => fmtMoney(r.grossAmount) },
    { key: 'mdrFeeTotal', label: 'MDR + VAT', align: 'right', render: (r) => fmtMoney((r.mdrFeeTotal || 0) + (r.vatTotal || 0)) },
    { key: 'reserveHeld', label: 'Rolling Reserve', align: 'right', render: (r) => fmtMoney(r.reserveHeld) },
    { key: 'netPayoutAmount', label: 'Thực nhận (Net)', align: 'right', render: (r) => <strong style={{ color: '#0f766e' }}>{fmtMoney(r.netPayoutAmount)}</strong> },
    { key: 'status', label: 'Trạng thái', render: (r) => { const st = statusBadgeInfo(r.status); return <span className={st.cls}>{st.label}</span>; } },
    { key: 'createdAt', label: 'Ngày tạo', render: (r) => <span className="nowrap muted">{fmtDate(r.createdAt)}</span> },
    {
      key: 'actions',
      label: 'Phê duyệt & Chi hộ',
      render: (r) => (
        <div className="row">
          {(r.status === 'PendingReview' || r.status === 'Open') && (
            <button type="button" className="btn ok xs" disabled={busy} onClick={() => batchAction(r.id, 'approve')}>Duyệt QT</button>
          )}
          {r.status === 'Approved' && (
            <button type="button" className="btn xs" disabled={busy} onClick={() => batchAction(r.id, 'payout')}>Giải ngân 24/7</button>
          )}
          {r.status === 'Settled' && <span className="muted">✓ {fmtDate(r.settledAt)}</span>}
        </div>
      ),
    },
  ];

  const payoutCols: ColumnDef<any>[] = [
    { key: 'payoutCode', label: 'Mã Lệnh Chi', render: (r) => <span className="txn-code">{r.payoutCode}</span> },
    { key: 'payoutType', label: 'Loại', render: (r) => r.payoutType },
    { key: 'channel', label: 'Kênh', render: (r) => <span className="badge primary">{r.channel}</span> },
    { key: 'destBankCode', label: 'NH Nhận', render: (r) => <strong>{r.destBankCode}</strong> },
    { key: 'destAccountNo', label: 'Số TK Nhận', render: (r) => <span className="mono">{r.destAccountNo}</span> },
    { key: 'amount', label: 'Số tiền Chi', align: 'right', render: (r) => <strong>{fmtMoney(r.amount)}</strong> },
    { key: 'requiresTwoFactor', label: '2FA QĐ2345', render: (r) => r.requiresTwoFactor ? <span className="badge warn">Bắt buộc 2FA</span> : <span className="muted">Không</span> },
    { key: 'bankTraceNo', label: 'Trace NH', render: (r) => <span className="mono">{r.bankTraceNo || '—'}</span> },
    { key: 'status', label: 'Trạng thái', render: (r) => { const st = statusBadgeInfo(r.status); return <span className={st.cls}>{st.label}</span>; } },
  ];

  const ledgerCols: ColumnDef<any>[] = [
    { key: 'journalBatchId', label: 'Mã Lô Bút toán', render: (r) => <span className="txn-code">{r.journalBatchId}</span> },
    { key: 'direction', label: 'Ghi Nợ / Có', render: (r) => <span className={`badge ${r.direction === 'Credit' ? 'ok' : 'warn'}`}>{r.direction}</span> },
    { key: 'amount', label: 'Số tiền', align: 'right', render: (r) => <strong>{fmtMoney(r.amount)}</strong> },
    { key: 'balanceAfter', label: 'Số dư sau GD', align: 'right', render: (r) => fmtMoney(r.balanceAfter) },
    { key: 'refId', label: 'Chứng từ', render: (r) => <span className="txn-code">{r.refId}</span> },
    { key: 'description', label: 'Diễn giải Sổ cái', render: (r) => r.description },
    { key: 'createdAt', label: 'Thời gian', render: (r) => <span className="nowrap muted">{fmtDate(r.createdAt)}</span> },
  ];

  return (
    <>
      <div className="card" style={{ padding: '10px 16px' }}>
        <div className="row">
          <button type="button" className={`btn sm ${subTab === 'batches' ? '' : 'gray'}`} onClick={() => { setSubTab('batches'); setPage(1); }}>
            Kỳ Quyết toán T+N
          </button>
          <button type="button" className={`btn sm ${subTab === 'payouts' ? '' : 'gray'}`} onClick={() => { setSubTab('payouts'); setPage(1); }}>
            Lệnh Chi hộ NAPAS 24/7
          </button>
          <button type="button" className={`btn sm ${subTab === 'ledger' ? '' : 'gray'}`} onClick={() => { setSubTab('ledger'); setPage(1); }}>
            Sổ cái Kép (Double-Entry Ledger)
          </button>
          <div className="spacer" />
          <button type="button" className="btn ok sm" disabled={busy} onClick={generateBatch}>
            + Cut-off Tạo Kỳ Quyết toán Mới
          </button>
        </div>
      </div>

      {subTab === 'batches' && (
        <DataTablePaged
          title="Danh sách Kỳ Quyết toán T+N (Settlement Batches)"
          columns={batchCols}
          items={batches.items || []}
          totalCount={batches.totalCount || 0}
          page={page}
          pageSize={pageSize}
          totalPages={batches.totalPages || 1}
          onPageChange={setPage}
          onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
          rowKey={(r) => r.id}
          onExportExcel={() => downloadBinary('/api/v1/settlements/export.xlsx', 'minipay-quyet-toan.xlsx').catch((e) => onFlash(e.message, false))}
          onExportPdf={() => downloadBinary('/api/v1/settlements/export.pdf', 'minipay-quyet-toan.pdf').catch((e) => onFlash(e.message, false))}
        />
      )}

      {subTab === 'payouts' && (
        <DataTablePaged
          title="Lệnh Chi hộ Giải ngân (NAPAS 24/7 & CITAD)"
          columns={payoutCols}
          items={payouts.items || []}
          totalCount={payouts.totalCount || 0}
          page={page}
          pageSize={pageSize}
          totalPages={payouts.totalPages || 1}
          onPageChange={setPage}
          onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
          rowKey={(r) => r.id}
          onExportExcel={() => downloadBinary('/api/v1/payouts/export.xlsx', 'minipay-chi-ho.xlsx').catch((e) => onFlash(e.message, false))}
          onExportPdf={() => downloadBinary('/api/v1/payouts/export.pdf', 'minipay-chi-ho.pdf').catch((e) => onFlash(e.message, false))}
        />
      )}

      {subTab === 'ledger' && (
        <>
          <div className="grid-4">
            {(ledger.accounts || []).map((a: any) => (
              <div key={a.id} className="kpi teal">
                <div className="kpi-lbl">{a.bucket}</div>
                <div className="kpi-val">{fmtMoney(a.balance)}</div>
                <div className="kpi-sub mono">{a.accountNo}</div>
              </div>
            ))}
          </div>
          <DataTablePaged
            title="Nhật ký Bút toán Sổ cái Kép (Double-Entry Journal)"
            columns={ledgerCols}
            items={ledger.entries?.items || []}
            totalCount={ledger.entries?.totalCount || 0}
            page={page}
            pageSize={pageSize}
            totalPages={ledger.entries?.totalPages || 1}
            onPageChange={setPage}
            onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
            rowKey={(r) => r.id}
            onExportExcel={() => downloadBinary('/api/v1/ledger/export.xlsx', 'minipay-so-cai.xlsx').catch((e) => onFlash(e.message, false))}
            onExportPdf={() => downloadBinary('/api/v1/ledger/export.pdf', 'minipay-so-cai.pdf').catch((e) => onFlash(e.message, false))}
          />
        </>
      )}
    </>
  );
};
