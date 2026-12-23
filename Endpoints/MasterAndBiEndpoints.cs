using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;
using MiniPay.Services;
using static MiniPay.Endpoints.EnterpriseFlowEndpoints;

namespace MiniPay.Endpoints;

public static class MasterAndBiEndpoints
{
    internal static bool IsAdmin(System.Security.Claims.ClaimsPrincipal u) =>
        u.Claims.Any(c => (c.Type is "role" or System.Security.Claims.ClaimTypes.Role) && (c.Value is "Admin" or "SuperAdmin"));

    public static void MapMasterAndBiEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/v1").RequireAuthorization();
        // Tài khoản nhận tiền, kênh thu, biểu phí, lịch quyết toán: đổi là đổi đường đi của tiền.
        var money = app.MapGroup("/api/v1").RequireMoneyRole();
        // Hồ sơ và khóa API của mọi đơn vị: chỉ Admin được sửa.
        var admin = app.MapGroup("/api/v1").RequireAuthorization(p => p.RequireAssertion(c => IsAdmin(c.User)));

        // ===== MASTER 1: MERCHANTS & KYB =====
        g.MapGet("/masters/merchants", async (AppDbContext db, string? q, string? kybStatus, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.Orgs.AsNoTracking().OrderBy(o => o.CreatedAt).ToListAsync();
            if (!string.IsNullOrWhiteSpace(kybStatus) && Enum.TryParse<KybStatus>(kybStatus, true, out var ks))
                list = list.Where(o => o.KybStatus == ks).ToList();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                list = list.Where(o => o.Name.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || o.MerchantCode.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || o.TaxCode.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || o.LegalName.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return Results.Ok(Paginate(list.Select(o => new
            {
                o.Id, o.MerchantCode, o.Name, o.LegalName, o.TradeName, o.TaxCode, o.BusinessLicenseNo,
                o.MccCode, o.RepresentativeName, o.RepresentativeIdNo,
                kybStatus = o.KybStatus.ToString(), riskTier = o.RiskTier.ToString(),
                o.SettlementScheduleId, o.RollingReservePercent, o.ReserveHoldDays,
                o.DailyPayInLimit, o.DailyPayoutLimit,
                apiKeyMasked = o.ApiKey.Length > 8 ? $"{o.ApiKey[..4]}****{o.ApiKey[^4..]}" : "****",
                o.WebhookUrl, o.IsActive, o.CreatedAt
            }), page, pageSize));
        });

        admin.MapPost("/masters/merchants", async (MerchantDto dto, AppDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.TaxCode))
                return Results.BadRequest(new { error = "Cần nhập Tên Merchant và Mã số thuế." });
            var org = new Org
            {
                Name = dto.Name.Trim(),
                MerchantCode = string.IsNullOrWhiteSpace(dto.MerchantCode) ? $"MC-{Random.Shared.Next(1000, 9999)}" : dto.MerchantCode.Trim(),
                LegalName = string.IsNullOrWhiteSpace(dto.LegalName) ? dto.Name.Trim() : dto.LegalName.Trim(),
                TradeName = string.IsNullOrWhiteSpace(dto.TradeName) ? dto.Name.Trim() : dto.TradeName.Trim(),
                TaxCode = dto.TaxCode.Trim(),
                BusinessLicenseNo = string.IsNullOrWhiteSpace(dto.BusinessLicenseNo) ? dto.TaxCode.Trim() : dto.BusinessLicenseNo.Trim(),
                MccCode = string.IsNullOrWhiteSpace(dto.MccCode) ? "5999" : dto.MccCode.Trim(),
                RepresentativeName = string.IsNullOrWhiteSpace(dto.RepresentativeName) ? "Đại diện pháp luật" : dto.RepresentativeName.Trim(),
                RepresentativeIdNo = string.IsNullOrWhiteSpace(dto.RepresentativeIdNo) ? "***0001" : dto.RepresentativeIdNo.Trim(),
                KybStatus = Enum.TryParse<KybStatus>(dto.KybStatus, true, out var ks) ? ks : KybStatus.Pending,
                RiskTier = Enum.TryParse<RiskTier>(dto.RiskTier, true, out var rt) ? rt : RiskTier.Low,
                SettlementScheduleId = dto.SettlementScheduleId,
                RollingReservePercent = dto.RollingReservePercent,
                ReserveHoldDays = dto.ReserveHoldDays > 0 ? dto.ReserveHoldDays : 30,
                DailyPayInLimit = dto.DailyPayInLimit > 0 ? dto.DailyPayInLimit : 2_000_000_000,
                DailyPayoutLimit = dto.DailyPayoutLimit > 0 ? dto.DailyPayoutLimit : 1_000_000_000,
                WebhookUrl = dto.WebhookUrl?.Trim(),
                ApiKey = "pay_" + Guid.NewGuid().ToString("N")[..20],
                IsActive = true
            };
            db.Orgs.Add(org);
            await db.SaveChangesAsync();
            return Results.Ok(new { org.Id, org.MerchantCode, org.ApiKey, msg = "Đã thêm hồ sơ Merchant mới." });
        });

        admin.MapPut("/masters/merchants/{id:guid}", async (Guid id, MerchantDto dto, AppDbContext db) =>
        {
            var org = await db.Orgs.FirstOrDefaultAsync(o => o.Id == id);
            if (org is null) return Results.NotFound(new { error = "Không tìm thấy Merchant." });
            org.Name = string.IsNullOrWhiteSpace(dto.Name) ? org.Name : dto.Name.Trim();
            org.LegalName = string.IsNullOrWhiteSpace(dto.LegalName) ? org.LegalName : dto.LegalName.Trim();
            org.TradeName = string.IsNullOrWhiteSpace(dto.TradeName) ? org.TradeName : dto.TradeName.Trim();
            org.TaxCode = string.IsNullOrWhiteSpace(dto.TaxCode) ? org.TaxCode : dto.TaxCode.Trim();
            org.BusinessLicenseNo = string.IsNullOrWhiteSpace(dto.BusinessLicenseNo) ? org.BusinessLicenseNo : dto.BusinessLicenseNo.Trim();
            org.MccCode = string.IsNullOrWhiteSpace(dto.MccCode) ? org.MccCode : dto.MccCode.Trim();
            org.RepresentativeName = string.IsNullOrWhiteSpace(dto.RepresentativeName) ? org.RepresentativeName : dto.RepresentativeName.Trim();
            org.RepresentativeIdNo = string.IsNullOrWhiteSpace(dto.RepresentativeIdNo) ? org.RepresentativeIdNo : dto.RepresentativeIdNo.Trim();
            if (Enum.TryParse<KybStatus>(dto.KybStatus, true, out var ks)) org.KybStatus = ks;
            if (Enum.TryParse<RiskTier>(dto.RiskTier, true, out var rt)) org.RiskTier = rt;
            org.SettlementScheduleId = dto.SettlementScheduleId ?? org.SettlementScheduleId;
            org.RollingReservePercent = dto.RollingReservePercent;
            if (dto.ReserveHoldDays > 0) org.ReserveHoldDays = dto.ReserveHoldDays;
            if (dto.DailyPayInLimit > 0) org.DailyPayInLimit = dto.DailyPayInLimit;
            if (dto.DailyPayoutLimit > 0) org.DailyPayoutLimit = dto.DailyPayoutLimit;
            org.WebhookUrl = dto.WebhookUrl?.Trim();
            org.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { org.Id, msg = "Đã cập nhật hồ sơ Merchant." });
        });

        admin.MapPost("/masters/merchants/{id:guid}/rotate-key", async (Guid id, AppDbContext db) =>
        {
            var org = await db.Orgs.FirstOrDefaultAsync(o => o.Id == id);
            if (org is null) return Results.NotFound();
            org.ApiKey = "pay_" + Guid.NewGuid().ToString("N")[..24];
            org.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { org.Id, org.ApiKey, msg = "Đã cấp mới API Key." });
        });

        admin.MapPatch("/masters/merchants/{id:guid}/toggle", async (Guid id, AppDbContext db) =>
        {
            var org = await db.Orgs.FirstOrDefaultAsync(o => o.Id == id);
            if (org is null) return Results.NotFound();
            org.IsActive = !org.IsActive;
            await db.SaveChangesAsync();
            return Results.Ok(new { org.Id, org.IsActive });
        });

        admin.MapDelete("/masters/merchants/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            if (id == TenantContext.DefaultOrgId) return Results.BadRequest(new { error = "Không thể xóa Merchant mặc định hệ thống." });
            var org = await db.Orgs.FirstOrDefaultAsync(o => o.Id == id);
            if (org is null) return Results.NotFound();
            db.Orgs.Remove(org);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true });
        });

        g.MapGet("/masters/merchants/export.xlsx", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.Orgs.AsNoTracking().OrderBy(o => o.CreatedAt).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("MerchantsKYB",
                ["Mã Merchant", "Tên giao dịch", "Tên pháp lý", "MST", "ĐKKD", "MCC", "Đại diện PL", "KYB", "Rủi ro", "% Reserve", "Hạn mức Thu/ngày", "Trạng thái"],
                list.Select(o => new object?[] { o.MerchantCode, o.Name, o.LegalName, o.TaxCode, o.BusinessLicenseNo, o.MccCode, o.RepresentativeName, o.KybStatus.ToString(), o.RiskTier.ToString(), o.RollingReservePercent, o.DailyPayInLimit, o.IsActive ? "Hoạt động" : "Khóa" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-merchants-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/masters/merchants/export.pdf", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.Orgs.AsNoTracking().OrderBy(o => o.CreatedAt).ToListAsync();
            var bytes = exp.BuildTablePdf("DANH MỤC HỒ SƠ MERCHANT & ĐỊNH DANH KYB", $"Tổng Merchant: {list.Count}",
                [("TỔNG MERCHANT", list.Count.ToString(), "#0F766E"), ("KYB VERIFIED", list.Count(o => o.KybStatus == KybStatus.Verified).ToString(), "#059669"), ("RỦI RO CAO", list.Count(o => o.RiskTier == RiskTier.High).ToString(), "#DC2626"), ("ĐANG HOẠT ĐỘNG", list.Count(o => o.IsActive).ToString(), "#0284C7")],
                ["Mã MC", "Tên Merchant", "MST", "MCC", "Đại diện", "KYB", "Rủi ro", "Reserve %", "Hạn mức thu/ngày"],
                [1.1, 2.0, 1.1, 0.7, 1.4, 1.0, 0.8, 0.9, 1.4],
                [false, false, false, false, false, false, false, true, true],
                list.Select(o => new[] { o.MerchantCode, o.Name, o.TaxCode, o.MccCode, o.RepresentativeName, o.KybStatus.ToString(), o.RiskTier.ToString(), $"{o.RollingReservePercent:0.##}%", $"{o.DailyPayInLimit:N0}" }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-merchants-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== MASTER 2: BANK ACCOUNTS =====
        g.MapGet("/masters/bank-accounts", async (AppDbContext db, ITenantContext tc, string? q, string? purpose, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.BankAccounts.AsNoTracking().Where(b => b.OrgId == tc.OrgId || b.OrgId == null).OrderBy(b => b.Id).ToListAsync();
            if (!string.IsNullOrWhiteSpace(purpose)) list = list.Where(b => b.Purpose.Equals(purpose, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                list = list.Where(b => b.AccountCode.Contains(ql, StringComparison.OrdinalIgnoreCase) || b.AccountNumber.Contains(ql, StringComparison.OrdinalIgnoreCase) || b.BankCode.Contains(ql, StringComparison.OrdinalIgnoreCase) || b.AccountHolderName.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return Results.Ok(Paginate(list, page, pageSize));
        });
        money.MapPost("/masters/bank-accounts", async (BankAccount item, AppDbContext db, ITenantContext tc) =>
        {
            item.Id = 0;
            item.OrgId = tc.OrgId;
            if (string.IsNullOrWhiteSpace(item.AccountCode)) item.AccountCode = $"BA-{item.BankCode}-{Random.Shared.Next(100, 999)}";
            item.CreatedAt = DateTime.Now; item.UpdatedAt = DateTime.Now;
            db.BankAccounts.Add(item); await db.SaveChangesAsync();
            return Results.Ok(item);
        });
        money.MapPut("/masters/bank-accounts/{id:long}", async (long id, BankAccount dto, AppDbContext db, ITenantContext tc) =>
        {
            var e = await db.BankAccounts.FirstOrDefaultAsync(x => x.Id == id && (x.OrgId == tc.OrgId || x.OrgId == null));
            if (e is null) return Results.NotFound();
            e.OwnerType = dto.OwnerType; e.BankCode = dto.BankCode; e.BankBin = dto.BankBin;
            e.AccountNumber = dto.AccountNumber; e.AccountHolderName = dto.AccountHolderName;
            e.BranchName = dto.BranchName; e.Purpose = dto.Purpose; e.VietQrTemplate = dto.VietQrTemplate;
            e.VerificationStatus = dto.VerificationStatus; e.IsDefault = dto.IsDefault; e.IsActive = dto.IsActive; e.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync(); return Results.Ok(e);
        });
        money.MapDelete("/masters/bank-accounts/{id:long}", async (long id, AppDbContext db, ITenantContext tc) =>
        {
            var e = await db.BankAccounts.FirstOrDefaultAsync(x => x.Id == id && (x.OrgId == tc.OrgId || x.OrgId == null));
            if (e is null) return Results.NotFound();
            db.BankAccounts.Remove(e); await db.SaveChangesAsync(); return Results.Ok(new { deleted = true });
        });
        g.MapGet("/masters/bank-accounts/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await db.BankAccounts.AsNoTracking().Where(b => b.OrgId == tc.OrgId || b.OrgId == null).OrderBy(b => b.Id).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("TaiKhoanNganHang",
                ["Mã TK", "Sở hữu", "Ngân hàng", "BIN", "Số tài khoản", "Chủ tài khoản", "Chi nhánh", "Mục đích", "Xác thực", "Mặc định", "Hoạt động"],
                list.Select(b => new object?[] { b.AccountCode, b.OwnerType, b.BankCode, b.BankBin, b.AccountNumber, b.AccountHolderName, b.BranchName, b.Purpose, b.VerificationStatus, b.IsDefault ? "Có" : "Không", b.IsActive ? "Có" : "Không" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-tai-khoan-nh-{DateTime.Now:yyyyMMdd}.xlsx");
        });
        g.MapGet("/masters/bank-accounts/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await db.BankAccounts.AsNoTracking().Where(b => b.OrgId == tc.OrgId || b.OrgId == null).OrderBy(b => b.Id).ToListAsync();
            var bytes = exp.BuildTablePdf("DANH MỤC TÀI KHOẢN NGÂN HÀNG & THỤ HƯỞNG", $"Tổng số tài khoản: {list.Count}",
                [("TỔNG TK", list.Count.ToString(), "#0F766E"), ("ESCROW", list.Count(x => x.Purpose == "Escrow").ToString(), "#0284C7"), ("PAYOUT", list.Count(x => x.Purpose == "Payout").ToString(), "#059669"), ("VERIFIED", list.Count(x => x.VerificationStatus == "PennyDropVerified").ToString(), "#0F766E")],
                ["Mã TK", "Loại", "NH", "BIN", "Số TK", "Chủ tài khoản", "Mục đích", "Xác thực"],
                [1.3, 1.2, 0.7, 0.8, 1.3, 2.0, 0.9, 1.3],
                [false, false, false, false, false, false, false, false],
                list.Select(b => new[] { b.AccountCode, b.OwnerType, b.BankCode, b.BankBin, b.AccountNumber, b.AccountHolderName, b.Purpose, b.VerificationStatus }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-tai-khoan-nh-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== MASTER 3: PAYMENT CHANNEL CONFIGS =====
        g.MapGet("/masters/channels", async (AppDbContext db, ITenantContext tc, string? q, string? channelCode, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.PaymentChannelConfigs.AsNoTracking().Where(c => c.OrgId == tc.OrgId || c.OrgId == null).OrderBy(c => c.RoutingPriority).ToListAsync();
            if (!string.IsNullOrWhiteSpace(channelCode)) list = list.Where(c => c.ChannelCode.Equals(channelCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                list = list.Where(c => c.ConfigCode.Contains(ql, StringComparison.OrdinalIgnoreCase) || c.DisplayName.Contains(ql, StringComparison.OrdinalIgnoreCase) || c.ChannelCode.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return Results.Ok(Paginate(list, page, pageSize));
        });
        money.MapPost("/masters/channels", async (PaymentChannelConfig item, AppDbContext db, ITenantContext tc) =>
        {
            item.Id = 0;
            item.OrgId = tc.OrgId;
            if (string.IsNullOrWhiteSpace(item.ConfigCode)) item.ConfigCode = $"CFG-{item.ChannelCode}-{Random.Shared.Next(100, 999)}";
            item.SecretKeyMasked = "********";
            db.PaymentChannelConfigs.Add(item); await db.SaveChangesAsync();
            return Results.Ok(item);
        });
        money.MapPut("/masters/channels/{id:long}", async (long id, PaymentChannelConfigUpdateDto dto, AppDbContext db, ITenantContext tc) =>
        {
            var e = await db.PaymentChannelConfigs.FirstOrDefaultAsync(x => x.Id == id && (x.OrgId == tc.OrgId || x.OrgId == null));
            if (e is null) return Results.NotFound();
            if (dto.ChannelCode is not null) e.ChannelCode = dto.ChannelCode;
            if (dto.DisplayName is not null) e.DisplayName = dto.DisplayName;
            if (dto.MethodType is not null) e.MethodType = dto.MethodType;
            if (dto.Environment is not null) e.Environment = dto.Environment;
            if (dto.PartnerOrTmnCode is not null) e.PartnerOrTmnCode = dto.PartnerOrTmnCode;
            if (dto.AccessKey is not null) e.AccessKey = dto.AccessKey;
            if (dto.EndpointUrl is not null) e.EndpointUrl = dto.EndpointUrl;
            if (dto.ReturnUrl is not null) e.ReturnUrl = dto.ReturnUrl;
            if (dto.IpnUrl is not null) e.IpnUrl = dto.IpnUrl;
            if (dto.PaymentTimeoutMinutes.HasValue) e.PaymentTimeoutMinutes = dto.PaymentTimeoutMinutes.Value;
            if (dto.MaxSingleTxAmount.HasValue) e.MaxSingleTxAmount = dto.MaxSingleTxAmount.Value;
            if (dto.RoutingPriority.HasValue) e.RoutingPriority = dto.RoutingPriority.Value;
            if (dto.IsMaintenance.HasValue) e.IsMaintenance = dto.IsMaintenance.Value;
            if (dto.IsActive.HasValue) e.IsActive = dto.IsActive.Value;
            await db.SaveChangesAsync(); return Results.Ok(e);
        });
        money.MapDelete("/masters/channels/{id:long}", async (long id, AppDbContext db, ITenantContext tc) =>
        {
            var e = await db.PaymentChannelConfigs.FirstOrDefaultAsync(x => x.Id == id && (x.OrgId == tc.OrgId || x.OrgId == null));
            if (e is null) return Results.NotFound();
            db.PaymentChannelConfigs.Remove(e); await db.SaveChangesAsync(); return Results.Ok(new { deleted = true });
        });
        g.MapGet("/masters/channels/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await db.PaymentChannelConfigs.AsNoTracking().Where(c => c.OrgId == tc.OrgId || c.OrgId == null).OrderBy(c => c.RoutingPriority).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("KenhThanhToan",
                ["Mã cấu hình", "Kênh", "Tên hiển thị", "Phương thức", "Môi trường", "TMN / Partner", "Timeout (phút)", "Trần 1 GD (VND)", "Ưu tiên", "Bảo trì", "Hoạt động"],
                list.Select(c => new object?[] { c.ConfigCode, c.ChannelCode, c.DisplayName, c.MethodType, c.Environment, c.PartnerOrTmnCode, c.PaymentTimeoutMinutes, c.MaxSingleTxAmount, c.RoutingPriority, c.IsMaintenance ? "Có" : "Không", c.IsActive ? "Có" : "Không" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-kenh-thanh-toan-{DateTime.Now:yyyyMMdd}.xlsx");
        });
        g.MapGet("/masters/channels/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await db.PaymentChannelConfigs.AsNoTracking().Where(c => c.OrgId == tc.OrgId || c.OrgId == null).OrderBy(c => c.RoutingPriority).ToListAsync();
            var bytes = exp.BuildTablePdf("DANH MỤC CẤU HÌNH KÊNH & CỔNG THANH TOÁN", $"Tổng cấu hình: {list.Count}",
                [("TỔNG KÊNH", list.Count.ToString(), "#0F766E"), ("PRODUCTION", list.Count(x => x.Environment == "Production").ToString(), "#059669"), ("SANDBOX", list.Count(x => x.Environment == "Sandbox").ToString(), "#B45309"), ("ĐANG BẬT", list.Count(x => x.IsActive).ToString(), "#0284C7")],
                ["Mã", "Kênh", "Tên hiển thị", "Phương thức", "Môi trường", "Partner/TMN", "Timeout", "Trần GD (VND)"],
                [1.3, 1.0, 2.0, 1.0, 0.9, 1.2, 0.7, 1.3],
                [false, false, false, false, false, false, true, true],
                list.Select(c => new[] { c.ConfigCode, c.ChannelCode, c.DisplayName, c.MethodType, c.Environment, c.PartnerOrTmnCode, $"{c.PaymentTimeoutMinutes}p", $"{c.MaxSingleTxAmount:N0}" }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-kenh-thanh-toan-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== MASTER 4: FEE SCHEDULES (MDR) =====
        g.MapGet("/masters/fee-schedules", async (AppDbContext db, ITenantContext tc, string? q, string? channelCode, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.FeeSchedules.AsNoTracking().Where(f => f.OrgId == tc.OrgId || f.OrgId == null).OrderBy(f => f.Id).ToListAsync();
            if (!string.IsNullOrWhiteSpace(channelCode)) list = list.Where(f => f.ChannelCode.Equals(channelCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                list = list.Where(f => f.FeeCode.Contains(ql, StringComparison.OrdinalIgnoreCase) || f.FeeName.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return Results.Ok(Paginate(list, page, pageSize));
        });
        money.MapPost("/masters/fee-schedules", async (FeeSchedule item, AppDbContext db, ITenantContext tc) =>
        {
            item.Id = 0;
            item.OrgId = tc.OrgId;
            if (string.IsNullOrWhiteSpace(item.FeeCode)) item.FeeCode = $"FEE-{item.ChannelCode}-{Random.Shared.Next(100, 999)}";
            db.FeeSchedules.Add(item); await db.SaveChangesAsync();
            return Results.Ok(item);
        });
        money.MapPut("/masters/fee-schedules/{id:long}", async (long id, FeeScheduleUpdateDto dto, AppDbContext db, ITenantContext tc) =>
        {
            var e = await db.FeeSchedules.FirstOrDefaultAsync(x => x.Id == id && (x.OrgId == tc.OrgId || x.OrgId == null));
            if (e is null) return Results.NotFound();
            if (dto.FeeName is not null) e.FeeName = dto.FeeName;
            if (dto.ChannelCode is not null) e.ChannelCode = dto.ChannelCode;
            if (dto.TxType is not null) e.TxType = dto.TxType;
            if (dto.CalcMode is not null) e.CalcMode = dto.CalcMode;
            if (dto.MdrPercent.HasValue) e.MdrPercent = dto.MdrPercent.Value;
            if (dto.FixedFeeVnd.HasValue) e.FixedFeeVnd = dto.FixedFeeVnd.Value;
            if (dto.MinFeeVnd.HasValue) e.MinFeeVnd = dto.MinFeeVnd.Value;
            if (dto.MaxFeeVnd.HasValue) e.MaxFeeVnd = dto.MaxFeeVnd.Value;
            if (dto.CostRatePercent.HasValue) e.CostRatePercent = dto.CostRatePercent.Value;
            if (dto.CostFixedVnd.HasValue) e.CostFixedVnd = dto.CostFixedVnd.Value;
            if (dto.VatPercent.HasValue) e.VatPercent = dto.VatPercent.Value;
            if (dto.FeeBearer is not null) e.FeeBearer = dto.FeeBearer;
            if (dto.RefundFeePolicy is not null) e.RefundFeePolicy = dto.RefundFeePolicy;
            if (dto.IsActive.HasValue) e.IsActive = dto.IsActive.Value;
            await db.SaveChangesAsync(); return Results.Ok(e);
        });
        money.MapDelete("/masters/fee-schedules/{id:long}", async (long id, AppDbContext db, ITenantContext tc) =>
        {
            var e = await db.FeeSchedules.FirstOrDefaultAsync(x => x.Id == id && (x.OrgId == tc.OrgId || x.OrgId == null));
            if (e is null) return Results.NotFound();
            db.FeeSchedules.Remove(e); await db.SaveChangesAsync(); return Results.Ok(new { deleted = true });
        });
        g.MapGet("/masters/fee-schedules/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await db.FeeSchedules.AsNoTracking().Where(f => f.OrgId == tc.OrgId || f.OrgId == null).OrderBy(f => f.Id).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("BieuPhiMDR",
                ["Mã biểu phí", "Tên gói", "Kênh", "Loại GD", "Cách tính", "MDR (%)", "Phí cố định", "Giá vốn (%)", "VAT (%)", "Chịu phí", "Hoàn phí", "Hoạt động"],
                list.Select(f => new object?[] { f.FeeCode, f.FeeName, f.ChannelCode, f.TxType, f.CalcMode, f.MdrPercent, f.FixedFeeVnd, f.CostRatePercent, f.VatPercent, f.FeeBearer, f.RefundFeePolicy, f.IsActive ? "Có" : "Không" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-bieu-phi-mdr-{DateTime.Now:yyyyMMdd}.xlsx");
        });
        g.MapGet("/masters/fee-schedules/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await db.FeeSchedules.AsNoTracking().Where(f => f.OrgId == tc.OrgId || f.OrgId == null).OrderBy(f => f.Id).ToListAsync();
            var bytes = exp.BuildTablePdf("BẢNG BIỂU PHÍ MDR & CHIẾT KHẤU KÊNH THANH TOÁN", $"Tổng biểu phí: {list.Count}",
                [("TỔNG GÓI PHÍ", list.Count.ToString(), "#0F766E"), ("MDR TB", $"{(list.Count > 0 ? list.Average(f => f.MdrPercent) : 0):0.##}%", "#0284C7"), ("GIÁ VỐN TB", $"{(list.Count > 0 ? list.Average(f => f.CostRatePercent) : 0):0.##}%", "#059669"), ("VAT CHUẨN", "10%", "#475569")],
                ["Mã phí", "Tên gói biểu phí", "Kênh", "Loại", "MDR %", "Cố định", "Giá vốn %", "VAT %", "Hoàn phí"],
                [1.3, 2.0, 1.0, 0.8, 0.8, 1.0, 0.9, 0.7, 1.0],
                [false, false, false, false, true, true, true, true, false],
                list.Select(f => new[] { f.FeeCode, f.FeeName, f.ChannelCode, f.TxType, $"{f.MdrPercent:0.##}%", $"{f.FixedFeeVnd:N0}", $"{f.CostRatePercent:0.##}%", $"{f.VatPercent:0.##}%", f.RefundFeePolicy }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-bieu-phi-mdr-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== MASTER 5: SETTLEMENT SCHEDULES =====
        g.MapGet("/masters/settlement-schedules", async (AppDbContext db, string? q, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.SettlementSchedules.AsNoTracking().OrderBy(s => s.SettlementLagDays).ToListAsync();
            if (!string.IsNullOrWhiteSpace(q))
                list = list.Where(s => s.ScheduleCode.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase) || s.ScheduleName.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(Paginate(list, page, pageSize));
        });
        money.MapPost("/masters/settlement-schedules", async (SettlementSchedule item, AppDbContext db) =>
        {
            item.Id = 0;
            if (string.IsNullOrWhiteSpace(item.ScheduleCode)) item.ScheduleCode = $"STL-{Random.Shared.Next(100, 999)}";
            db.SettlementSchedules.Add(item); await db.SaveChangesAsync(); return Results.Ok(item);
        });
        money.MapPut("/masters/settlement-schedules/{id:long}", async (long id, SettlementScheduleUpdateDto dto, AppDbContext db) =>
        {
            var e = await db.SettlementSchedules.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            if (dto.ScheduleName is not null) e.ScheduleName = dto.ScheduleName;
            if (dto.Frequency is not null) e.Frequency = dto.Frequency;
            if (dto.SettlementLagDays.HasValue) e.SettlementLagDays = dto.SettlementLagDays.Value;
            if (dto.CutOffTime is not null) e.CutOffTime = dto.CutOffTime;
            if (dto.PayoutExecutionTime is not null) e.PayoutExecutionTime = dto.PayoutExecutionTime;
            if (dto.SkipWeekends.HasValue) e.SkipWeekends = dto.SkipWeekends.Value;
            if (dto.SkipVnHolidays.HasValue) e.SkipVnHolidays = dto.SkipVnHolidays.Value;
            if (dto.MinPayoutThresholdVnd.HasValue) e.MinPayoutThresholdVnd = dto.MinPayoutThresholdVnd.Value;
            if (dto.AutoGenerateSettlement.HasValue) e.AutoGenerateSettlement = dto.AutoGenerateSettlement.Value;
            if (dto.AutoTriggerPayout.HasValue) e.AutoTriggerPayout = dto.AutoTriggerPayout.Value;
            if (dto.IsActive.HasValue) e.IsActive = dto.IsActive.Value;
            await db.SaveChangesAsync(); return Results.Ok(e);
        });
        money.MapDelete("/masters/settlement-schedules/{id:long}", async (long id, AppDbContext db) =>
        {
            var e = await db.SettlementSchedules.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            db.SettlementSchedules.Remove(e); await db.SaveChangesAsync(); return Results.Ok(new { deleted = true });
        });
        g.MapGet("/masters/settlement-schedules/export.xlsx", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.SettlementSchedules.AsNoTracking().OrderBy(s => s.SettlementLagDays).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("LichQuyetToan",
                ["Mã lịch", "Tên chu kỳ", "Tần suất", "T+N (ngày)", "Giờ Cut-off", "Giờ Chi hộ", "Bỏ T7/CN", "Ngưỡng chi tối thiểu", "Auto tạo lô", "Hoạt động"],
                list.Select(s => new object?[] { s.ScheduleCode, s.ScheduleName, s.Frequency, s.SettlementLagDays, s.CutOffTime, s.PayoutExecutionTime, s.SkipWeekends ? "Có" : "Không", s.MinPayoutThresholdVnd, s.AutoGenerateSettlement ? "Có" : "Không", s.IsActive ? "Có" : "Không" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-lich-quyet-toan-{DateTime.Now:yyyyMMdd}.xlsx");
        });
        g.MapGet("/masters/settlement-schedules/export.pdf", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.SettlementSchedules.AsNoTracking().OrderBy(s => s.SettlementLagDays).ToListAsync();
            var bytes = exp.BuildTablePdf("DANH MỤC LỊCH CẮT PHIÊN & CHU KỲ QUYẾT TOÁN", $"Tổng lịch: {list.Count}",
                [("TỔNG CHU KỲ", list.Count.ToString(), "#0F766E"), ("TỰ ĐỘNG", list.Count(s => s.AutoGenerateSettlement).ToString(), "#059669"), ("ĐANG BẬT", list.Count(s => s.IsActive).ToString(), "#0284C7")],
                ["Mã lịch", "Tên chu kỳ", "Tần suất", "Lag T+N", "Cut-off", "Giờ chi hộ", "Ngưỡng tối thiểu"],
                [1.3, 2.2, 1.2, 0.8, 0.9, 0.9, 1.3],
                [false, false, false, true, false, false, true],
                list.Select(s => new[] { s.ScheduleCode, s.ScheduleName, s.Frequency, $"T+{s.SettlementLagDays}", s.CutOffTime, s.PayoutExecutionTime, $"{s.MinPayoutThresholdVnd:N0}" }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-lich-quyet-toan-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== MASTER 6: BANK CATALOG & PARSERS =====
        g.MapGet("/masters/bank-parsers", async (AppDbContext db, string? q, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.BankCatalogAndParsers.AsNoTracking().OrderBy(b => b.BankCode).ToListAsync();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                list = list.Where(b => b.BankCode.Contains(ql, StringComparison.OrdinalIgnoreCase) || b.ShortName.Contains(ql, StringComparison.OrdinalIgnoreCase) || b.NapasBin.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return Results.Ok(Paginate(list, page, pageSize));
        });
        g.MapPost("/masters/bank-parsers", async (BankCatalogParser item, AppDbContext db) =>
        {
            item.Id = 0;
            db.BankCatalogAndParsers.Add(item); await db.SaveChangesAsync(); return Results.Ok(item);
        });
        g.MapPut("/masters/bank-parsers/{id:long}", async (long id, BankCatalogParser dto, AppDbContext db) =>
        {
            var e = await db.BankCatalogAndParsers.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            if (!string.IsNullOrWhiteSpace(dto.BankCode)) e.BankCode = dto.BankCode.Trim();
            e.NapasBin = dto.NapasBin; e.ShortName = dto.ShortName; e.FullNameVi = dto.FullNameVi;
            e.StatementFileFormat = dto.StatementFileFormat; e.HeaderRowIndex = dto.HeaderRowIndex;
            e.ColBankTxnNo = dto.ColBankTxnNo; e.ColCreditAmount = dto.ColCreditAmount; e.ColRemark = dto.ColRemark;
            e.Max247SingleLimit = dto.Max247SingleLimit; e.IsActive = dto.IsActive;
            await db.SaveChangesAsync(); return Results.Ok(e);
        });
        g.MapDelete("/masters/bank-parsers/{id:long}", async (long id, AppDbContext db) =>
        {
            var e = await db.BankCatalogAndParsers.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            db.BankCatalogAndParsers.Remove(e); await db.SaveChangesAsync(); return Results.Ok(new { deleted = true });
        });
        g.MapGet("/masters/bank-parsers/export.xlsx", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.BankCatalogAndParsers.AsNoTracking().OrderBy(b => b.BankCode).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("NganHangNAPAS",
                ["Mã NH", "NAPAS BIN", "Tên ngắn", "Tên đầy đủ", "Định dạng sao kê", "Dòng Header", "Cột Mã GD", "Cột Ghi có", "Cột Nội dung", "Trần 24/7"],
                list.Select(b => new object?[] { b.BankCode, b.NapasBin, b.ShortName, b.FullNameVi, b.StatementFileFormat, b.HeaderRowIndex, b.ColBankTxnNo, b.ColCreditAmount, b.ColRemark, b.Max247SingleLimit }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-ngan-hang-parser-{DateTime.Now:yyyyMMdd}.xlsx");
        });
        g.MapGet("/masters/bank-parsers/export.pdf", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.BankCatalogAndParsers.AsNoTracking().OrderBy(b => b.BankCode).ToListAsync();
            var bytes = exp.BuildTablePdf("DANH MỤC NGÂN HÀNG NAPAS & QUY TẮC PARSER SAO KÊ", $"Tổng ngân hàng: {list.Count}",
                [("TỔNG NH", list.Count.ToString(), "#0F766E"), ("HỖ TRỢ VIETQR 24/7", list.Count(b => b.SupportVietQr247).ToString(), "#059669"), ("TRẦN 24/7 CHUẨN", "499,999,999 đ", "#0284C7")],
                ["Mã NH", "BIN", "Tên ngắn", "Định dạng", "Dòng tiêu đề", "Cột Mã GD", "Cột Nội dung", "Trần 24/7"],
                [0.8, 0.9, 1.3, 0.9, 0.9, 1.2, 1.3, 1.3],
                [false, false, false, false, true, false, false, true],
                list.Select(b => new[] { b.BankCode, b.NapasBin, b.ShortName, b.StatementFileFormat, b.HeaderRowIndex.ToString(), b.ColBankTxnNo, b.ColRemark, $"{b.Max247SingleLimit:N0}" }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-ngan-hang-parser-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== MASTER 7: REASON CODES =====
        g.MapGet("/masters/reason-codes", async (AppDbContext db, string? q, string? category, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.ReasonCodes.AsNoTracking().OrderBy(r => r.Category).ThenBy(r => r.Code).ToListAsync();
            if (!string.IsNullOrWhiteSpace(category)) list = list.Where(r => r.Category.Equals(category, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(q))
                list = list.Where(r => r.Code.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase) || r.TitleVi.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(Paginate(list, page, pageSize));
        });
        g.MapPost("/masters/reason-codes", async (ReasonCode item, AppDbContext db) =>
        {
            item.Id = 0; db.ReasonCodes.Add(item); await db.SaveChangesAsync(); return Results.Ok(item);
        });
        g.MapPut("/masters/reason-codes/{id:long}", async (long id, ReasonCode dto, AppDbContext db) =>
        {
            var e = await db.ReasonCodes.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(dto.Code) || string.IsNullOrWhiteSpace(dto.TitleVi)) return Results.BadRequest(new { error = "Cần mã và tên lý do." });
            e.Code = dto.Code; e.Category = dto.Category; e.NetworkScheme = dto.NetworkScheme;
            e.TitleVi = dto.TitleVi; e.DescriptionVi = dto.DescriptionVi; e.SlaResponseDays = dto.SlaResponseDays;
            e.RequireEvidenceAttachment = dto.RequireEvidenceAttachment; e.RequireCheckerApproval = dto.RequireCheckerApproval;
            e.DefaultPenaltyFeeVnd = dto.DefaultPenaltyFeeVnd; e.IsActive = dto.IsActive;
            await db.SaveChangesAsync(); return Results.Ok(e);
        });
        g.MapDelete("/masters/reason-codes/{id:long}", async (long id, AppDbContext db) =>
        {
            var e = await db.ReasonCodes.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            db.ReasonCodes.Remove(e); await db.SaveChangesAsync(); return Results.Ok(new { deleted = true });
        });
        g.MapGet("/masters/reason-codes/export.xlsx", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.ReasonCodes.AsNoTracking().OrderBy(r => r.Category).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("MaLyDo",
                ["Mã lý do", "Nhóm", "Tổ chức thẻ/Mạng", "Tên lý do", "Hướng dẫn chứng từ", "SLA (ngày)", "Bắt buộc chứng từ", "Duyệt Checker", "Phí phạt mặc định"],
                list.Select(r => new object?[] { r.Code, r.Category, r.NetworkScheme, r.TitleVi, r.DescriptionVi, r.SlaResponseDays, r.RequireEvidenceAttachment ? "Có" : "Không", r.RequireCheckerApproval ? "Có" : "Không", r.DefaultPenaltyFeeVnd }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-ma-ly-do-{DateTime.Now:yyyyMMdd}.xlsx");
        });
        g.MapGet("/masters/reason-codes/export.pdf", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.ReasonCodes.AsNoTracking().OrderBy(r => r.Category).ToListAsync();
            var bytes = exp.BuildTablePdf("DANH MỤC MÃ LÝ DO HOÀN TIỀN & TRANH CHẤP", $"Tổng mã lý do: {list.Count}",
                [("TỔNG MÃ", list.Count.ToString(), "#0F766E"), ("HOÀN TIỀN", list.Count(r => r.Category == "Refund").ToString(), "#0284C7"), ("CHARGEBACK", list.Count(r => r.Category == "Chargeback").ToString(), "#DC2626")],
                ["Mã", "Nhóm", "Mạng", "Tên lý do", "SLA", "Chứng từ", "Phí phạt"],
                [1.1, 1.1, 1.1, 2.5, 0.6, 0.8, 1.1],
                [false, false, false, false, true, false, true],
                list.Select(r => new[] { r.Code, r.Category, r.NetworkScheme, r.TitleVi, $"{r.SlaResponseDays}d", r.RequireEvidenceAttachment ? "Bắt buộc" : "Tùy chọn", $"{r.DefaultPenaltyFeeVnd:N0}" }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-ma-ly-do-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== MASTER 8: RISK RULES =====
        g.MapGet("/masters/risk-rules", async (AppDbContext db, string? q, string? severity, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.RiskRules.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            if (!string.IsNullOrWhiteSpace(severity)) list = list.Where(r => r.Severity.Equals(severity, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(q))
                list = list.Where(r => r.RuleCode.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase) || r.RuleName.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(Paginate(list, page, pageSize));
        });
        g.MapPost("/masters/risk-rules", async (RiskRule item, AppDbContext db) =>
        {
            item.Id = 0; db.RiskRules.Add(item); await db.SaveChangesAsync(); return Results.Ok(item);
        });
        g.MapPut("/masters/risk-rules/{id:long}", async (long id, RiskRule dto, AppDbContext db) =>
        {
            var e = await db.RiskRules.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            e.RuleName = dto.RuleName; e.RuleType = dto.RuleType; e.TargetFlow = dto.TargetFlow;
            e.ChannelFilter = dto.ChannelFilter; e.ThresholdValue = dto.ThresholdValue; e.WindowMinutes = dto.WindowMinutes;
            e.Action = dto.Action; e.Severity = dto.Severity; e.IsActive = dto.IsActive;
            await db.SaveChangesAsync(); return Results.Ok(e);
        });
        g.MapDelete("/masters/risk-rules/{id:long}", async (long id, AppDbContext db) =>
        {
            var e = await db.RiskRules.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            db.RiskRules.Remove(e); await db.SaveChangesAsync(); return Results.Ok(new { deleted = true });
        });
        g.MapGet("/masters/risk-rules/export.xlsx", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.RiskRules.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("QuyTacRuiRo",
                ["Mã luật", "Tên quy tắc", "Loại", "Luồng", "Kênh", "Ngưỡng", "Cửa sổ (phút)", "Hành động", "Mức độ", "Số lần khớp", "Đang bật"],
                list.Select(r => new object?[] { r.RuleCode, r.RuleName, r.RuleType, r.TargetFlow, r.ChannelFilter ?? "ALL", r.ThresholdValue, r.WindowMinutes, r.Action, r.Severity, r.HitCount, r.IsActive ? "Có" : "Không" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-risk-rules-{DateTime.Now:yyyyMMdd}.xlsx");
        });
        g.MapGet("/masters/risk-rules/export.pdf", async (AppDbContext db, ExportService exp) =>
        {
            var list = await db.RiskRules.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            var bytes = exp.BuildTablePdf("QUY TẮC KIỂM SOÁT RỦI RO & CHỐNG GIAN LẬN", $"Tổng quy tắc: {list.Count}",
                [("TỔNG LUẬT", list.Count.ToString(), "#0F766E"), ("CRITICAL / HIGH", list.Count(r => r.Severity is "High" or "Critical").ToString(), "#DC2626"), ("TỔNG LẦN CHẶN/CẢNH BÁO", list.Sum(r => r.HitCount).ToString(), "#B45309")],
                ["Mã luật", "Tên quy tắc", "Loại", "Luồng", "Ngưỡng", "Hành động", "Mức độ", "Hits"],
                [1.2, 2.3, 1.1, 0.8, 1.1, 1.5, 0.8, 0.6],
                [false, false, false, false, true, false, false, true],
                list.Select(r => new[] { r.RuleCode, r.RuleName, r.RuleType, r.TargetFlow, $"{r.ThresholdValue:N0}", r.Action, r.Severity, r.HitCount.ToString() }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-risk-rules-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== BI & CASHFLOW REPORTS =====
        g.MapGet("/workflow-summary", async (AppDbContext db, ITenantContext tc) =>
        {
            var orgId = tc.OrgId;
            var merchantsCount = await db.Orgs.CountAsync(o => o.IsActive);
            var activeChannelsCount = await db.PaymentChannelConfigs.CountAsync(c => (c.OrgId == orgId || c.OrgId == null) && c.IsActive);
            var payments = await db.Payments.AsNoTracking().Where(p => p.OrgId == orgId).ToListAsync();
            var pendingPayments = payments.Count(p => p.Status is PayStatus.Initiated or PayStatus.Pending or PayStatus.Authorized);
            var paidPayments = payments.Count(p => p.Status == PayStatus.Paid);
            var settledPayments = payments.Count(p => p.Status == PayStatus.SettledToBank);

            var ledger = await db.LedgerAccounts.AsNoTracking().Where(a => a.OrgId == orgId || a.OrgId == null).ToListAsync();
            var escrowBalance = ledger.Where(a => a.BucketType == LedgerBucket.EscrowAsset).Sum(a => a.Balance);
            var availableBalance = ledger.Where(a => a.BucketType == LedgerBucket.Available).Sum(a => a.Balance);
            var reserveBalance = ledger.Where(a => a.BucketType == LedgerBucket.RollingReserve).Sum(a => a.Balance);
            var disputeHoldBalance = ledger.Where(a => a.BucketType == LedgerBucket.DisputeHold).Sum(a => a.Balance);

            var pendingRefunds = await db.RefundRequests.CountAsync(r => r.OrgId == orgId && (r.Status == RefundStatus.Requested || r.Status == RefundStatus.Approved));
            var openChargebacks = await db.ChargebackCases.CountAsync(c => c.OrgId == orgId && c.Status != ChargebackStatus.Won && c.Status != ChargebackStatus.Lost);
            var pendingSettlements = await db.SettlementBatches.CountAsync(s => s.OrgId == orgId && s.Status != SettlementBatchStatus.Settled);
            var unmatchedBank = await db.ReconcileDetails.CountAsync(d => d.OrgId == orgId && d.MatchStatus != MatchStatus.Matched);
            var feeOvercharged = await db.BankFeeAuditItems.CountAsync(a => a.OrgId == orgId && a.AuditStatus == "Overcharged");

            var paidVol = payments.Where(p => p.Status is PayStatus.Paid or PayStatus.SettledToBank).Sum(p => p.Amount);
            var totalFee = payments.Where(p => p.Status is PayStatus.Paid or PayStatus.SettledToBank).Sum(p => p.PlatformFeeAmount + p.VatOnFeeAmount);
            var takeRatePct = paidVol > 0 ? Math.Round(totalFee * 100.0 / paidVol, 2) : 0.0;

            return Results.Ok(new
            {
                merchantsCount,
                activeChannelsCount,
                totalPaymentsCount = payments.Count,
                pendingPaymentsCount = pendingPayments,
                paidPaymentsCount = paidPayments,
                settledPaymentsCount = settledPayments,
                escrowBalance,
                availableBalance,
                reserveBalance,
                disputeHoldBalance,
                pendingRefundsCount = pendingRefunds,
                openChargebacksCount = openChargebacks,
                pendingSettlementsCount = pendingSettlements,
                unmatchedBankCount = unmatchedBank,
                feeOverchargedCount = feeOvercharged,
                takeRatePct
            });
        });

        g.MapGet("/reports/bi", async (AppDbContext db, ITenantContext tc) =>
        {
            var data = await BuildBiSnapshotAsync(db, tc.OrgId);
            return Results.Ok(data);
        });

        g.MapGet("/reports/bi/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var snap = await BuildBiSnapshotAsync(db, tc.OrgId);
            var bytes = exp.BuildGenericTableExcel("BaoCaoBI_KenhthanhToan",
                ["Kênh thanh toán", "Tổng GD", "Thành công", "Thất bại", "Tỷ lệ thành công (%)", "Gross Volume (VND)", "Phí MDR + VAT (VND)", "Net Settled (VND)"],
                snap.ChannelBreakdown.Select(c => new object?[] { c.Label, c.TotalCount, c.SuccessCount, c.FailedCount, c.SuccessRate, c.GrossVolume, c.FeeTotal, c.NetVolume }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-bi-cashflow-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/reports/bi/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var snap = await BuildBiSnapshotAsync(db, tc.OrgId);
            var bytes = exp.BuildTablePdf(
                "BÁO CÁO PHÂN TÍCH DÒNG TIỀN, PHÍ MDR & SỨC KHỎE KÊNH (BI)",
                $"GMV: {snap.GrossVolume:N0} đ | Net Settled: {snap.NetSettledAfterFee:N0} đ | Tỷ lệ hoàn: {snap.RefundRatioPercent:0.00}% | Tỷ lệ Chargeback: {snap.DisputeRatioPercent:0.00}%",
                [("GROSS VOLUME (GMV)", $"{snap.GrossVolume:N0} đ", "#0F766E"), ("PHÍ MDR + VAT", $"{snap.TotalMdrAndVat:N0} đ", "#0284C7"), ("NET SETTLED", $"{snap.NetSettledAfterFee:N0} đ", "#059669"), ("BIÊN LỢI NHUẬN PHÍ", $"{snap.EstimatedFeeMargin:N0} đ", "#B45309")],
                ["Kênh", "Tổng GD", "Thành công", "Thất bại", "Tỷ lệ TC", "Gross Volume", "Phí MDR+VAT", "Net Settled"],
                [1.4, 0.8, 0.9, 0.8, 0.9, 1.5, 1.3, 1.5],
                [false, true, true, true, true, true, true, true],
                snap.ChannelBreakdown.Select(c => new[] { c.Label, c.TotalCount.ToString(), c.SuccessCount.ToString(), c.FailedCount.ToString(), $"{c.SuccessRate:0.0}%", $"{c.GrossVolume:N0}", $"{c.FeeTotal:N0}", $"{c.NetVolume:N0}" }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-bi-cashflow-{DateTime.Now:yyyyMMdd}.pdf");
        });
    }

    private static async Task<BiSnapshot> BuildBiSnapshotAsync(AppDbContext db, Guid orgId)
    {
        var payments = await db.Payments.AsNoTracking().Where(p => p.OrgId == orgId).ToListAsync();
        var refunds = await db.RefundRequests.AsNoTracking().Where(r => r.OrgId == orgId).ToListAsync();
        var chargebacks = await db.ChargebackCases.AsNoTracking().Where(c => c.OrgId == orgId).ToListAsync();
        var batches = await db.ReconcileBatches.AsNoTracking().Include(b => b.Details).Where(b => b.OrgId == orgId).ToListAsync();
        var ledger = await db.LedgerAccounts.AsNoTracking().Where(a => a.OrgId == orgId || a.OrgId == null).ToListAsync();

        var paidStatuses = new[] { PayStatus.Paid, PayStatus.SettledToBank, PayStatus.PartiallyRefunded, PayStatus.Refunded, PayStatus.Disputed };
        var paidPayments = payments.Where(p => paidStatuses.Contains(p.Status)).ToList();

        var grossVolume = paidPayments.Sum(p => p.Amount);
        var totalMdrAndVat = paidPayments.Sum(p => p.PlatformFeeAmount + p.VatOnFeeAmount);
        var refundedTotal = refunds.Where(r => r.Status == RefundStatus.Refunded).Sum(r => r.Amount);
        var disputeTotal = chargebacks.Where(c => c.Status != ChargebackStatus.Won).Sum(c => c.DisputeAmount);
        var netSettledAfterFee = Math.Max(0, grossVolume - totalMdrAndVat - refundedTotal);
        var estimatedCogs = (long)Math.Round(grossVolume * 0.0045m, MidpointRounding.AwayFromZero);
        var estimatedFeeMargin = Math.Max(0, totalMdrAndVat - estimatedCogs);

        var successCount = paidPayments.Count;
        var totalCount = payments.Count;
        var successRate = totalCount > 0 ? Math.Round(successCount * 100.0 / totalCount, 1) : 0;
        var refundRatio = grossVolume > 0 ? Math.Round(refundedTotal * 100.0 / grossVolume, 2) : 0;
        var disputeRatio = paidPayments.Count > 0 ? Math.Round(chargebacks.Count * 100.0 / paidPayments.Count, 2) : 0;

        var channelBreakdown = payments
            .GroupBy(p => ExportService.FormatProvider(p.Provider))
            .Select(g =>
            {
                var sc = g.Count(x => paidStatuses.Contains(x.Status));
                var fc = g.Count(x => x.Status is PayStatus.Failed or PayStatus.Expired or PayStatus.Cancelled);
                var gv = g.Where(x => paidStatuses.Contains(x.Status)).Sum(x => x.Amount);
                var fee = g.Where(x => paidStatuses.Contains(x.Status)).Sum(x => x.PlatformFeeAmount + x.VatOnFeeAmount);
                return new ChannelBiRow(
                    g.Key,
                    g.Count(),
                    sc,
                    fc,
                    g.Any() ? Math.Round(sc * 100.0 / g.Count(), 1) : 0,
                    gv,
                    fee,
                    Math.Max(0, gv - fee));
            })
            .OrderByDescending(x => x.GrossVolume)
            .ToList();

        // Daily Settlement & Volume Aging (last 7 days)
        var today = DateTime.Today;
        var dailySeries = Enumerable.Range(0, 7).Select(offset =>
        {
            var day = today.AddDays(-6 + offset);
            var dayPays = paidPayments.Where(p => p.CreatedAt.Date == day).ToList();
            var gAmt = dayPays.Sum(p => p.Amount);
            var nAmt = dayPays.Sum(p => p.NetAmount > 0 ? p.NetAmount : Math.Max(0, p.Amount - p.PlatformFeeAmount - p.VatOnFeeAmount));
            return new DailyBiPoint(day.ToString("dd/MM"), gAmt, nAmt, dayPays.Count);
        }).ToList();

        // Aging of unreconciled / discrepant details
        var discrepantDetails = batches.SelectMany(b => b.Details).Where(d => d.MatchStatus != MatchStatus.Matched).ToList();
        var agingBuckets = new[]
        {
            new AgingBucket("< 24 giờ", discrepantDetails.Count(d => (DateTime.Now - d.TxnTime).TotalHours < 24), discrepantDetails.Where(d => (DateTime.Now - d.TxnTime).TotalHours < 24).Sum(d => d.Amount)),
            new AgingBucket("1 – 3 ngày", discrepantDetails.Count(d => (DateTime.Now - d.TxnTime).TotalHours >= 24 && (DateTime.Now - d.TxnTime).TotalDays <= 3), discrepantDetails.Where(d => (DateTime.Now - d.TxnTime).TotalHours >= 24 && (DateTime.Now - d.TxnTime).TotalDays <= 3).Sum(d => d.Amount)),
            new AgingBucket("3 – 7 ngày", discrepantDetails.Count(d => (DateTime.Now - d.TxnTime).TotalDays > 3 && (DateTime.Now - d.TxnTime).TotalDays <= 7), discrepantDetails.Where(d => (DateTime.Now - d.TxnTime).TotalDays > 3 && (DateTime.Now - d.TxnTime).TotalDays <= 7).Sum(d => d.Amount)),
            new AgingBucket("> 7 ngày (Quá SLA)", discrepantDetails.Count(d => (DateTime.Now - d.TxnTime).TotalDays > 7), discrepantDetails.Where(d => (DateTime.Now - d.TxnTime).TotalDays > 7).Sum(d => d.Amount))
        };

        // Settlement Aging (Paid vs SettledToBank)
        var unsettledPaid = payments.Where(p => p.Status == PayStatus.Paid).ToList();
        var settlementAging = new[]
        {
            new AgingBucket("T+0 (Hôm nay)", unsettledPaid.Count(p => (DateTime.Now - p.CreatedAt).TotalDays < 1), unsettledPaid.Where(p => (DateTime.Now - p.CreatedAt).TotalDays < 1).Sum(p => p.Amount)),
            new AgingBucket("T+1 – T+3", unsettledPaid.Count(p => (DateTime.Now - p.CreatedAt).TotalDays >= 1 && (DateTime.Now - p.CreatedAt).TotalDays <= 3), unsettledPaid.Where(p => (DateTime.Now - p.CreatedAt).TotalDays >= 1 && (DateTime.Now - p.CreatedAt).TotalDays <= 3).Sum(p => p.Amount)),
            new AgingBucket("> T+3 (Chờ cắt phiên)", unsettledPaid.Count(p => (DateTime.Now - p.CreatedAt).TotalDays > 3), unsettledPaid.Where(p => (DateTime.Now - p.CreatedAt).TotalDays > 3).Sum(p => p.Amount))
        };

        var escrowBalance = ledger.Where(a => a.BucketType == LedgerBucket.EscrowAsset).Sum(a => a.Balance);
        var availableBalance = ledger.Where(a => a.BucketType == LedgerBucket.Available).Sum(a => a.Balance);
        var reserveBalance = ledger.Where(a => a.BucketType == LedgerBucket.RollingReserve).Sum(a => a.Balance);
        var disputeHoldBalance = ledger.Where(a => a.BucketType == LedgerBucket.DisputeHold).Sum(a => a.Balance);

        var pendingBalance = ledger.Where(a => a.BucketType == LedgerBucket.PendingUnreconciled).Sum(a => a.Balance);
        var refundHoldBalance = ledger.Where(a => a.BucketType == LedgerBucket.RefundHold).Sum(a => a.Balance);
        var payoutInTransitBalance = ledger.Where(a => a.BucketType == LedgerBucket.PayoutInTransit).Sum(a => a.Balance);

        return new BiSnapshot(
            grossVolume, totalMdrAndVat, netSettledAfterFee, estimatedFeeMargin,
            refundedTotal, disputeTotal, successRate, refundRatio, disputeRatio,
            totalCount, successCount,
            escrowBalance, availableBalance, reserveBalance, disputeHoldBalance,
            pendingBalance, refundHoldBalance, payoutInTransitBalance,
            channelBreakdown, dailySeries, agingBuckets, settlementAging);
    }

    public sealed record MerchantDto(
        string? MerchantCode, string Name, string? LegalName, string? TradeName,
        string TaxCode, string? BusinessLicenseNo, string? MccCode,
        string? RepresentativeName, string? RepresentativeIdNo,
        string? KybStatus, string? RiskTier, long? SettlementScheduleId,
        decimal RollingReservePercent, int ReserveHoldDays,
        long DailyPayInLimit, long DailyPayoutLimit, string? WebhookUrl);

    public sealed record PaymentChannelConfigUpdateDto(
        string? ChannelCode, string? DisplayName, string? MethodType, string? Environment,
        string? PartnerOrTmnCode, string? AccessKey, string? EndpointUrl,
        string? ReturnUrl, string? IpnUrl,
        int? PaymentTimeoutMinutes, long? MaxSingleTxAmount, int? RoutingPriority,
        bool? IsMaintenance, bool? IsActive);

    public sealed record FeeScheduleUpdateDto(
        string? FeeName, string? ChannelCode, string? TxType, string? CalcMode,
        decimal? MdrPercent, long? FixedFeeVnd, long? MinFeeVnd, long? MaxFeeVnd,
        decimal? CostRatePercent, long? CostFixedVnd, decimal? VatPercent,
        string? FeeBearer, string? RefundFeePolicy, bool? IsActive);

    public sealed record SettlementScheduleUpdateDto(
        string? ScheduleName, string? Frequency, int? SettlementLagDays,
        string? CutOffTime, string? PayoutExecutionTime,
        bool? SkipWeekends, bool? SkipVnHolidays, long? MinPayoutThresholdVnd,
        bool? AutoGenerateSettlement, bool? AutoTriggerPayout, bool? IsActive);

    public sealed record ChannelBiRow(string Label, int TotalCount, int SuccessCount, int FailedCount, double SuccessRate, long GrossVolume, long FeeTotal, long NetVolume);
    public sealed record DailyBiPoint(string Day, long Gross, long Net, int Count);
    public sealed record AgingBucket(string Bucket, int Count, long Amount);
    public sealed record BiSnapshot(
        long GrossVolume, long TotalMdrAndVat, long NetSettledAfterFee, long EstimatedFeeMargin,
        long RefundedTotal, long DisputeTotal, double SuccessRatePercent, double RefundRatioPercent, double DisputeRatioPercent,
        int TotalTxCount, int PaidTxCount,
        long EscrowBalance, long AvailableBalance, long ReserveBalance, long DisputeHoldBalance,
        long PendingBalance, long RefundHoldBalance, long PayoutInTransitBalance,
        List<ChannelBiRow> ChannelBreakdown, List<DailyBiPoint> DailySeries, AgingBucket[] ReconcileAging, AgingBucket[] SettlementAging);
}
