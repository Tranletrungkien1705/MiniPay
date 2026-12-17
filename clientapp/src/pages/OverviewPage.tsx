import React, { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { apiFetch, exportCurrentTable, fmtDate, fmtMoney, fmtProvider, statusBadgeInfo } from '../api/client';
import { useVinaPageExport, VinaWorkflowMap, VinaWorkflowStep } from '../vinacore-ui';

interface OverviewPageProps {
  authenticated: boolean;
  sessionLoaded: boolean;
  onFlash: (t: string, ok?: boolean) => void;
  refreshTick: number;
}

export const OverviewPage: React.FC<OverviewPageProps> = ({ authenticated, sessionLoaded, onFlash, refreshTick }) => {
  const navigate = useNavigate();
  const [settlement, setSettlement] = useState<any>(null);
  const [summary, setSummary] = useState<any>(null);
  const [payments, setPayments] = useState<any[]>([]);
  const [bi, setBi] = useState<any>(null);
  const [wf, setWf] = useState<any>(null);
  const [authRequired, setAuthRequired] = useState(false);

  useEffect(() => {
    if (!sessionLoaded) return;
    if (!authenticated) {
      setAuthRequired(true);
      return;
    }
    let active = true;
    (async () => {
      try {
        const [stl, sum, payRes, biRes, wfRes] = await Promise.all([
          apiFetch<any>('/api/spa/settlement'),
          apiFetch<any>('/api/reconcile/summary'),
          apiFetch<any>('/api/v1/payments?page=1&pageSize=15'),
          apiFetch<any>('/api/v1/reports/bi'),
          apiFetch<any>('/api/v1/workflow-summary').catch(() => null),
        ]);
        if (!active) return;
        setSettlement(stl);
        setSummary(sum);
        setPayments(payRes.items || []);
        setBi(biRes);
        setWf(wfRes);
        setAuthRequired(false);
      } catch (e: any) {
        if (!active) return;
        if (e?.status === 401) setAuthRequired(true);
      }
    })();
    return () => {
      active = false;
    };
  }, [authenticated, sessionLoaded, refreshTick]);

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

  const maxChannelGross = Math.max(1, ...(bi?.channelBreakdown || []).map((c: any) => c.grossVolume || 0));
  const escrowSumBuckets = (bi?.availableBalance || 0) + (bi?.reserveBalance || 0) + (bi?.disputeHoldBalance || 0);
  const escrowVariance = (bi?.escrowBalance || 0) - escrowSumBuckets;

  return (
    <>
      <VinaWorkflowMap
        title="Chu trình Cổng Thanh toán & Quyết toán Escrow TT40 (7 Bước)"
        subtitle="Từ Merchant KYB → VietQR NAPAS → QueryDR → Sổ cái Kép MDR → Hoàn tiền/Chargeback → Split Payout T+N → Cân đối Escrow TT40."
        steps={workflowSteps}
        activeStepId={(wf?.pendingRefundsCount || 0) + (wf?.openChargebacksCount || 0) > 0 ? 'b5' : 'b4'}
        onSelectStep={(step) => {
          const target = step?.route || step?.to;
          if (target) navigate(target);
        }}
      />

      <div className="grid-4">
        <div className="kpi teal">
          <div className="kpi-lbl">Gross Volume (GMV)</div>
          <div className="kpi-val">{fmtMoney(bi?.grossVolume ?? settlement?.grossPaid)}</div>
          <div className="kpi-sub">{settlement?.paidCount ?? 0} giao dịch đã thu thành công</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Net Settled (Sau MDR &amp; Hoàn)</div>
          <div className="kpi-val">{fmtMoney(bi?.netSettledAfterFee ?? settlement?.netSettled)}</div>
          <div className="kpi-sub">Phí MDR + VAT: {fmtMoney(bi?.totalMdrAndVat ?? settlement?.totalFees)}</div>
        </div>
        <div className="kpi warn">
          <div className="kpi-lbl">Chờ thanh toán / Ủy quyền</div>
          <div className="kpi-val">{fmtMoney(settlement?.pendingAmount)}</div>
          <div className="kpi-sub">{settlement?.pendingCount ?? 0} giao dịch đang xử lý</div>
        </div>
        <div className="kpi info">
          <div className="kpi-lbl">Tỷ lệ khớp Sao kê NH</div>
          <div className="kpi-val">{summary?.matchRatePercent ?? 0}%</div>
          <div className="kpi-sub">
            {summary?.matchedCount ?? 0} / {summary?.totalRecords ?? 0} dòng ({summary?.totalBatches ?? 0} đợt)
          </div>
        </div>
      </div>

      <div className="grid-4">
        <div className="kpi teal">
          <div className="kpi-lbl">Tài khoản Đảm bảo (Escrow)</div>
          <div className="kpi-val">{fmtMoney(bi?.escrowBalance)}</div>
          <div className="kpi-sub">Tách bạch tiền giữ hộ TT 40/2024</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Số dư Khả dụng (Available)</div>
          <div className="kpi-val">{fmtMoney(bi?.availableBalance)}</div>
          <div className="kpi-sub">Sẵn sàng cắt phiên Quyết toán T+N</div>
        </div>
        <div className="kpi warn">
          <div className="kpi-lbl">Ký quỹ Dự phòng (Reserve)</div>
          <div className="kpi-val">{fmtMoney(bi?.reserveBalance)}</div>
          <div className="kpi-sub">Giữ 30 ngày phòng ngừa rủi ro</div>
        </div>
        <div className="kpi err">
          <div className="kpi-lbl">Phong tỏa Tranh chấp</div>
          <div className="kpi-val">{fmtMoney(bi?.disputeHoldBalance)}</div>
          <div className="kpi-sub">Tỷ lệ hoàn: {bi?.refundRatioPercent ?? 0}% · CB: {bi?.disputeRatioPercent ?? 0}%</div>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <div>
            <h3 className="card-title">Kiểm soát Cân bằng Escrow (Thông tư 40/2024/TT-NHNN) &amp; Take Rate</h3>
            <div className="muted">
              Phương trình giữ hộ: Tài khoản Escrow ({fmtMoney(bi?.escrowBalance)}) = Khả dụng ({fmtMoney(bi?.availableBalance)}) + Dự phòng ({fmtMoney(bi?.reserveBalance)}) + Tranh chấp ({fmtMoney(bi?.disputeHoldBalance)}) · Chênh lệch:{' '}
              <strong style={{ color: escrowVariance === 0 ? '#059669' : '#d97706' }}>{fmtMoney(escrowVariance)}</strong>
            </div>
          </div>
          <div className="row">
            <span className="badge primary">Take Rate: {wf?.takeRatePct ?? 0}%</span>
            <Link to="/settlements?tab=escrow" className="btn ghost xs">Kiểm kê Escrow →</Link>
            <Link to="/fee-audit" className="btn ghost xs">Kiểm toán Phí MDR →</Link>
          </div>
        </div>
      </div>

      <div className="grid-2">
        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Phân bổ Volume &amp; Phí theo Kênh Thanh toán</h3>
            <Link to="/bi-reports" className="btn ghost xs">Xem chi tiết BI →</Link>
          </div>
          <svg width="100%" height="200" viewBox="0 0 520 200" role="img" aria-label="Biểu đồ kênh thanh toán">
            {(bi?.channelBreakdown || []).slice(0, 5).map((ch: any, idx: number) => {
              const y = 16 + idx * 36;
              const barW = Math.max(8, Math.round((ch.grossVolume / maxChannelGross) * 280));
              return (
                <g key={ch.label}>
                  <text x="4" y={y + 16} fontSize="11.5" fontWeight="600" fill="#334155">
                    {ch.label}
                  </text>
                  <rect x="128" y={y + 3} width="280" height="18" rx="4" fill="#f1f5f9" />
                  <rect x="128" y={y + 3} width={barW} height="18" rx="4" fill="#0f766e" />
                  <text x="416" y={y + 16} fontSize="11" fontWeight="700" fill="#0f172a">
                    {fmtMoney(ch.grossVolume)} ({ch.successRate}%)
                  </text>
                </g>
              );
            })}
          </svg>
        </div>

        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Đợt Đối soát Ngân hàng Gần đây</h3>
            <Link to="/reconcile" className="btn ghost xs">Mở đối soát →</Link>
          </div>
          <div className="table-wrap">
            <table className="tbl">
              <thead>
                <tr>
                  <th>Mã đợt</th>
                  <th>NH</th>
                  <th className="num">Khớp / Tổng</th>
                  <th>Trạng thái</th>
                </tr>
              </thead>
              <tbody>
                {(summary?.recentBatches || []).map((b: any) => {
                  const st = statusBadgeInfo(b.status);
                  return (
                    <tr key={b.id}>
                      <td><span className="txn-code">{b.batchCode}</span></td>
                      <td>{b.BankCode ?? b.bankCode}</td>
                      <td className="num">{b.matchedCount} / {b.totalRecords}</td>
                      <td><span className={st.cls}>{st.label}</span></td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h3 className="card-title">Giao dịch Thanh toán Gần nhất</h3>
          <div className="row">
            <Link to="/payments" className="btn sm">Quản lý toàn bộ →</Link>
          </div>
        </div>
        <div className="table-wrap">
          <table className="tbl">
            <thead>
              <tr>
                <th>Mã GD</th>
                <th>Mã đơn</th>
                <th>Kênh</th>
                <th>NH</th>
                <th>Nội dung thanh toán</th>
                <th className="num">Số tiền</th>
                <th className="num">Phí MDR</th>
                <th>Trạng thái</th>
                <th>Thời gian</th>
              </tr>
            </thead>
            <tbody>
              {payments.slice(0, 10).map((p: any) => {
                const st = statusBadgeInfo(p.status);
                return (
                  <tr key={p.id}>
                    <td><span className="txn-code">{p.txnRef}</span></td>
                    <td><span className="mono nowrap">{p.orderId}</span></td>
                    <td>{fmtProvider(p.provider)}</td>
                    <td>{p.bankCode || '—'}</td>
                    <td style={{ maxWidth: 170, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }} title={p.orderInfo}>
                      {p.orderInfo}
                    </td>
                    <td className="num"><strong>{fmtMoney(p.amount)}</strong></td>
                    <td className="num muted">{fmtMoney((p.platformFeeAmount || 0) + (p.vatOnFeeAmount || 0))}</td>
                    <td><span className={st.cls}>{st.label}</span></td>
                    <td className="nowrap muted">{fmtDate(p.createdAt)}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </div>
    </>
  );
};
