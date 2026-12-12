import React, { useEffect, useMemo, useState } from 'react';
import { Link, NavLink, useLocation, useNavigate } from 'react-router-dom';
import { apiFetch, setAccessToken } from '../api/client';
import {
  useVinaPageExportContext,
  VinaAppSwitcherButton,
  VinaLanguageSwitcher,
  VinaNotifBell,
  VinaRowDetailHost,
} from '../vinacore-ui';
import { BackdropModal } from './BackdropModal';

export interface SessionInfo {
  authenticated: boolean;
  name?: string;
  email?: string;
  tenant?: string;
  roles?: string[];
  ssoLoginUrl?: string;
  ssoPortalUrl?: string;
  ssoAuthority?: string;
}

interface NavItem {
  to: string;
  label: string;
  group: 'setup' | 'gateway' | 'settlement' | 'bi';
  groupTitle: string;
  icon: string;
}

export const NAV_ITEMS: NavItem[] = [
  { to: '/', label: 'Tổng quan', group: 'setup', groupTitle: 'Thiết lập đối tác & kênh', icon: '📊' },
  { to: '/masters/merchants', label: 'Đối tác & hồ sơ xác minh', group: 'setup', groupTitle: 'Thiết lập đối tác & kênh', icon: '🏢' },
  { to: '/masters/channels', label: 'Kênh & Cổng Thanh toán', group: 'setup', groupTitle: 'Thiết lập đối tác & kênh', icon: '🔌' },
  { to: '/masters/fee-schedules', label: 'Biểu phí & chiết khấu', group: 'setup', groupTitle: 'Thiết lập đối tác & kênh', icon: '🏷️' },
  { to: '/masters/bank-accounts', label: 'Tài khoản NH & Escrow', group: 'setup', groupTitle: 'Thiết lập đối tác & kênh', icon: '🏛️' },

  { to: '/payments', label: 'Giao dịch & Mã VietQR', group: 'gateway', groupTitle: 'Giao dịch & rủi ro', icon: '💳' },
  { to: '/webhooks', label: 'Thông báo giao dịch & tra cứu trạng thái', group: 'gateway', groupTitle: 'Giao dịch & rủi ro', icon: '🔔' },
  { to: '/refunds', label: 'Hoàn tiền', group: 'gateway', groupTitle: 'Giao dịch & rủi ro', icon: '↩️' },
  { to: '/chargebacks', label: 'Khiếu nại & tranh chấp', group: 'gateway', groupTitle: 'Giao dịch & rủi ro', icon: '🛡️' },
  { to: '/masters/reason-codes', label: 'Mã Lý do Hoàn / Tranh chấp', group: 'gateway', groupTitle: 'Giao dịch & rủi ro', icon: '📋' },
  { to: '/masters/risk-rules', label: 'Quy tắc Kiểm soát Rủi ro', group: 'gateway', groupTitle: 'Giao dịch & rủi ro', icon: '⚠️' },

  { to: '/reconcile', label: 'Đối soát Sao kê NH', group: 'settlement', groupTitle: 'Đối soát & quyết toán', icon: '🏦' },
  { to: '/fee-audit', label: 'Kiểm tra phí ngân hàng', group: 'settlement', groupTitle: 'Đối soát & quyết toán', icon: '🔍' },
  { to: '/settlements', label: 'Sổ cái & chi trả cho đối tác', group: 'settlement', groupTitle: 'Đối soát & quyết toán', icon: '💰' },
  { to: '/masters/settlement-schedules', label: 'Lịch Cắt phiên Quyết toán', group: 'settlement', groupTitle: 'Đối soát & quyết toán', icon: '🗓️' },
  { to: '/masters/bank-parsers', label: 'Ngân hàng & mẫu đọc sao kê', group: 'settlement', groupTitle: 'Đối soát & quyết toán', icon: '🧾' },

  { to: '/bi-reports', label: 'Báo cáo cân đối & doanh thu', group: 'bi', groupTitle: 'Báo cáo & phân tích', icon: '📈' },
];

