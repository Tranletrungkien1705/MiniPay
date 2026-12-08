import React, { useEffect, useMemo, useState } from 'react';
import { Link, NavLink, useLocation, useNavigate } from 'react-router-dom';
import { apiFetch, downloadBinary, setAccessToken } from '../api/client';
import { submitVinaConsent, VinaConsentCheckbox } from '../vinacore-ui';

export interface SessionInfo {
  authenticated: boolean;
  name?: string;
  email?: string;
  roles?: string[];
}

interface NavItem {
  to: string;
  label: string;
  group: 'setup' | 'gateway' | 'settlement' | 'bi';
  groupTitle: string;
  icon: string;
  exportXlsx?: string;
  exportPdf?: string;
}

export const NAV_ITEMS: NavItem[] = [
  { to: '/', label: 'Tổng quan & Luồng 7 Bước', group: 'setup', groupTitle: '1. Thiết lập Merchant & Kênh (B1)', icon: '📊', exportXlsx: '/api/v1/export/payments.xlsx', exportPdf: '/api/v1/export/payments.pdf' },
  { to: '/masters/merchants', label: 'Merchants & Hồ sơ KYB', group: 'setup', groupTitle: '1. Thiết lập Merchant & Kênh (B1)', icon: '🏢', exportXlsx: '/api/v1/masters/merchants/export.xlsx', exportPdf: '/api/v1/masters/merchants/export.pdf' },
  { to: '/masters/channels', label: 'Kênh & Cổng Thanh toán', group: 'setup', groupTitle: '1. Thiết lập Merchant & Kênh (B1)', icon: '🔌', exportXlsx: '/api/v1/masters/channels/export.xlsx', exportPdf: '/api/v1/masters/channels/export.pdf' },
  { to: '/masters/fee-schedules', label: 'Biểu phí MDR & Chiết khấu', group: 'setup', groupTitle: '1. Thiết lập Merchant & Kênh (B1)', icon: '🏷️', exportXlsx: '/api/v1/masters/fee-schedules/export.xlsx', exportPdf: '/api/v1/masters/fee-schedules/export.pdf' },
  { to: '/masters/bank-accounts', label: 'Tài khoản NH & Escrow', group: 'setup', groupTitle: '1. Thiết lập Merchant & Kênh (B1)', icon: '🏛️', exportXlsx: '/api/v1/masters/bank-accounts/export.xlsx', exportPdf: '/api/v1/masters/bank-accounts/export.pdf' },

  { to: '/payments', label: 'Giao dịch & Mã VietQR', group: 'gateway', groupTitle: '2. Giao dịch, QueryDR & Rủi ro (B2–B3, B5)', icon: '💳', exportXlsx: '/api/v1/export/payments.xlsx', exportPdf: '/api/v1/export/payments.pdf' },
  { to: '/webhooks', label: 'Webhook Simulator & QueryDR', group: 'gateway', groupTitle: '2. Giao dịch, QueryDR & Rủi ro (B2–B3, B5)', icon: '🔔', exportXlsx: '/api/v1/webhooks/outbound/export.xlsx', exportPdf: '/api/v1/webhooks/outbound/export.pdf' },
  { to: '/refunds', label: 'Hoàn tiền (Refunds)', group: 'gateway', groupTitle: '2. Giao dịch, QueryDR & Rủi ro (B2–B3, B5)', icon: '↩️', exportXlsx: '/api/v1/refunds/export.xlsx', exportPdf: '/api/v1/refunds/export.pdf' },
  { to: '/chargebacks', label: 'Khiếu nại (Chargebacks)', group: 'gateway', groupTitle: '2. Giao dịch, QueryDR & Rủi ro (B2–B3, B5)', icon: '🛡️', exportXlsx: '/api/v1/chargebacks/export.xlsx', exportPdf: '/api/v1/chargebacks/export.pdf' },
  { to: '/masters/reason-codes', label: 'Mã Lý do Hoàn / Tranh chấp', group: 'gateway', groupTitle: '2. Giao dịch, QueryDR & Rủi ro (B2–B3, B5)', icon: '📋', exportXlsx: '/api/v1/masters/reason-codes/export.xlsx', exportPdf: '/api/v1/masters/reason-codes/export.pdf' },
  { to: '/masters/risk-rules', label: 'Quy tắc Kiểm soát Rủi ro', group: 'gateway', groupTitle: '2. Giao dịch, QueryDR & Rủi ro (B2–B3, B5)', icon: '⚠️', exportXlsx: '/api/v1/masters/risk-rules/export.xlsx', exportPdf: '/api/v1/masters/risk-rules/export.pdf' },

  { to: '/reconcile', label: 'Đối soát Sao kê NH', group: 'settlement', groupTitle: '3. Sổ cái Escrow & Quyết toán T+N (B4, B6)', icon: '🏦', exportXlsx: '/api/v1/reconcile/batches/export.xlsx', exportPdf: '/api/v1/reconcile/batches/export.pdf' },
  { to: '/fee-audit', label: 'Kiểm toán Phí Ngân hàng MDR', group: 'settlement', groupTitle: '3. Sổ cái Escrow & Quyết toán T+N (B4, B6)', icon: '🔍', exportXlsx: '/api/v1/fee-audit/export.xlsx', exportPdf: '/api/v1/fee-audit/export.pdf' },
  { to: '/settlements', label: 'Sổ cái Kép, Split & Payout T+N', group: 'settlement', groupTitle: '3. Sổ cái Escrow & Quyết toán T+N (B4, B6)', icon: '💰', exportXlsx: '/api/v1/settlements/export.xlsx', exportPdf: '/api/v1/settlements/export.pdf' },
  { to: '/masters/settlement-schedules', label: 'Lịch Cắt phiên Quyết toán', group: 'settlement', groupTitle: '3. Sổ cái Escrow & Quyết toán T+N (B4, B6)', icon: '🗓️', exportXlsx: '/api/v1/masters/settlement-schedules/export.xlsx', exportPdf: '/api/v1/masters/settlement-schedules/export.pdf' },
  { to: '/masters/bank-parsers', label: 'Ngân hàng & Parser Sao kê', group: 'settlement', groupTitle: '3. Sổ cái Escrow & Quyết toán T+N (B4, B6)', icon: '🧾', exportXlsx: '/api/v1/masters/bank-parsers/export.xlsx', exportPdf: '/api/v1/masters/bank-parsers/export.pdf' },

  { to: '/bi-reports', label: 'Cân đối TT40 & Take Rate BI', group: 'bi', groupTitle: '4. Cân đối Escrow TT40 & Take Rate (B7)', icon: '📈', exportXlsx: '/api/v1/reports/bi/export.xlsx', exportPdf: '/api/v1/reports/bi/export.pdf' },
];

