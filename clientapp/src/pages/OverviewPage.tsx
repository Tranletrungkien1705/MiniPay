import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { apiFetch, exportCurrentTable, fmtDate, fmtMoney, fmtProvider, statusBadgeInfo } from '../api/client';
import { useVinaPageExport, VinaFlowBackground, VinaMarquee, VinaWorkflowMap, VinaWorkflowStep } from '../vinacore-ui';
import { VinaScene } from '../scene/VinaScene';

interface OverviewPageProps {
  authenticated: boolean;
  sessionLoaded: boolean;
  onFlash: (t: string, ok?: boolean) => void;
  refreshTick: number;
}

// Each source loads and fails on its own, so one slow or broken API never blanks the page.
const SOURCES: Record<string, string> = {
  settlement: '/api/spa/settlement',
  summary: '/api/reconcile/summary',
  payments: '/api/v1/payments?page=1&pageSize=15',
  bi: '/api/v1/reports/bi',
  wf: '/api/v1/workflow-summary',
};

const Load: React.FC<{ ready: boolean; failed?: boolean; height: number; onRetry: () => void; children: React.ReactNode }> = ({ ready, failed, height, onRetry, children }) => (
  <>
    {failed && (
      <p className="ov-failed" role="alert">
        {ready ? 'Chưa cập nhật được, đang hiện số liệu cũ.' : 'Không tải được phần này.'}{' '}
        <button type="button" className="ov-link" onClick={onRetry}>Thử lại</button>
      </p>
    )}
    {ready ? children : !failed && <div className="vc-skel" style={{ height }} role="status" aria-label="Đang tải" />}
  </>
);