interface LayoutShellProps {
  session: SessionInfo | null;
  onSessionChange: () => Promise<void>;
  flash: { text: string; ok: boolean } | null;
  onFlash: (text: string, ok?: boolean) => void;
  onQuickCreatePay: () => void;
  onQuickUploadStatement: () => void;
  ssoError?: string;
  children: React.ReactNode;
}

// Chỉ các màn hình dạng bảng / báo cáo / chứng từ mới hiển thị nút xuất Excel/PDF.
const EXPORT_ROUTES = [
  '/payments',
  '/refunds',
  '/chargebacks',
  '/reconcile',
  '/settlements',
  '/fee-audit',
  '/bi-reports',
  '/masters/',
];

export const LayoutShell: React.FC<LayoutShellProps> = ({
  session,
  onSessionChange,
  flash,
  onFlash,
  onQuickCreatePay,
  onQuickUploadStatement,
  ssoError = '',
  children,
}) => {
  const location = useLocation();
  const navigate = useNavigate();
  const { exportConfig } = useVinaPageExportContext();
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false);
  const [mobileNavOpen, setMobileNavOpen] = useState(false);
  const [sidebarFilter, setSidebarFilter] = useState('');
  const [cmdOpen, setCmdOpen] = useState(false);
  const [cmdQuery, setCmdQuery] = useState('');
  const [accountModalOpen, setAccountModalOpen] = useState(false);
  const [exportBusy, setExportBusy] = useState<'' | 'xlsx' | 'pdf'>('');

  const currentNav = useMemo(
    () => NAV_ITEMS.find((n) => (n.to === '/' ? location.pathname === '/' : location.pathname.startsWith(n.to))) || NAV_ITEMS[0],
    [location.pathname]
  );

  const [openGroups, setOpenGroups] = useState<Record<string, boolean>>({});
  const sessionChecked = session !== null;

  useEffect(() => {
    setMobileNavOpen(false);
  }, [location.pathname]);

  const ssoRetrying = Boolean(
    ssoError &&
      (() => {
        try {
          return sessionStorage.getItem('vc_sso_retried') !== '1';
        } catch {
          return false;
        }
      })()
  );

  useEffect(() => {
    if (session?.authenticated) {
      try { sessionStorage.removeItem('vc_sso_retried'); } catch {}
      return;
    }
    if (!sessionChecked) return;
    const base = session?.ssoLoginUrl || '/api/auth/sso/login';
    const go = () =>
      window.location.assign(
        `${base}?returnTo=${encodeURIComponent(window.location.pathname + window.location.search + window.location.hash)}`
      );
    if (!ssoError) {
      go();
      return;
    }
    try {
      if (sessionStorage.getItem('vc_sso_retried') !== '1') {
        const t = setTimeout(() => {
          try { sessionStorage.setItem('vc_sso_retried', '1'); } catch {}
          go();
        }, 1200);
        return () => clearTimeout(t);
      }
    } catch {}
  }, [sessionChecked, session, ssoError]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        setCmdQuery('');
        setCmdOpen((v) => !v);
      } else if (e.key === 'Escape') {
        setCmdOpen(false);
        setAccountModalOpen(false);
        setMobileNavOpen(false);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  const ssoAuthority = session?.ssoAuthority || 'https://minisso-pw2f.onrender.com';
  const ssoPortalUrl = session?.ssoPortalUrl || `${ssoAuthority}/portal`;

  const startSsoLogin = () => {
    const loginBase = session?.ssoLoginUrl || '/api/auth/sso/login';
    const returnTo = `${window.location.pathname}${window.location.search}${window.location.hash}` || '/';
    window.location.assign(`${loginBase}?returnTo=${encodeURIComponent(returnTo)}`);
  };

  const exportAllowed = EXPORT_ROUTES.some((p) => location.pathname.startsWith(p));
  const canExcel = exportAllowed && !!exportConfig?.onExportExcel;
  const canPdf = exportAllowed && !!exportConfig?.onExportPdf;

  const handleScreenExport = async (type: 'xlsx' | 'pdf') => {
    if (exportBusy) return;
    if (!session?.authenticated) {
      startSsoLogin();
      return;
    }
    const handler = type === 'xlsx' ? exportConfig?.onExportExcel : exportConfig?.onExportPdf;
    if (!handler) {
      onFlash(`Màn hình "${currentNav.label}" đang tải dữ liệu để xuất ${type.toUpperCase()}. Vui lòng thử lại sau giây lát.`, false);
      return;
    }
    setExportBusy(type);
    try {
      await handler();
      onFlash(`Đã xuất ${type === 'xlsx' ? 'Excel (.xlsx)' : 'PDF (.pdf)'} cho màn hình: ${exportConfig?.title || currentNav.label}.`, true);
    } catch (e: any) {
      onFlash(e?.message || `Xuất ${type.toUpperCase()} thất bại`, false);
    } finally {
      setExportBusy('');
    }
  };

  const doLogout = async () => {
    setAccountModalOpen(false);
    let ssoLogoutUrl: string | undefined;
    try {
      const res = await apiFetch<{ ok?: boolean; ssoLogoutUrl?: string }>('/api/auth/logout', { method: 'POST' });
      ssoLogoutUrl = res?.ssoLogoutUrl;
    } catch {
      // ignore
    }
    setAccessToken('');
    if (ssoLogoutUrl) {
      window.location.href = ssoLogoutUrl;
      return;
    }
    await onSessionChange();
    onFlash('Đã đăng xuất phiên làm việc.', true);
  };

  const filteredNav = useMemo(() => {
    const q = sidebarFilter.trim().toLowerCase();
    if (!q) return NAV_ITEMS;
    return NAV_ITEMS.filter((i) => i.label.toLowerCase().includes(q) || i.groupTitle.toLowerCase().includes(q));
  }, [sidebarFilter]);

  const groups: Array<{ id: NavItem['group']; title: string }> = [
    { id: 'setup', title: 'Thiết lập đối tác & kênh' },
    { id: 'gateway', title: 'Giao dịch & rủi ro' },
    { id: 'settlement', title: 'Đối soát & quyết toán' },
    { id: 'bi', title: 'Báo cáo & phân tích' },
  ];

  const cmdMatches = useMemo(() => {
    const q = cmdQuery.trim().toLowerCase();
    if (!q) return NAV_ITEMS;
    return NAV_ITEMS.filter((i) => i.label.toLowerCase().includes(q) || i.groupTitle.toLowerCase().includes(q));
  }, [cmdQuery]);

  const accountLabel = session?.authenticated
    ? `${session.tenant ? `[${session.tenant}] ` : ''}${session.name || session.email || 'Tài khoản'}`
    : 'Đăng nhập MiniSSO';

  if (!sessionChecked || (!session?.authenticated && (!ssoError || ssoRetrying))) {
    return (
      <div style={{ minHeight: '100dvh', display: 'grid', placeItems: 'center', background: '#0f172a', color: '#e2e8f0', padding: 24, textAlign: 'center' }}>
        <span>Đang đồng bộ phiên đăng nhập tập trung MiniSSO...</span>
      </div>
    );
  }

  if (!session?.authenticated) {
    return (
      <div style={{ minHeight: '100dvh', display: 'grid', placeItems: 'center', background: '#0f172a', padding: 16 }}>
        <div className="card" style={{ maxWidth: 520, width: '100%', padding: '28px 26px', textAlign: 'center', marginBottom: 0 }}>
          <div style={{ fontSize: 12, fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.06em', color: 'var(--brand)' }}>
            MiniPay · Cổng Thanh toán &amp; Escrow TT40
          </div>
          <h2 style={{ margin: '8px 0 10px', fontSize: 20 }}>Xác thực tập trung qua MiniSSO (OAuth2 / OIDC)</h2>
          <div className="flash err" style={{ textAlign: 'left' }}>
            <span>{ssoError}</span>
          </div>
          <div className="row" style={{ justifyContent: 'center', gap: 10 }}>
            <button type="button" className="btn" onClick={startSsoLogin}>
              Đăng nhập qua MiniSSO
            </button>
          </div>
        </div>
      </div>
    );
  }

  return (
    <div className="vc-shell">
      <VinaRowDetailHost />
      <header className="vc-topbar">
        <div className="vc-topbar-left">
          <button
            type="button"
            className="vc-mobile-toggle"
            onClick={() => setMobileNavOpen((v) => !v)}
            aria-label="Mở menu"
            aria-expanded={mobileNavOpen}
          >
            ☰
          </button>
          <button
            type="button"
            className="vc-tb-btn vc-tb-icon vc-desktop-toggle"
            onClick={() => setSidebarCollapsed((v) => !v)}
            aria-label={sidebarCollapsed ? 'Mở rộng menu trái' : 'Thu gọn menu trái'}
            title={sidebarCollapsed ? 'Mở rộng menu trái' : 'Thu gọn menu trái'}
          >
            <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
              <rect width="18" height="18" x="3" y="3" rx="2" />
              <path d="M9 3v18" />
              {sidebarCollapsed ? <path d="m14 9 3 3-3 3" /> : <path d="m16 15-3-3 3-3" />}
            </svg>
          </button>
          <VinaAppSwitcherButton />
          <Link to="/" className="vc-brand">
            <div className="vc-brand-mark" aria-hidden="true">
              <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round">
                <rect x="2" y="5" width="20" height="14" rx="2" />
                <line x1="2" y1="10" x2="22" y2="10" />
              </svg>
            </div>
            <div style={{ minWidth: 0 }}>
              <div className="vc-brand-name">MiniPay</div>
              <div className="vc-brand-sub">Cổng Thanh Toán &amp; Đối Soát</div>
            </div>
          </Link>
        </div>

        <div className="vc-top-context">
          <span className="vc-top-crumb-group">{currentNav.groupTitle}</span>
          <span className="vc-top-crumb-sep">/</span>
          <strong className="vc-top-crumb-title">{currentNav.label}</strong>
        </div>

        <div className="vc-top-right">
          <button
            type="button"
            className="vc-top-btn vc-cmd-trigger"
            onClick={() => { setCmdQuery(''); setCmdOpen(true); }}
            title="Tìm nhanh (Ctrl+K)"
          >
            <span>Tìm nhanh</span>
            <span className="vc-kbd">Ctrl+K</span>
          </button>
          <VinaNotifBell />
          <VinaLanguageSwitcher />
          <button
            type="button"
            className="vc-top-btn vc-account-btn"
            onClick={() => (session?.authenticated ? setAccountModalOpen(true) : startSsoLogin())}
            title={session?.authenticated ? (session.email || session.name || 'Tài khoản MiniSSO') : 'Đăng nhập tập trung qua MiniSSO'}
          >
            <span className="vc-account-label">{accountLabel}</span>
          </button>
          {session?.authenticated && (
            <button type="button" className="vc-top-btn" onClick={doLogout}>
              Đăng xuất
            </button>
          )}
        </div>
      </header>

      <div className="vc-body">
        {mobileNavOpen && (
          <div className="mobile-nav-backdrop" onClick={() => setMobileNavOpen(false)} />
        )}
        <aside className={`vc-sidebar ${sidebarCollapsed ? 'collapsed' : ''} ${mobileNavOpen ? 'mobile-open' : ''}`}>
          <div className="vc-sidebar-head">
            <span className="vc-sidebar-title">Điều hướng nghiệp vụ</span>
            <button
              type="button"
              className="vc-collapse-btn"
              onClick={() => {
                if (window.innerWidth <= 1024) setMobileNavOpen(false);
                else setSidebarCollapsed((c) => !c);
              }}
              aria-label="Thu gọn menu"
            >
              {sidebarCollapsed ? '☰' : '⇄'}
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
              const isOpen = Boolean(sidebarFilter.trim()) || Boolean(openGroups[grp.id]);
              return (
                <div key={grp.id} className="vc-nav-group">
                  <button
                    type="button"
                    className="vc-nav-group-label vc-nav-group-btn"
                    aria-expanded={isOpen}
                    onClick={() =>
                      setOpenGroups((prev) => ({ ...prev, [grp.id]: !prev[grp.id] }))
                    }
                  >
                    <span>{grp.title}</span>
                    <span className="vc-nav-group-chev" aria-hidden="true">
                      <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
                        {isOpen ? <path d="m6 9 6 6 6-6" /> : <path d="m9 18 6-6-6-6" />}
                      </svg>
                    </span>
                  </button>
                  {isOpen && items.map((item) => (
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
            <a href={ssoPortalUrl} target="_blank" rel="noreferrer" style={{ color: 'var(--brand)', fontWeight: 600, textDecoration: 'none' }}>
              ← Cổng 39 App
            </a>
            <span className="badge primary">Hoạt động</span>
          </div>
        </aside>

        <main className="vc-main">
          {session?.authenticated && (
            <div className="vc-subbar">
              <div className="breadcrumb">
                <span>{currentNav.groupTitle}</span>
                <span>/</span>
                <strong>{currentNav.label}</strong>
              </div>
              <div className="row">
                {canExcel && (
                  <button type="button" className="btn ghost sm" disabled={!!exportBusy} onClick={() => handleScreenExport('xlsx')}>
                    {exportBusy === 'xlsx' ? 'Đang xuất...' : 'Xuất Excel (.xlsx)'}
                  </button>
                )}
                {canPdf && (
                  <button type="button" className="btn ghost sm" disabled={!!exportBusy} onClick={() => handleScreenExport('pdf')}>
                    {exportBusy === 'pdf' ? 'Đang tạo...' : 'In / Tải PDF'}
                  </button>
                )}
                <button type="button" className="btn gray sm" onClick={onQuickUploadStatement}>
                  + Nạp sao kê NH
                </button>
                <button type="button" className="btn sm" onClick={onQuickCreatePay}>
                  + Tạo thanh toán
                </button>
              </div>
            </div>
          )}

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
        <BackdropModal onClose={() => setCmdOpen(false)}>
          <div className="modal">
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
                placeholder="Gõ tên màn hình (vd: Hoàn tiền, Đối tác, Báo cáo, Đối soát...)"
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
        </BackdropModal>
      )}

      {accountModalOpen && (
        <BackdropModal onClose={() => setAccountModalOpen(false)}>
          <div className="modal" style={{ width: 'min(480px, 95vw)' }}>
            <div className="modal-head">
              <h3>Tài khoản &amp; Tổ chức (MiniSSO Tập trung)</h3>
              <button type="button" className="btn gray xs" onClick={() => setAccountModalOpen(false)}>Đóng</button>
            </div>
            <div className="modal-body" style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              <div className="card" style={{ marginBottom: 0, padding: 12 }}>
                <div style={{ display: 'grid', gridTemplateColumns: '120px 1fr', gap: 8, fontSize: 13 }}>
                  <span className="muted">Tổ chức (Tenant)</span>
                  <strong>{session?.tenant || 'VinaCore'}</strong>
                  <span className="muted">Người dùng</span>
                  <span>{session?.name || '—'}</span>
                  <span className="muted">Email</span>
                  <span>{session?.email || '—'}</span>
                  <span className="muted">Vai trò</span>
                  <span className="mono">{(session?.roles || []).join(', ') || 'User'}</span>
                </div>
              </div>
            </div>
            <div className="modal-foot">
              <button type="button" className="btn danger sm" onClick={doLogout}>
                Đăng xuất SSO
              </button>
              <a
                href={`${ssoAuthority}/privacy-consent`}
                target="_blank"
                rel="noreferrer"
                className="btn ghost sm"
              >
                Quản trị tài khoản &amp; NĐ 13
              </a>
              <button type="button" className="btn gray sm" onClick={() => setAccountModalOpen(false)}>
                Đóng
              </button>
            </div>
          </div>
        </BackdropModal>
      )}
    </div>
  );
};