interface LayoutShellProps {
  session: SessionInfo | null;
  onSessionChange: () => Promise<void>;
  flash: { text: string; ok: boolean } | null;
  onFlash: (text: string, ok?: boolean) => void;
  onQuickCreatePay: () => void;
  onQuickUploadStatement: () => void;
  children: React.ReactNode;
}

export const LayoutShell: React.FC<LayoutShellProps> = ({
  session,
  onSessionChange,
  flash,
  onFlash,
  onQuickCreatePay,
  onQuickUploadStatement,
  children,
}) => {
  const location = useLocation();
  const navigate = useNavigate();
  const [collapsed, setCollapsed] = useState(false);
  const [mobileNavOpen, setMobileNavOpen] = useState(false);
  const [sidebarFilter, setSidebarFilter] = useState('');
  const [cmdOpen, setCmdOpen] = useState(false);
  const [cmdQuery, setCmdQuery] = useState('');
  const [loginOpen, setLoginOpen] = useState(false);
  const [loginEmail, setLoginEmail] = useState('');
  const [loginPassword, setLoginPassword] = useState('');
  const [loginErr, setLoginErr] = useState('');
  const [loginBusy, setLoginBusy] = useState(false);
  const [consentTier1, setConsentTier1] = useState(true);
  const [consentTier2, setConsentTier2] = useState(true);
  const [consentAttempted, setConsentAttempted] = useState(false);
  const [privacyOpen, setPrivacyOpen] = useState(false);
  const [privFullName, setPrivFullName] = useState('');
  const [privEmail, setPrivEmail] = useState('');
  const [privTier1, setPrivTier1] = useState(false);
  const [privTier2, setPrivTier2] = useState(false);
  const [privAttempted, setPrivAttempted] = useState(false);
  const [privBusy, setPrivBusy] = useState(false);

  const currentNav = useMemo(
    () => NAV_ITEMS.find((n) => (n.to === '/' ? location.pathname === '/' : location.pathname.startsWith(n.to))) || NAV_ITEMS[0],
    [location.pathname]
  );

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        setCmdOpen((v) => !v);
      } else if (e.key === 'Escape') {
        setCmdOpen(false);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  const handleExport = async (type: 'xlsx' | 'pdf') => {
    const url = type === 'xlsx'
      ? (currentNav.exportXlsx || '/api/v1/export/payments.xlsx')
      : (currentNav.exportPdf || '/api/v1/export/payments.pdf');
    try {
      await downloadBinary(url, `minipay-${Date.now()}.${type}`);
      onFlash(`Đã xuất tệp ${type.toUpperCase()} thành công.`, true);
    } catch (e: any) {
      if (String(e?.message || '').includes('401')) setLoginOpen(true);
      onFlash(e?.message || `Xuất ${type.toUpperCase()} thất bại`, false);
    }
  };

  const doLogin = async (e: React.FormEvent) => {
    e.preventDefault();
    setConsentAttempted(true);
    if (!consentTier1) {
      setLoginErr('Vui lòng tích đồng ý Mức 1 theo NĐ 13/2023/NĐ-CP trước khi tiếp tục.');
      return;
    }
    setLoginErr('');
    setLoginBusy(true);
    try {
      const resp = await apiFetch<{ access_token: string }>('/api/auth/login', {
        method: 'POST',
        body: JSON.stringify({ email: loginEmail, password: loginPassword }),
      });
      if (resp.access_token) setAccessToken(resp.access_token);
      submitVinaConsent('', {
        email: loginEmail.trim(),
        fullName: loginEmail.trim().split('@')[0] || 'MiniPay User',
        systemCode: 'MiniPay',
        consentProfileAndLogin: consentTier1,
        consentPreferencesAndAiHistory: consentTier2,
      }).catch(() => {});
      setLoginOpen(false);
      setLoginPassword('');
      await onSessionChange();
      onFlash('Đăng nhập hệ thống thành công.', true);
    } catch (err: any) {
      setLoginErr(err?.message || 'Đăng nhập thất bại.');
    } finally {
      setLoginBusy(false);
    }
  };

  const openPrivacyModal = () => {
    setPrivFullName(session?.name || '');
    setPrivEmail(session?.email || '');
    setPrivTier1(false);
    setPrivTier2(false);
    setPrivAttempted(false);
    setPrivacyOpen(true);
  };

  const doSavePrivacy = async (e: React.FormEvent) => {
    e.preventDefault();
    setPrivAttempted(true);
    if (!privTier1) return;
    setPrivBusy(true);
    try {
      await submitVinaConsent('', {
        email: privEmail.trim(),
        fullName: privFullName.trim(),
        role: session?.roles?.[0] || 'User',
        systemCode: 'MiniPay',
        consentProfileAndLogin: privTier1,
        consentPreferencesAndAiHistory: privTier2,
      });
      onFlash('Đã lưu xác nhận đồng thuận dữ liệu cá nhân (NĐ 13/2023).', true);
      setPrivacyOpen(false);
    } catch (err: any) {
      onFlash(err?.message || 'Không thể lưu đồng thuận.', false);
    } finally {
      setPrivBusy(false);
    }
  };

  const doLogout = async () => {
    try {
      await apiFetch('/api/auth/logout', { method: 'POST' });
    } catch {
      // ignore
    }
    setAccessToken('');
    await onSessionChange();
    onFlash('Đã đăng xuất phiên làm việc.', true);
  };

  const filteredNav = useMemo(() => {
    const q = sidebarFilter.trim().toLowerCase();
    if (!q) return NAV_ITEMS;
    return NAV_ITEMS.filter((i) => i.label.toLowerCase().includes(q) || i.groupTitle.toLowerCase().includes(q));
  }, [sidebarFilter]);

  const groups: Array<{ id: NavItem['group']; title: string }> = [
    { id: 'setup', title: '1. Merchant KYB & Kênh (B1)' },
    { id: 'gateway', title: '2. Thanh toán & Rủi ro (B2–B3, B5)' },
    { id: 'settlement', title: '3. Escrow & Quyết toán T+N (B4, B6)' },
    { id: 'bi', title: '4. Cân đối TT40 & Take Rate (B7)' },
  ];

  const cmdMatches = useMemo(() => {
    const q = cmdQuery.trim().toLowerCase();
    if (!q) return NAV_ITEMS;
    return NAV_ITEMS.filter((i) => i.label.toLowerCase().includes(q) || i.groupTitle.toLowerCase().includes(q));
  }, [cmdQuery]);

  return (
    <div className="vc-shell">
      <header className="vc-topbar">
        <div className="row" style={{ gap: 8, flexWrap: 'nowrap' }}>
          <button
            type="button"
            className="vc-mobile-toggle"
            onClick={() => setMobileNavOpen((v) => !v)}
            aria-label="Mở menu"
          >
            ☰
          </button>
          <Link to="/" className="vc-brand">
            <div className="vc-brand-mark" aria-hidden="true">
              <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round">
                <rect x="2" y="5" width="20" height="14" rx="2" />
                <line x1="2" y1="10" x2="22" y2="10" />
              </svg>
            </div>
            <div>
              <div className="vc-brand-name">MiniPay</div>
              <div className="vc-brand-sub">Cổng Thanh Toán &amp; Đối Soát</div>
            </div>
          </Link>
        </div>

        <nav className="vc-top-tabs" aria-label="Phân hệ chính">
          <NavLink to="/" end className={({ isActive }) => `vc-top-tab ${isActive ? 'active' : ''}`}>
            Tổng quan
          </NavLink>
          <NavLink to="/payments" className={({ isActive }) => `vc-top-tab ${isActive ? 'active' : ''}`}>
            Giao dịch &amp; QR
          </NavLink>
          <NavLink to="/refunds" className={({ isActive }) => `vc-top-tab ${isActive ? 'active' : ''}`}>
            Hoàn tiền
          </NavLink>
          <NavLink to="/chargebacks" className={({ isActive }) => `vc-top-tab ${isActive ? 'active' : ''}`}>
            Khiếu nại
          </NavLink>
          <NavLink to="/reconcile" className={({ isActive }) => `vc-top-tab ${isActive ? 'active' : ''}`}>
            Đối soát NH
          </NavLink>
          <NavLink to="/settlements" className={({ isActive }) => `vc-top-tab ${isActive ? 'active' : ''}`}>
            Quyết toán &amp; Escrow
          </NavLink>
          <NavLink to="/fee-audit" className={({ isActive }) => `vc-top-tab ${isActive ? 'active' : ''}`}>
            Kiểm toán Phí
          </NavLink>
          <NavLink to="/webhooks" className={({ isActive }) => `vc-top-tab ${isActive ? 'active' : ''}`}>
            Webhooks
          </NavLink>
          <NavLink to="/bi-reports" className={({ isActive }) => `vc-top-tab ${isActive ? 'active' : ''}`}>
            Báo cáo BI
          </NavLink>
          <NavLink to="/masters/merchants" className={() => `vc-top-tab ${location.pathname.startsWith('/masters') ? 'active' : ''}`}>
            Master Data
          </NavLink>
        </nav>

        <div className="vc-top-right">
          <button type="button" className="vc-top-btn" onClick={() => setCmdOpen(true)} title="Tìm nhanh (Ctrl+K)">
            <span>Tìm nhanh</span>
            <span className="vc-kbd">Ctrl+K</span>
          </button>
          <button type="button" className="vc-top-btn" onClick={openPrivacyModal} title="Đồng thuận Dữ liệu Cá nhân NĐ 13/2023">
            NĐ 13/2023
          </button>
          <a className="vc-top-btn" href="https://minisso.onrender.com/portal" target="_blank" rel="noreferrer">
            Portal
          </a>
          {session?.authenticated ? (
            <>
              <span className="vc-user-pill" title={session.email || session.name}>
                {session.name || session.email || 'Admin'}
              </span>
              <button type="button" className="vc-top-btn" onClick={doLogout}>
                Đăng xuất
              </button>
            </>
          ) : (
            <button type="button" className="vc-top-btn" onClick={() => setLoginOpen(true)}>
              Đăng nhập
            </button>
          )}
        </div>
      </header>

      <div className="vc-body">
        {mobileNavOpen && (
          <div className="mobile-nav-backdrop" onClick={() => setMobileNavOpen(false)} />
        )}
        <aside className={`vc-sidebar ${collapsed ? 'collapsed' : ''} ${mobileNavOpen ? 'mobile-open' : ''}`}>
          <div className="vc-sidebar-head">
            <span className="vc-sidebar-title">Điều hướng nghiệp vụ</span>
            <button
              type="button"
              className="vc-collapse-btn"
              onClick={() => {
                if (window.innerWidth <= 1024) setMobileNavOpen(false);
                else setCollapsed((c) => !c);
              }}
              aria-label="Thu gọn menu"
            >
              ✕
            </button>
          </div>
          <div className="vc-sidebar-search">
            <input
              type="text"
              value={sidebarFilter}
              onChange={(e) => setSidebarFilter(e.target.value)}
              placeholder="Lọc chức năng..."
            />
          </div>
          <div className="vc-subnav">
            {groups.map((grp) => {
              const items = filteredNav.filter((i) => i.group === grp.id);
              if (items.length === 0) return null;
              return (
                <div key={grp.id}>
                  <div className="vc-nav-group-label">{grp.title}</div>
                  {items.map((item) => (
                    <NavLink
                      key={item.to}
                      to={item.to}
                      end={item.to === '/'}
                      onClick={() => setMobileNavOpen(false)}
                      className={({ isActive }) => `vc-sublink ${isActive ? 'active' : ''}`}
                    >
                      <span aria-hidden="true">{item.icon}</span>
                      <span>{item.label}</span>
                    </NavLink>
                  ))}
                </div>
              );
            })}
          </div>
          <div className="vc-sidebar-foot">
            <span>VietQR · VNPay · MoMo</span>
            <span className="badge primary">Hoạt động</span>
          </div>
        </aside>

        <main className="vc-main">
          <div className="vc-subbar">
            <div className="breadcrumb">
              <span>{currentNav.groupTitle}</span>
              <span>/</span>
              <strong>{currentNav.label}</strong>
            </div>
            <div className="row">
              <button type="button" className="btn ghost sm" id="btnTopExportXlsx" onClick={() => handleExport('xlsx')}>
                Xuất Excel (.xlsx)
              </button>
              <button type="button" className="btn ghost sm" id="btnTopExportPdf" onClick={() => handleExport('pdf')}>
                In / Tải PDF
              </button>
              <button type="button" className="btn gray sm" onClick={onQuickUploadStatement}>
                + Nạp sao kê NH
              </button>
              <button type="button" className="btn sm" onClick={onQuickCreatePay}>
                + Tạo thanh toán
              </button>
            </div>
          </div>

          <div className="content-body">
            {flash && (
              <div className={`flash ${flash.ok ? 'ok' : 'err'}`}>
                <span>{flash.text}</span>
                <button
                  type="button"
                  style={{ border: 'none', background: 'transparent', cursor: 'pointer', fontWeight: 700 }}
                  onClick={() => onFlash('', true)}
                >
                  ×
                </button>
              </div>
            )}
            {children}
          </div>
        </main>
      </div>

      {cmdOpen && (
        <div className="modal-bg" onClick={() => setCmdOpen(false)}>
          <div className="modal" onClick={(e) => e.stopPropagation()}>
            <div className="modal-head">
              <h3>Chuyển nhanh màn hình (Ctrl+K)</h3>
              <button type="button" className="btn gray xs" onClick={() => setCmdOpen(false)}>Đóng</button>
            </div>
            <div className="modal-body">
              <input
                type="text"
                className="input"
                style={{ width: '100%', marginBottom: 10 }}
                autoFocus
                value={cmdQuery}
                onChange={(e) => setCmdQuery(e.target.value)}
                placeholder="Gõ tên màn hình (vd: Hoàn tiền, Merchants, BI, Đối soát...)"
              />
              <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                {cmdMatches.map((m) => (
                  <button
                    key={m.to}
                    type="button"
                    className="vc-sublink"
                    onClick={() => {
                      navigate(m.to);
                      setCmdOpen(false);
                      setCmdQuery('');
                    }}
                  >
                    <span>{m.icon}</span>
                    <span style={{ flex: 1 }}>{m.label}</span>
                    <span className="muted">{m.groupTitle}</span>
                  </button>
                ))}
              </div>
            </div>
          </div>
        </div>
      )}

      {loginOpen && (
        <div className="modal-bg" onClick={() => setLoginOpen(false)}>
          <div className="modal" style={{ width: 'min(420px, 95vw)' }} onClick={(e) => e.stopPropagation()}>
            <div className="modal-head">
              <h3>Đăng nhập MiniPay SSO</h3>
              <button type="button" className="btn gray xs" onClick={() => setLoginOpen(false)}>Đóng</button>
            </div>
            <form onSubmit={doLogin}>
              <div className="modal-body">
                {loginErr && <div className="flash err">{loginErr}</div>}
                <div className="field" style={{ marginBottom: 10 }}>
                  <label>Email</label>
                  <input
                    type="email"
                    className="input"
                    required
                    value={loginEmail}
                    onChange={(e) => setLoginEmail(e.target.value)}
                    placeholder="admin@minisso.dev"
                  />
                </div>
                <div className="field" style={{ marginBottom: 10 }}>
                  <label>Mật khẩu</label>
                  <input
                    type="password"
                    className="input"
                    required
                    value={loginPassword}
                    onChange={(e) => setLoginPassword(e.target.value)}
                    placeholder="••••••••"
                  />
                </div>
                <VinaConsentCheckbox
                  consentProfileAndLogin={consentTier1}
                  consentPreferencesAndAiHistory={consentTier2}
                  onChangeTier1={setConsentTier1}
                  onChangeTier2={setConsentTier2}
                  showError={consentAttempted}
                  disabled={loginBusy}
                />
              </div>
              <div className="modal-foot">
                <button type="button" className="btn gray sm" onClick={() => setLoginOpen(false)}>Hủy</button>
                <button type="submit" className="btn sm" disabled={loginBusy || !consentTier1}>
                  {loginBusy ? 'Đang xác thực...' : 'Đăng nhập'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

      {privacyOpen && (
        <div className="modal-bg" onClick={() => setPrivacyOpen(false)}>
          <div className="modal" style={{ width: 'min(540px, 95vw)' }} onClick={(e) => e.stopPropagation()}>
            <div className="modal-head">
              <h3>Đồng thuận Dữ liệu Cá nhân (NĐ 13/2023/NĐ-CP)</h3>
              <button type="button" className="btn gray xs" onClick={() => setPrivacyOpen(false)}>Đóng</button>
            </div>
            <form onSubmit={doSavePrivacy}>
              <div className="modal-body" style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                <div className="form-grid">
                  <div className="field">
                    <label>Họ và tên *</label>
                    <input
                      type="text"
                      className="input"
                      required
                      value={privFullName}
                      onChange={(e) => setPrivFullName(e.target.value)}
                      placeholder="Nguyễn Minh Quân"
                    />
                  </div>
                  <div className="field">
                    <label>Email *</label>
                    <input
                      type="email"
                      className="input"
                      required
                      value={privEmail}
                      onChange={(e) => setPrivEmail(e.target.value)}
                      placeholder="thuquy@minipay.vn"
                    />
                  </div>
                </div>
                <VinaConsentCheckbox
                  consentProfileAndLogin={privTier1}
                  consentPreferencesAndAiHistory={privTier2}
                  onChangeTier1={setPrivTier1}
                  onChangeTier2={setPrivTier2}
                  showError={privAttempted}
                  disabled={privBusy}
                />
              </div>
              <div className="modal-foot">
                <button type="button" className="btn gray sm" onClick={() => setPrivacyOpen(false)}>Đóng</button>
                <button type="submit" className="btn sm" disabled={privBusy || !privTier1}>
                  {privBusy ? 'Đang lưu...' : 'Xác nhận Đồng thuận'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}
    </div>
  );
};