export const OverviewPage: React.FC<OverviewPageProps> = ({ authenticated, sessionLoaded, onFlash, refreshTick }) => {
  const navigate = useNavigate();
  const [data, setData] = useState<Record<string, any>>({});
  const [failed, setFailed] = useState<Record<string, boolean>>({});
  const [authRequired, setAuthRequired] = useState(false);
  const { settlement, summary, bi, wf } = data;
  const payments: any[] = useMemo(() => data.payments?.items || [], [data.payments]);

  const load = useCallback((key: string) => {
    apiFetch<any>(SOURCES[key])
      .then((v) => {
        setData((d) => ({ ...d, [key]: v }));
        setFailed((f) => ({ ...f, [key]: false }));
      })
      .catch((e: any) => {
        if (e?.status === 401) setAuthRequired(true);
        else setFailed((f) => ({ ...f, [key]: true }));
      });
  }, []);

  useEffect(() => {
    if (!sessionLoaded) return;
    setAuthRequired(!authenticated);
    if (authenticated) Object.keys(SOURCES).forEach(load);
  }, [authenticated, sessionLoaded, refreshTick, load]);

  const workflowSteps: VinaWorkflowStep[] = useMemo(() => {
    const pendingPay = wf?.pendingPaymentsCount ?? settlement?.pendingCount ?? 0;
    const riskCount = (wf?.pendingRefundsCount ?? 0) + (wf?.openChargebacksCount ?? 0);
    const pendingStl = wf?.pendingSettlementsCount ?? 0;
    const unmatched = wf?.unmatchedBankCount ?? 0;
    return [
      {
        id: 'b1', stepNo: 1, phase: 'input',
        title: 'Hồ sơ Merchant KYB & Cấu hình Kênh',
        subtitle: 'Duyệt KYB, MCC, hạn mức Pay-in/Payout, biểu phí MDR & kênh VietQR/VNPay/MoMo.',
        role: 'Vận hành',
        count: wf ? `${wf.merchantsCount} MC · ${wf.activeChannelsCount} kênh` : 'KYB',
        to: '/masters/merchants',
      },
      {
        id: 'b2', stepNo: 2, phase: 'input',
        title: 'Khởi tạo Giao dịch & Mã VietQR NAPAS',
        subtitle: 'Tạo PaymentIntent với Idempotency-Key và sinh QR EMVCo CRC16 NAPAS 24/7.',
        role: 'Merchant',
        count: wf ? wf.totalPaymentsCount : '—',
        countLabel: 'giao dịch',
        to: '/payments',
      },
      {
        id: 'b3', stepNo: 3, phase: 'process',
        title: 'Xác nhận Thanh toán & QueryDR',
        subtitle: 'Xác thực IPN webhook chữ ký HMAC, chạy QueryDR kiểm tra & capture tiền về Escrow.',
        role: 'Hệ thống',
        count: pendingPay,
        countLabel: pendingPay > 0 ? 'chờ xác nhận' : 'hoàn tất',
        pendingCount: pendingPay > 0 ? pendingPay : undefined,
        status: pendingPay > 0 ? 'warn' : 'ok',
        to: '/payments?status=Pending',
        passLabel: 'Sổ cái Escrow',
        passRoute: '/settlements?tab=ledger',
        failLabel: 'DLQ Webhook',
        failRoute: '/webhook-dlq',
      },
      {
        id: 'b4', stepNo: 4, phase: 'finance',
        title: 'Hạch toán Sổ cái Kép Escrow & Phí MDR',
        subtitle: 'Ghi nhận 2 chiều Nợ/Có tách Escrow, Khả dụng, Reserve & kiểm toán phí MDR.',
        role: 'Kế toán',
        count: unmatched,
        countLabel: unmatched > 0 ? 'dòng lệch NH' : 'khớp MDR',
        pendingCount: unmatched > 0 ? unmatched : undefined,
        status: unmatched > 0 ? 'warn' : 'ok',
        to: '/settlements?tab=ledger',
        passLabel: 'Quyết toán T+N',
        passRoute: '/settlements?tab=batches',
        failLabel: 'Kiểm toán MDR',
        failRoute: '/fee-audit',
      },
      {
        id: 'b5', stepNo: 5, phase: 'approve',
        title: 'Xử lý Hoàn tiền & Tranh chấp Chargeback',
        subtitle: 'Duyệt Refund 2 cấp, nộp Evidence Pack kháng cáo Chargeback & giữ DisputeHold.',
        role: 'Rủi ro',
        count: riskCount,
        countLabel: riskCount > 0 ? 'hồ sơ mở' : 'an toàn',
        pendingCount: riskCount,
        status: riskCount > 0 ? 'danger' : 'ok',
        to: '/refunds',
        passLabel: 'Chi trả Payout',
        passRoute: '/settlements?tab=batches',
        failLabel: 'Kháng cáo Chargeback',
        failRoute: '/chargebacks',
      },
      {
        id: 'b6', stepNo: 6, phase: 'finance',
        title: 'Quyết toán & Chi trả Split Payout T+N',
        subtitle: 'Cut-off lô quyết toán T+N, duyệt 2FA QĐ2345 & giải ngân Split Payout NAPAS 24/7.',
        role: 'Ngân hàng',
        count: pendingStl,
        countLabel: pendingStl > 0 ? 'lô chờ chi' : 'đã chi trả',
        pendingCount: pendingStl > 0 ? pendingStl : undefined,
        status: pendingStl > 0 ? 'warn' : 'ok',
        to: '/settlements?tab=batches',
        passLabel: 'Báo cáo Escrow TT40',
        passRoute: '/bi-reports',
        failLabel: 'Đối soát Sao kê NH',
        failRoute: '/reconcile',
      },
      {
        id: 'b7', stepNo: 7, phase: 'done',
        title: 'Cân đối Escrow TT40 & Báo cáo Take Rate',
        subtitle: 'Đối chiếu phương trình Escrow Thông tư 40/2024, Take Rate % & sức khỏe kênh BI.',
        role: 'Quản lý',
        count: wf ? `${wf.takeRatePct}%` : (bi ? `${bi.successRatePercent}%` : 'TT40'),
        countLabel: wf ? 'Take Rate' : 'cân đối',
        status: 'ok',
        to: '/bi-reports',
      },
    ];
  }, [wf, settlement, bi]);

  useVinaPageExport(
    !authRequired
      ? {
          title: 'Tổng quan Cổng Thanh toán & Cân đối Escrow TT40',
          onExportExcel: () => {
            const rows = payments.map((p: any) => [
              p.txnRef || '',
              p.orderId || '',
              fmtProvider(p.provider),
              p.bankCode || '—',
              p.orderInfo || '',
              Number(p.amount || 0),
              Number((p.platformFeeAmount || 0) + (p.vatOnFeeAmount || 0)),
              statusBadgeInfo(p.status).label,
              fmtDate(p.createdAt),
            ]);
            return exportCurrentTable(
              'xlsx',
              'Tổng quan Cổng Thanh toán & Cân đối Escrow TT40',
              ['Mã GD', 'Mã đơn', 'Kênh', 'Ngân hàng', 'Nội dung', 'Số tiền (VND)', 'Phí MDR + VAT (VND)', 'Trạng thái', 'Thời gian'],
              rows,
              'minipay-tong-quan-escrow-tt40'
            );
          },
          onExportPdf: () => {
            const rows = payments.map((p: any) => [
              p.txnRef || '',
              p.orderId || '',
              fmtProvider(p.provider),
              p.bankCode || '—',
              p.orderInfo || '',
              fmtMoney(p.amount),
              fmtMoney((p.platformFeeAmount || 0) + (p.vatOnFeeAmount || 0)),
              statusBadgeInfo(p.status).label,
              fmtDate(p.createdAt),
            ]);
            return exportCurrentTable(
              'pdf',
              'Tổng quan Cổng Thanh toán & Cân đối Escrow TT40',
              ['Mã GD', 'Mã đơn', 'Kênh', 'NH', 'Nội dung', 'Số tiền', 'Phí MDR', 'Trạng thái', 'Thời gian'],
              rows,
              'minipay-tong-quan-escrow-tt40'
            );
          },
        }
      : null,
    [authRequired, payments]
  );

  if (authRequired) {
    return (
      <>
        <VinaWorkflowMap
          title="Chu trình Cổng Thanh toán & Quyết toán Escrow TT40 (7 Bước)"
          subtitle="Đăng nhập ở góc trên bên phải để tải số liệu trực tiếp và thao tác từng bước trong luồng nghiệp vụ."
          steps={workflowSteps}
          activeStepId="b1"
          onSelectStep={(step) => {
          const target = step?.route || step?.to;
          if (target) navigate(target);
        }}
        />
        <div className="card">
          <h3 className="card-title">Yêu cầu xác thực phiên làm việc</h3>
          <p className="muted" style={{ marginTop: 8 }}>
            Vui lòng bấm nút <strong>Đăng nhập</strong> ở góc trên bên phải để xem dữ liệu giao dịch thanh toán, đối soát ngân hàng và báo cáo tài chính.
          </p>
        </div>
      </>
    );
  }

  const channels: any[] = bi?.channelBreakdown || [];
  const maxChannelGross = Math.max(1, ...channels.map((c) => c.grossVolume || 0));
  const parts = [
    { name: 'Merchant rút được ngay', value: bi?.availableBalance || 0, color: '#00804a' },
    { name: 'Chờ đối soát với ngân hàng', value: bi?.pendingBalance || 0, color: '#e09a2b' },
    { name: 'Đang chuyển cho merchant', value: bi?.payoutInTransitBalance || 0, color: '#2f7fc4' },
    { name: 'Giữ lại vì tranh chấp, hoàn tiền', value: (bi?.disputeHoldBalance || 0) + (bi?.refundHoldBalance || 0), color: '#d4694a' },
    { name: 'Ký quỹ dự phòng 30 ngày', value: bi?.reserveBalance || 0, color: '#7a63c7' },
  ].filter((p) => p.value !== 0);
  const stacks = parts.filter((p) => p.value > 0);
  const variance = (bi?.escrowBalance || 0) - parts.reduce((n, p) => n + p.value, 0);
  const share = (v: number) => `${((v / Math.max(1, bi?.escrowBalance || 0)) * 100).toLocaleString('vi-VN', { maximumFractionDigits: 1 })}%`;
  const todos = wf
    ? [
        { n: wf.pendingRefundsCount, label: 'yêu cầu hoàn tiền chờ duyệt', to: '/refunds' },
        { n: wf.openChargebacksCount, label: 'khiếu nại đang mở', to: '/chargebacks' },
        { n: wf.unmatchedBankCount, label: 'dòng sao kê chưa khớp', to: '/reconcile' },
        { n: wf.pendingPaymentsCount, label: 'giao dịch chờ thanh toán', to: '/payments?status=Pending' },
        { n: wf.pendingSettlementsCount, label: 'lô quyết toán chờ chi trả', to: '/settlements?tab=batches' },
      ].filter((t) => t.n > 0)
    : [];

  return (
    <div className="ov" data-dash="cau-chuyen">
      <VinaFlowBackground className="ov-flow" />
      <div className="ov-ticker">
        <VinaMarquee label="Giao dịch vừa phát sinh" items={payments.slice(0, 8).map((p: any) => `${p.txnRef} · ${fmtMoney(p.amount)} · ${statusBadgeInfo(p.status).label}`)} />
        <div className="vm-led" />
      </div>
      <section className="ov-top">
        <div>
          <h2 className="ov-lead">Tổng tiền đã thu</h2>
          <Load ready={!!bi} failed={failed.bi} height={150} onRetry={() => load('bi')}>
            <p className="ov-hero-number">{fmtMoney(bi?.grossVolume)}</p>
            <p className="ov-story">
              {`Từ ${bi?.paidTxCount} giao dịch. Trừ phí ${fmtMoney(bi?.totalMdrAndVat)} và hoàn tiền ${fmtMoney(bi?.refundedTotal)}, còn lại:`}{' '}
              <strong>{fmtMoney(bi?.netSettledAfterFee)}</strong>
            </p>
          </Load>
          {settlement?.pendingCount > 0 && (
            <p className="ov-story">{`Đang chờ thêm ${fmtMoney(settlement.pendingAmount)} từ ${settlement.pendingCount} giao dịch.`}</p>
          )}
        </div>
        <VinaScene
          className="ov-vault"
          label="Các khoản tiền trong tài khoản đảm bảo"
          load={() => import('../scene/vault.js')}
          data={stacks}
          items={stacks.map((p) => ({ label: p.name, note: `${fmtMoney(p.value)} (${share(p.value)})` }))}
          onPick={() => navigate('/settlements?tab=escrow')}
        />
        <div className="ov-wide">
          <h2 className="ov-lead">Việc cần xử lý</h2>
          <Load ready={!!wf} failed={failed.wf} height={64} onRetry={() => load('wf')}>
            {todos.length === 0 && <p className="ov-story">Không còn việc nào đang chờ.</p>}
            <ul className="ov-todo">
              {todos.map((t) => (
                <li key={t.to}>
                  <Link to={t.to}>
                    <strong>{t.n}</strong>
                    <span>{t.label}</span>

                  </Link>
                </li>
              ))}
            </ul>
          </Load>
        </div>
      </section>

      <section className="vm-reveal">
        <header className="ov-head">
          <h2>Tiền trong tài khoản đảm bảo</h2>
          <Link to="/settlements?tab=escrow" className="ov-link">Kiểm kê</Link>
        </header>
        <Load ready={!!bi} failed={failed.bi} height={300} onRetry={() => load('bi')}>
          <div className="ov-split" aria-hidden="true">
            {parts.filter((p) => p.value > 0).map((p) => (
              <span key={p.name} title={`${p.name}: ${fmtMoney(p.value)} (${share(p.value)})`} style={{ flexGrow: p.value, background: p.color }} />
            ))}
            {variance > 0 && <span title={`Chưa rõ khoản nào: ${fmtMoney(variance)}`} style={{ flexGrow: variance, background: '#c9d1ce' }} />}
          </div>
          <div className="ov-escrow">
            <div>
              <p className="ov-figure">{fmtMoney(bi?.escrowBalance)}</p>
              <p className="ov-story">
                {variance === 0
                  ? 'Mọi khoản đều khớp với sổ cái.'
                  : 'Tổng các khoản chưa bằng số dư tài khoản. Cần kiểm kê phần lệch.'}
              </p>
            </div>
            <table className="ov-table">
              <thead className="ov-sr"><tr><th>Khoản</th><th>Số tiền</th><th>Tỷ trọng</th></tr></thead>
              <tbody>
                {parts.map((p) => (
                  <tr key={p.name}>
                    <td><i style={{ background: p.color }} />{p.name}</td>
                    <td className="n">{fmtMoney(p.value)}</td>
                    <td className="n soft">{share(p.value)}</td>
                  </tr>
                ))}
                {variance !== 0 && (
                  <tr className="warn">
                    <td><i style={{ background: '#c9d1ce' }} />Lệch, chưa rõ thuộc khoản nào</td>
                    <td className="n">{fmtMoney(variance)}</td>
                    <td className="n">{share(variance)}</td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        </Load>
      </section>

      <div className="ov-pair vm-reveal">
        <section>
          <header className="ov-head">
            <h2>Doanh số theo kênh</h2>
            <Link to="/bi-reports" className="ov-link">Báo cáo</Link>
          </header>
          <Load ready={!!bi} failed={failed.bi} height={300} onRetry={() => load('bi')}>
            <table className="ov-table">
              <thead><tr><th>Kênh</th><th className="n">Đã thu</th><th className="n">Thành công</th></tr></thead>
              <tbody>
                {channels.slice(0, 5).map((ch) => (
                  <tr key={ch.label}>
                    <td>
                      {ch.label}
                      <span className="ov-bar"><span style={{ width: `${(ch.grossVolume / maxChannelGross) * 100}%` }} /></span>
                    </td>
                    <td className="n">{fmtMoney(ch.grossVolume)}</td>
                    <td className="n soft">{ch.successCount}/{ch.totalCount}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </Load>
        </section>

        <section>
          <header className="ov-head">
            <h2>Đối soát sao kê ngân hàng</h2>
            <Link to="/reconcile" className="ov-link">Mở đối soát</Link>
          </header>
          <Load ready={!!summary} failed={failed.summary} height={300} onRetry={() => load('summary')}>
            <table className="ov-table">
              <thead><tr><th>Đợt</th><th className="n">Dòng khớp</th><th>Kết quả</th></tr></thead>
              <tbody>
                {(summary?.recentBatches || []).slice(0, 5).map((b: any) => (
                  <tr key={b.id}>
                    <td>{b.BankCode ?? b.bankCode}<small>{b.batchCode}</small></td>
                    <td className="n">{b.matchedCount}/{b.totalRecords}</td>
                    <td className="soft">{statusBadgeInfo(b.status).label}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p className="ov-note">{`Tổng cộng ${summary?.matchedCount}/${summary?.totalRecords} dòng đã khớp (${Number(summary?.matchRatePercent || 0).toLocaleString('vi-VN')}%).`}</p>
          </Load>
        </section>
      </div>

      <section>
        <header className="ov-head">
          <h2>Giao dịch gần nhất</h2>
          <Link to="/payments" className="ov-link">Xem tất cả</Link>
        </header>
        <Load ready={!!data.payments} failed={failed.payments} height={520} onRetry={() => load('payments')}>
          <div className="ov-scroll">
            <table className="ov-table">
              <thead><tr><th>Nội dung</th><th>Kênh</th><th>Thời gian</th><th>Trạng thái</th><th className="n">Số tiền</th></tr></thead>
              <tbody>
                {payments.slice(0, 8).map((p: any) => (
                  <tr key={p.id}>
                    <td>{p.orderInfo || p.orderId}<small>{p.txnRef}</small></td>
                    <td>{fmtProvider(p.provider)}{p.bankCode ? ` · ${p.bankCode}` : ''}</td>
                    <td className="soft">{fmtDate(p.createdAt).replace(/^(\d{4})-(\d\d)-(\d\d)/, '$3/$2/$1')}</td>
                    <td><span className={statusBadgeInfo(p.status).cls}>{statusBadgeInfo(p.status).label}</span></td>
                    <td className="n">{fmtMoney(p.amount)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Load>
      </section>

      <VinaWorkflowMap
        title="Quy trình thanh toán và quyết toán (7 bước)"
        subtitle="Bấm một bước để xem chi tiết và mở đúng màn hình cần làm."
        steps={workflowSteps}
        activeStepId={(wf?.pendingRefundsCount || 0) + (wf?.openChargebacksCount || 0) > 0 ? 'b5' : 'b4'}
        onSelectStep={(step) => {
          const target = step?.route || step?.to;
          if (target) navigate(target);
        }}
      />
    </div>
  );
};
