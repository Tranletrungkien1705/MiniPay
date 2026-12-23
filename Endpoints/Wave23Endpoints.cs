using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;
using MiniPay.Services;
using static MiniPay.Endpoints.EnterpriseFlowEndpoints;

namespace MiniPay.Endpoints;

public static class Wave23Endpoints
{
    public static void MapWave23Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/v1").RequireAuthorization();
        var money = app.MapGroup("/api/v1").RequireMoneyRole();

        // ===== 1. SPLIT PAYOUT / MARKETPLACE DISBURSEMENT =====
        g.MapGet("/split-payouts/rules", async (AppDbContext db, ITenantContext tc, string? q, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.SplitPayoutRules.AsNoTracking().Where(r => r.OrgId == tc.OrgId).OrderBy(r => r.Id).ToListAsync();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                list = list.Where(r => r.RuleCode.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || r.RuleName.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || r.PartnerName.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return Results.Ok(Paginate(list, page, pageSize));
        });

        money.MapPost("/split-payouts/rules", async (SplitPayoutRule dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.RuleName) || string.IsNullOrWhiteSpace(dto.PartnerName))
                return Results.BadRequest(new { error = "Cần nhập Tên quy tắc và Tên đối tác nhận chia tiền." });
            var sumPct = dto.PlatformFeePct + dto.PrimaryMerchantPct + dto.PartnerSharePct;
            if (Math.Abs(sumPct - 100m) > 0.05m)
                return Results.BadRequest(new { error = $"Tổng tỷ lệ chia tiền phải bằng 100% (hiện tại: {sumPct:0.##}%)." });

            dto.Id = 0;
            dto.OrgId = tc.OrgId;
            if (string.IsNullOrWhiteSpace(dto.RuleCode))
                dto.RuleCode = $"SPL-{DateTime.Now:MMdd}-{Random.Shared.Next(100, 999)}";
            dto.CreatedAt = DateTime.Now;
            db.SplitPayoutRules.Add(dto);
            await WriteAuditAsync(db, tc.OrgId, user, "CreateSplitRule", "SplitPayoutRule", dto.RuleCode, $"Tạo quy tắc chia tiền {dto.RuleName}");
            await db.SaveChangesAsync();
            return Results.Ok(dto);
        });

        money.MapDelete("/split-payouts/rules/{id:long}", async (long id, AppDbContext db, ITenantContext tc) =>
        {
            var r = await db.SplitPayoutRules.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (r is null) return Results.NotFound();
            db.SplitPayoutRules.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true });
        });

        g.MapGet("/split-payouts", async (AppDbContext db, ITenantContext tc, string? q, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var list = await db.SplitDisbursements.AsNoTracking().Where(d => d.OrgId == tc.OrgId).OrderByDescending(d => d.CreatedAt).ToListAsync();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                list = list.Where(d => d.SplitBatchCode.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || d.RuleCode.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || d.SourceRefCode.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || d.PartnerName.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return Results.Ok(Paginate(list, page, pageSize));
        });

        money.MapPost("/split-payouts/calculate-and-disburse", async (SplitDisburseDto dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var rule = await db.SplitPayoutRules.FirstOrDefaultAsync(r => r.OrgId == tc.OrgId && r.RuleCode == dto.RuleCode && r.IsActive);
            if (rule is null) return Results.NotFound(new { error = $"Không tìm thấy quy tắc chia tiền {dto.RuleCode}." });
            if (dto.GrossAmount <= 0) return Results.BadRequest(new { error = "Số tiền chia phải > 0 VND." });

            var platformFee = (long)Math.Round(dto.GrossAmount * rule.PlatformFeePct / 100m, MidpointRounding.AwayFromZero);
            var partnerAmt = (long)Math.Round(dto.GrossAmount * rule.PartnerSharePct / 100m, MidpointRounding.AwayFromZero);
            var primaryAmt = Math.Max(0, dto.GrossAmount - platformFee - partnerAmt);

            var actor = GetActorEmail(user);
            var sourceRef = dto.SourceRefCode?.Trim() ?? "";
            var code = $"SPB-{DateTime.Now:yyyyMMdd}-{Random.Shared.Next(100, 999)}";
            long? primaryPoId = null;
            long? partnerPoId = null;

            await using var tx = await db.Database.BeginTransactionAsync();
            if (dto.ExecuteNow)
            {
                if (sourceRef.Length == 0)
                    return Results.BadRequest(new { error = "Cần mã chứng từ nguồn để giải ngân (mỗi chứng từ chỉ chi một lần)." });
                var paid = await db.SplitDisbursements.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.OrgId == tc.OrgId && x.SourceRefCode == sourceRef && x.Status == "Disbursed");
                if (paid is not null)
                    return paid.RuleCode == rule.RuleCode && paid.GrossAmount == dto.GrossAmount
                        ? Results.Ok(new { item = paid, duplicate = true, msg = $"Chứng từ {sourceRef} đã giải ngân ở lô {paid.SplitBatchCode}, không chi thêm." })
                        : Results.Conflict(new { error = $"Chứng từ {sourceRef} đã giải ngân ở lô {paid.SplitBatchCode}. Không thể chi lần hai." });
                // Mã lô sinh từ chứng từ: hai lệnh cùng lúc va vào khóa duy nhất của SplitBatchCode, lệnh sau nhận 409.
                code = $"SPB-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{tc.OrgId:N}|{sourceRef}")))[..16]}";

                var bankAcc = await db.BankAccounts.Where(a => a.OrgId == tc.OrgId && a.Purpose == "Payout" && a.IsActive)
                    .OrderByDescending(a => a.IsDefault).FirstOrDefaultAsync();
                if (bankAcc is null || string.IsNullOrWhiteSpace(bankAcc.AccountNumber))
                    return Results.BadRequest(new { error = "Chưa khai báo tài khoản nhận tiền (Payout) của đơn vị." });
                if (string.IsNullOrWhiteSpace(rule.PartnerAccountNo))
                    return Results.BadRequest(new { error = $"Quy tắc {rule.RuleCode} chưa có số tài khoản đối tác." });

                var poMerchant = new PayoutOrder
                {
                    OrgId = tc.OrgId,
                    PayoutCode = $"PO-SP1-{DateTime.Now:HHmmss}-{Random.Shared.Next(10, 99)}",
                    PayoutType = "SplitPrimary",
                    Amount = primaryAmt,
                    FeeAmount = 3_300,
                    DestBankCode = bankAcc.BankCode,
                    DestBankBin = bankAcc.BankBin,
                    DestAccountNo = bankAcc.AccountNumber,
                    DestAccountName = bankAcc.AccountHolderName,
                    Remark = $"CHIA TIEN MERCHANT {code}",
                    Channel = primaryAmt > 499_999_999 ? "CITAD" : "NAPAS247",
                    BankTraceNo = $"NP247-SP1-{Random.Shared.Next(100000, 999999)}",
                    Status = PayoutStatus.Succeeded,
                    RequiresTwoFactor = primaryAmt >= 10_000_000,
                    MakerUser = actor,
                    CreatedAt = DateTime.Now,
                    ApprovedAt = DateTime.Now,
                    ExecutedAt = DateTime.Now
                };
                var poPartner = new PayoutOrder
                {
                    OrgId = tc.OrgId,
                    PayoutCode = $"PO-SP2-{DateTime.Now:HHmmss}-{Random.Shared.Next(10, 99)}",
                    PayoutType = "SplitPartner",
                    Amount = partnerAmt,
                    FeeAmount = 3_300,
                    DestBankCode = rule.PartnerBankCode,
                    DestBankBin = rule.PartnerBankBin,
                    DestAccountNo = rule.PartnerAccountNo,
                    DestAccountName = string.IsNullOrWhiteSpace(rule.PartnerAccountName) ? rule.PartnerName.ToUpperInvariant() : rule.PartnerAccountName,
                    Remark = $"CHIA TIEN DOI TAC {code}",
                    Channel = partnerAmt > 499_999_999 ? "CITAD" : "NAPAS247",
                    BankTraceNo = $"NP247-SP2-{Random.Shared.Next(100000, 999999)}",
                    Status = PayoutStatus.Succeeded,
                    RequiresTwoFactor = partnerAmt >= 10_000_000,
                    MakerUser = actor,
                    CreatedAt = DateTime.Now,
                    ApprovedAt = DateTime.Now,
                    ExecutedAt = DateTime.Now
                };
                db.PayoutOrders.AddRange(poMerchant, poPartner);
                await db.SaveChangesAsync();
                primaryPoId = poMerchant.Id;
                partnerPoId = poPartner.Id;

                await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.PlatformFeeRevenue, "Credit", platformFee, "SplitDisbursement", code, $"Phí sàn Marketplace {code}", actor);
                await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.Available, "Debit", primaryAmt + partnerAmt, "SplitDisbursement", code, $"Giải ngân đa bên {code}", actor);
            }

            var item = new SplitDisbursement
            {
                OrgId = tc.OrgId,
                SplitBatchCode = code,
                RuleCode = rule.RuleCode,
                SourceRefType = string.IsNullOrWhiteSpace(dto.SourceRefType) ? "PaymentIntent" : dto.SourceRefType!,
                SourceRefCode = sourceRef.Length == 0 ? $"TXN-{DateTime.Now:HHmmss}" : sourceRef,
                GrossAmount = dto.GrossAmount,
                PlatformFeeAmount = platformFee,
                PrimaryMerchantAmount = primaryAmt,
                PartnerShareAmount = partnerAmt,
                PartnerName = rule.PartnerName,
                PrimaryPayoutOrderId = primaryPoId,
                PartnerPayoutOrderId = partnerPoId,
                Status = dto.ExecuteNow ? "Disbursed" : "Calculated",
                CreatedBy = actor,
                CreatedAt = DateTime.Now,
                DisbursedAt = dto.ExecuteNow ? DateTime.Now : null
            };
            db.SplitDisbursements.Add(item);
            await WriteAuditAsync(db, tc.OrgId, user, "SplitDisburse", "SplitDisbursement", code, $"Chia {dto.GrossAmount:N0}đ -> Merchant {primaryAmt:N0}đ / Đối tác {partnerAmt:N0}đ / Phí {platformFee:N0}đ");
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            return Results.Ok(new
            {
                item,
                msg = dto.ExecuteNow
                    ? $"Đã chia & giải ngân {code}: Merchant {primaryAmt:N0}đ, Đối tác {partnerAmt:N0}đ, Phí sàn {platformFee:N0}đ."
                    : $"Đã tính bảng chia {code} (Chưa giải ngân)."
            });
        });

        g.MapGet("/split-payouts/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.SplitDisbursements.AsNoTracking().Where(x => x.OrgId == tc.OrgId).OrderByDescending(x => x.CreatedAt).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("ChiaTienMarketplace",
                ["Mã lô chia", "Quy tắc", "Chứng từ nguồn", "Gross (VND)", "Phí sàn (VND)", "Merchant chính (VND)", "Đối tác phụ (VND)", "Tên đối tác", "Trạng thái", "Ngày tạo"],
                rows.Select(x => new object?[] { x.SplitBatchCode, x.RuleCode, x.SourceRefCode, x.GrossAmount, x.PlatformFeeAmount, x.PrimaryMerchantAmount, x.PartnerShareAmount, x.PartnerName, x.Status, x.CreatedAt.ToString("yyyy-MM-dd HH:mm") }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-split-payouts-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/split-payouts/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.SplitDisbursements.AsNoTracking().Where(x => x.OrgId == tc.OrgId).OrderByDescending(x => x.CreatedAt).ToListAsync();
            var bytes = exp.BuildTablePdf(
                "BÁO CÁO CHIA TIỀN MARKETPLACE ĐA BÊN (SPLIT PAYOUTS)",
                $"Tổng lô chia: {rows.Count} | Tổng Gross: {rows.Sum(x => x.GrossAmount):N0} đ",
                [("TỔNG GROSS", $"{rows.Sum(x => x.GrossAmount):N0} đ", "#0F766E"), ("MERCHANT CHÍNH", $"{rows.Sum(x => x.PrimaryMerchantAmount):N0} đ", "#059669"), ("CHIA ĐỐI TÁC", $"{rows.Sum(x => x.PartnerShareAmount):N0} đ", "#0284C7"), ("PHÍ SÀN", $"{rows.Sum(x => x.PlatformFeeAmount):N0} đ", "#B45309")],
                ["Mã lô", "Quy tắc", "Nguồn", "Gross", "Merchant", "Đối tác", "Phí sàn", "Trạng thái"],
                [1.4, 1.2, 1.3, 1.2, 1.2, 1.2, 1.0, 0.9],
                [false, false, false, true, true, true, true, false],
                rows.Select(x => new[] { x.SplitBatchCode, x.RuleCode, x.SourceRefCode, $"{x.GrossAmount:N0}", $"{x.PrimaryMerchantAmount:N0}", $"{x.PartnerShareAmount:N0}", $"{x.PlatformFeeAmount:N0}", x.Status }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-split-payouts-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== 2. ESCROW & ROLLING RESERVE LEDGER =====
        g.MapGet("/escrow/reserves", async (AppDbContext db, ITenantContext tc, string? status, string? q, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var all = await db.RollingReserveHolds.AsNoTracking().Where(x => x.OrgId == tc.OrgId).OrderByDescending(x => x.CreatedAt).ToListAsync();
            foreach (var h in all.Where(x => x.Status == "Held" && x.ReleaseDueAt <= DateTime.Now))
                h.Status = "Matured";

            var ledger = await db.LedgerAccounts.AsNoTracking().Where(a => a.OrgId == tc.OrgId || a.OrgId == null).ToListAsync();
            var escrowAsset = ledger.Where(a => a.BucketType == LedgerBucket.EscrowAsset).Sum(a => a.Balance);
            var availableBal = ledger.Where(a => a.BucketType == LedgerBucket.Available).Sum(a => a.Balance);
            var reserveBal = ledger.Where(a => a.BucketType == LedgerBucket.RollingReserve).Sum(a => a.Balance);
            var disputeBal = ledger.Where(a => a.BucketType == LedgerBucket.DisputeHold).Sum(a => a.Balance);
            var pendingBal = ledger.Where(a => a.BucketType == LedgerBucket.PendingUnreconciled).Sum(a => a.Balance);

            var filtered = all.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(status))
                filtered = filtered.Where(x => x.Status.Equals(status, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                filtered = filtered.Where(x => x.HoldCode.Contains(ql, StringComparison.OrdinalIgnoreCase) || x.SettlementBatchCode.Contains(ql, StringComparison.OrdinalIgnoreCase));
            }
            var paged = Paginate(filtered, page, pageSize);

            return Results.Ok(new
            {
                summary = new
                {
                    escrowAsset,
                    availableBalance = availableBal,
                    rollingReserveBalance = reserveBal,
                    disputeHoldBalance = disputeBal,
                    pendingUnreconciledBalance = pendingBal,
                    heldTotal = all.Where(x => x.Status == "Held").Sum(x => x.HoldAmount),
                    maturedTotal = all.Where(x => x.Status == "Matured").Sum(x => x.HoldAmount),
                    releasedTotal = all.Where(x => x.Status == "Released").Sum(x => x.HoldAmount),
                    maturedCount = all.Count(x => x.Status == "Matured")
                },
                reserves = paged
            });
        });

        money.MapPost("/escrow/reserves/{id:long}/release", async (long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var hold = await db.RollingReserveHolds.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (hold is null) return Results.NotFound(new { error = "Không tìm thấy khoản ký quỹ." });
            if (hold.Status == "Released") return Results.BadRequest(new { error = "Khoản ký quỹ này đã được giải tỏa trước đó." });

            var actor = GetActorEmail(user);
            var jrn = $"JRN-REL-{DateTime.Now:yyyyMMddHHmm}";
            hold.Status = "Released";
            hold.ReleasedAt = DateTime.Now;
            hold.ReleasedBy = actor;
            hold.JournalBatchId = jrn;

            await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.RollingReserve, "Debit", hold.HoldAmount, "RollingReserveHold", hold.HoldCode, $"Giải tỏa ký quỹ đáo hạn {hold.HoldCode}", actor);
            await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.Available, "Credit", hold.HoldAmount, "RollingReserveHold", hold.HoldCode, $"Chuyển số dư khả dụng từ ký quỹ {hold.HoldCode}", actor);
            await WriteAuditAsync(db, tc.OrgId, user, "ReleaseReserve", "RollingReserveHold", hold.HoldCode, $"Giải tỏa {hold.HoldAmount:N0}đ về AvailableBalance");
            await db.SaveChangesAsync();

            return Results.Ok(new { hold, msg = $"Đã giải tỏa {hold.HoldAmount:N0} đ từ Rolling Reserve về Số dư Khả dụng." });
        });

        money.MapPost("/escrow/reserves/release-matured", async (AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var matured = await db.RollingReserveHolds
                .Where(x => x.OrgId == tc.OrgId && x.Status != "Released" && x.ReleaseDueAt <= DateTime.Now)
                .ToListAsync();
            if (matured.Count == 0)
                return Results.Ok(new { releasedCount = 0, releasedAmount = 0L, msg = "Không có khoản ký quỹ đáo hạn nào cần giải tỏa." });

            var actor = GetActorEmail(user);
            long total = 0;
            foreach (var h in matured)
            {
                h.Status = "Released";
                h.ReleasedAt = DateTime.Now;
                h.ReleasedBy = actor;
                h.JournalBatchId = $"JRN-REL-{DateTime.Now:HHmmss}-{h.Id}";
                total += h.HoldAmount;
                await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.RollingReserve, "Debit", h.HoldAmount, "RollingReserveHold", h.HoldCode, $"Auto-release ký quỹ đáo hạn {h.HoldCode}", actor);
                await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.Available, "Credit", h.HoldAmount, "RollingReserveHold", h.HoldCode, $"Cộng Available từ giải tỏa ký quỹ {h.HoldCode}", actor);
            }
            await WriteAuditAsync(db, tc.OrgId, user, "BatchReleaseReserve", "RollingReserveHold", "BATCH", $"Giải tỏa {matured.Count} khoản đáo hạn = {total:N0}đ");
            await db.SaveChangesAsync();

            return Results.Ok(new { releasedCount = matured.Count, releasedAmount = total, msg = $"Đã giải tỏa {matured.Count} khoản ký quỹ đáo hạn ({total:N0} đ)." });
        });

        money.MapPost("/escrow/reconcile-statement", async (EscrowReconcileDto dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var accounts = await db.LedgerAccounts.AsNoTracking().Where(a => a.OrgId == tc.OrgId || a.OrgId == null).ToListAsync();
            var escrowBook = accounts.Where(a => a.BucketType == LedgerBucket.EscrowAsset).Sum(a => a.Balance);
            var merchantLiability = accounts.Where(a => a.BucketType is LedgerBucket.Available or LedgerBucket.PendingUnreconciled or LedgerBucket.RollingReserve or LedgerBucket.DisputeHold or LedgerBucket.RefundHold or LedgerBucket.PayoutInTransit).Sum(a => a.Balance);
            var variance = dto.ActualBankClosingBalance - escrowBook;
            var compliant = variance == 0;

            await WriteAuditAsync(db, tc.OrgId, user, "EscrowBalanceCheck", "LedgerAccount", "ESCROW", $"Sao kê NH: {dto.ActualBankClosingBalance:N0}đ vs Sổ cái Escrow: {escrowBook:N0}đ (Chênh lệch: {variance:N0}đ)");
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                actualBankClosingBalance = dto.ActualBankClosingBalance,
                escrowBookBalance = escrowBook,
                merchantLiability,
                variance,
                compliant,
                verdict = compliant
                    ? "Cân đối chuẩn TT 40/2024/TT-NHNN (Chênh lệch = 0 đ)"
                    : $"Cảnh báo lệch tài khoản đảm bảo Escrow: {variance:+#,##0;-#,##0;0} đ"
            });
        });

        g.MapGet("/escrow/reserves/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.RollingReserveHolds.AsNoTracking().Where(x => x.OrgId == tc.OrgId).OrderByDescending(x => x.CreatedAt).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("KyQuyRollingReserve",
                ["Mã ký quỹ", "Mã kỳ QT", "Số tiền giữ (VND)", "% Reserve", "Số ngày giữ", "Ngày đáo hạn", "Trạng thái", "Ngày giải tỏa", "Người duyệt"],
                rows.Select(x => new object?[] { x.HoldCode, x.SettlementBatchCode, x.HoldAmount, x.ReservePercent, x.HoldDays, x.ReleaseDueAt.ToString("yyyy-MM-dd"), x.Status, x.ReleasedAt?.ToString("yyyy-MM-dd HH:mm") ?? "-", x.ReleasedBy ?? "-" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-rolling-reserve-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/escrow/reserves/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.RollingReserveHolds.AsNoTracking().Where(x => x.OrgId == tc.OrgId).OrderByDescending(x => x.CreatedAt).ToListAsync();
            var bytes = exp.BuildTablePdf(
                "SỔ THEO DÕI KÝ QUỸ DỰ PHÒNG (ROLLING RESERVE LEDGER)",
                $"Tổng khoản: {rows.Count} | Đang giữ: {rows.Where(x => x.Status != "Released").Sum(x => x.HoldAmount):N0} đ",
                [("TỔNG KHOẢN", rows.Count.ToString(), "#0F766E"), ("ĐANG GIỮ", $"{rows.Where(x => x.Status == "Held").Sum(x => x.HoldAmount):N0} đ", "#B45309"), ("ĐÁO HẠN CHỜ MỞ", $"{rows.Where(x => x.Status == "Matured" || (x.Status == "Held" && x.ReleaseDueAt <= DateTime.Now)).Sum(x => x.HoldAmount):N0} đ", "#DC2626"), ("ĐÃ GIẢI TỎA", $"{rows.Where(x => x.Status == "Released").Sum(x => x.HoldAmount):N0} đ", "#059669")],
                ["Mã ký quỹ", "Kỳ QT", "Số tiền (VND)", "%", "Ngày giữ", "Đáo hạn", "Trạng thái"],
                [1.4, 1.4, 1.3, 0.7, 0.8, 1.2, 1.1],
                [false, false, true, true, true, false, false],
                rows.Select(x => new[] { x.HoldCode, x.SettlementBatchCode, $"{x.HoldAmount:N0}", $"{x.ReservePercent:0.##}%", $"{x.HoldDays}d", x.ReleaseDueAt.ToString("dd/MM/yyyy"), x.Status }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-rolling-reserve-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== 3. OUTBOUND WEBHOOK DELIVERY SIMULATOR & RETRY LOG =====
        g.MapGet("/webhooks/outbound", async (AppDbContext db, ITenantContext tc, string? status, string? eventType, string? q, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var query = db.OutboundWebhookLogs.Where(w => w.OrgId == tc.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(w => w.Status == status);
            if (!string.IsNullOrWhiteSpace(eventType)) query = query.Where(w => w.EventType == eventType);
            var list = await query.OrderByDescending(w => w.CreatedAt).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                list = list.Where(w => w.EventCode.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || w.RefId.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || w.TargetUrl.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return Results.Ok(Paginate(list, page, pageSize));
        });

        g.MapPost("/webhooks/simulate", async (SimulateWebhookDto dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var org = await db.Orgs.FirstOrDefaultAsync(o => o.Id == tc.OrgId);
            var eventType = string.IsNullOrWhiteSpace(dto.EventType) ? "payment.paid" : dto.EventType.Trim();
            var refId = string.IsNullOrWhiteSpace(dto.RefId) ? $"TXN-{DateTime.Now:HHmmss}" : dto.RefId.Trim();
            var targetUrl = string.IsNullOrWhiteSpace(dto.TargetUrl) ? (org?.WebhookUrl ?? "https://merchant.demo.vn/webhooks/minipay") : dto.TargetUrl.Trim();
            var payload = JsonSerializer.Serialize(new
            {
                @event = eventType,
                refId,
                merchantCode = org?.MerchantCode ?? "MC-STD-001",
                amount = dto.Amount > 0 ? dto.Amount : 2_500_000,
                timestamp = DateTime.UtcNow.ToString("O")
            });
            var sig = ComputeHmacSha256(org?.ApiKey ?? "demo-pay", payload);
            var simCode = dto.SimulateHttpStatus is 200 or 500 or 504 ? dto.SimulateHttpStatus : 200;
            var delivered = simCode == 200;

            var log = new OutboundWebhookLog
            {
                OrgId = tc.OrgId,
                EventCode = $"WH-{DateTime.Now:yyyyMMdd}-{Random.Shared.Next(100, 999)}",
                EventType = eventType,
                RefId = refId,
                TargetUrl = targetUrl,
                PayloadJson = payload,
                Signature = sig,
                AttemptCount = 1,
                MaxAttempts = 5,
                Status = delivered ? "Delivered" : "Retrying",
                HttpStatusCode = simCode,
                LatencyMs = delivered ? Random.Shared.Next(28, 95) : 5000,
                ResponseBody = delivered ? "{\"ok\":true,\"ack\":\"HMAC verified\"}" : $"Simulated HTTP {simCode} downstream error",
                NextRetryAt = delivered ? null : DateTime.Now.AddSeconds(30),
                CreatedAt = DateTime.Now,
                LastAttemptAt = DateTime.Now
            };
            db.OutboundWebhookLogs.Add(log);
            await WriteAuditAsync(db, tc.OrgId, user, "SimulateWebhook", "OutboundWebhookLog", log.EventCode, $"Gửi mô phỏng {eventType} -> HTTP {simCode}");
            await db.SaveChangesAsync();

            return Results.Ok(new { log, msg = delivered ? $"Đã gửi webhook {log.EventCode} thành công (HTTP 200)." : $"Webhook {log.EventCode} nhận HTTP {simCode}, đã xếp hàng Retry." });
        });

        g.MapPost("/webhooks/outbound/{id:long}/retry", async (long id, RetryWebhookDto? dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var log = await db.OutboundWebhookLogs.FirstOrDefaultAsync(w => w.Id == id && w.OrgId == tc.OrgId);
            if (log is null) return Results.NotFound(new { error = "Không tìm thấy bản ghi Webhook." });

            log.AttemptCount++;
            log.LastAttemptAt = DateTime.Now;
            var failAgain = dto?.ForceFail == true;
            if (failAgain)
            {
                var exhausted = log.AttemptCount >= log.MaxAttempts;
                log.Status = exhausted ? "DeadLetter" : "Retrying";
                log.HttpStatusCode = 504;
                log.ResponseBody = "Downstream timeout during retry";
                int[] backoffSec = [10, 30, 120, 600, 3600];
                var sec = backoffSec[Math.Min(log.AttemptCount - 1, backoffSec.Length - 1)];
                log.NextRetryAt = exhausted ? null : DateTime.Now.AddSeconds(sec);
            }
            else
            {
                log.Status = "Delivered";
                log.HttpStatusCode = 200;
                log.LatencyMs = Random.Shared.Next(25, 80);
                log.ResponseBody = "{\"ok\":true,\"retryAck\":true}";
                log.NextRetryAt = null;
            }
            await WriteAuditAsync(db, tc.OrgId, user, "RetryWebhook", "OutboundWebhookLog", log.EventCode, $"Retry lần #{log.AttemptCount} -> {log.Status} (HTTP {log.HttpStatusCode})");
            await db.SaveChangesAsync();

            return Results.Ok(new { log, msg = $"Retry lần #{log.AttemptCount} hoàn tất: {log.Status} (HTTP {log.HttpStatusCode})." });
        });

        g.MapGet("/webhooks/outbound/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.OutboundWebhookLogs.AsNoTracking().Where(w => w.OrgId == tc.OrgId).OrderByDescending(w => w.CreatedAt).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("OutboundWebhooks",
                ["Mã sự kiện", "Loại sự kiện", "Mã chứng từ", "URL đích", "Chữ ký HMAC-SHA256", "Số lần thử", "HTTP", "Độ trễ (ms)", "Trạng thái", "Lần thử cuối"],
                rows.Select(w => new object?[] { w.EventCode, w.EventType, w.RefId, w.TargetUrl, w.Signature, w.AttemptCount, w.HttpStatusCode, w.LatencyMs, w.Status, w.LastAttemptAt?.ToString("yyyy-MM-dd HH:mm") ?? "-" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-webhooks-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/webhooks/outbound/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.OutboundWebhookLogs.AsNoTracking().Where(w => w.OrgId == tc.OrgId).OrderByDescending(w => w.CreatedAt).ToListAsync();
            var bytes = exp.BuildTablePdf(
                "NHẬT KÝ GỬI OUTBOUND WEBHOOK & RETRY LOG",
                $"Tổng sự kiện: {rows.Count} | Thành công: {rows.Count(w => w.Status == "Delivered")}",
                [("TỔNG SỰ KIỆN", rows.Count.ToString(), "#0F766E"), ("DELIVERED", rows.Count(w => w.Status == "Delivered").ToString(), "#059669"), ("RETRYING / FAILED", rows.Count(w => w.Status is "Retrying" or "Failed").ToString(), "#B45309"), ("DEAD LETTER", rows.Count(w => w.Status == "DeadLetter").ToString(), "#DC2626")],
                ["Mã sự kiện", "Loại", "Tham chiếu", "Target URL", "Lần thử", "HTTP", "Trạng thái"],
                [1.4, 1.3, 1.3, 2.4, 0.7, 0.7, 1.1],
                [false, false, false, false, true, true, false],
                rows.Select(w => new[] { w.EventCode, w.EventType, w.RefId, w.TargetUrl, $"{w.AttemptCount}/{w.MaxAttempts}", w.HttpStatusCode.ToString(), w.Status }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-webhooks-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== 4. AUTOMATED BANK FEE AUDIT & DISPUTE EVIDENCE PACK =====
        g.MapGet("/fee-audit", async (AppDbContext db, ITenantContext tc, string? status, string? q, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            var all = await db.BankFeeAuditItems.AsNoTracking().Where(a => a.OrgId == tc.OrgId).OrderByDescending(a => a.AuditedAt).ToListAsync();
            var filtered = all.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(status)) filtered = filtered.Where(a => a.AuditStatus.Equals(status, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                filtered = filtered.Where(a => a.AuditCode.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || a.PaymentTxnRef.Contains(ql, StringComparison.OrdinalIgnoreCase)
                    || a.BankCode.Contains(ql, StringComparison.OrdinalIgnoreCase));
            }
            return Results.Ok(new
            {
                summary = new
                {
                    totalAudited = all.Count,
                    matchedCount = all.Count(x => x.AuditStatus == "Matched"),
                    overchargedCount = all.Count(x => x.AuditStatus == "Overcharged"),
                    totalVarianceVnd = all.Sum(x => x.VarianceVnd)
                },
                items = Paginate(filtered, page, pageSize)
            });
        });

        money.MapPost("/fee-audit/run", async (AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var payments = await db.Payments.AsNoTracking()
                .Where(p => p.OrgId == tc.OrgId && (p.Status == PayStatus.Paid || p.Status == PayStatus.SettledToBank))
                .OrderByDescending(p => p.CreatedAt).Take(12).ToListAsync();
            var existingRefs = (await db.BankFeeAuditItems.AsNoTracking().Where(a => a.OrgId == tc.OrgId).Select(a => a.PaymentTxnRef).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            int created = 0;
            foreach (var p in payments)
            {
                if (existingRefs.Contains(p.TxnRef)) continue;
                var channel = VietQrService.MapProviderToChannel(p.Provider);
                var (expectedFee, _, _) = await VietQrService.ComputeMdrAsync(db, tc.OrgId, p.Provider, p.Amount);
                var cogs = (long)Math.Round(expectedFee * 0.55m, MidpointRounding.AwayFromZero);
                var actual = p.PlatformFeeAmount > 0 ? p.PlatformFeeAmount : expectedFee;
                var variance = actual - expectedFee;
                var status = variance > 0 ? "Overcharged" : variance < 0 ? "Undercharged" : "Matched";
                db.BankFeeAuditItems.Add(new BankFeeAuditItem
                {
                    OrgId = tc.OrgId,
                    AuditCode = $"AUD-{DateTime.Now:MMdd}-{Random.Shared.Next(1000, 9999)}",
                    PaymentTxnRef = p.TxnRef,
                    BankCode = p.BankCode ?? "VCB",
                    ChannelCode = channel,
                    TxAmount = p.Amount,
                    ExpectedFeeVnd = expectedFee,
                    ExpectedCogsVnd = cogs,
                    ActualChargedFeeVnd = actual,
                    VarianceVnd = variance,
                    AuditStatus = status,
                    Note = variance == 0 ? "Phí thu thực tế khớp chuẩn biểu phí MDR" : $"Phát hiện chênh lệch phí {variance:+#,##0;-#,##0} đ",
                    AuditedAt = DateTime.Now
                });
                created++;
            }
            await WriteAuditAsync(db, tc.OrgId, user, "RunBankFeeAudit", "BankFeeAuditItem", "BATCH", $"Kiểm toán tự động {created} giao dịch mới");
            await db.SaveChangesAsync();
            return Results.Ok(new { created, msg = $"Đã chạy kiểm toán phí tự động (bổ sung {created} dòng đối chiếu mới)." });
        });

        money.MapPost("/fee-audit/{id:long}/resolve", async (long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var item = await db.BankFeeAuditItems.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (item is null) return Results.NotFound();
            item.AuditStatus = "Resolved";
            item.Note = $"[Đã xử lý truy thu/điều chỉnh bởi {GetActorEmail(user)}] {item.Note}";
            await WriteAuditAsync(db, tc.OrgId, user, "ResolveFeeVariance", "BankFeeAuditItem", item.AuditCode, $"Xử lý chênh lệch phí {item.VarianceVnd:N0}đ");
            await db.SaveChangesAsync();
            return Results.Ok(new { item, msg = $"Đã xác nhận xử lý sai lệch phí {item.AuditCode}." });
        });

        g.MapGet("/fee-audit/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.BankFeeAuditItems.AsNoTracking().Where(a => a.OrgId == tc.OrgId).OrderByDescending(a => a.AuditedAt).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("KiemToanPhiNganHang",
                ["Mã kiểm toán", "Mã GD", "NH", "Kênh", "Giá trị GD", "Phí chuẩn MDR", "Giá vốn COGS", "Phí thực thu", "Chênh lệch", "Trạng thái", "Ghi chú"],
                rows.Select(a => new object?[] { a.AuditCode, a.PaymentTxnRef, a.BankCode, a.ChannelCode, a.TxAmount, a.ExpectedFeeVnd, a.ExpectedCogsVnd, a.ActualChargedFeeVnd, a.VarianceVnd, a.AuditStatus, a.Note }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-fee-audit-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/fee-audit/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.BankFeeAuditItems.AsNoTracking().Where(a => a.OrgId == tc.OrgId).OrderByDescending(a => a.AuditedAt).ToListAsync();
            var bytes = exp.BuildTablePdf(
                "BÁO CÁO KIỂM TOÁN TỰ ĐỘNG PHÍ NGÂN HÀNG & MDR",
                $"Tổng GD kiểm toán: {rows.Count} | Tổng chênh lệch phát hiện: {rows.Sum(x => x.VarianceVnd):N0} đ",
                [("ĐÃ KIỂM TOÁN", rows.Count.ToString(), "#0F766E"), ("KHỚP CHUẨN", rows.Count(x => x.AuditStatus == "Matched").ToString(), "#059669"), ("VƯỢT TRẦN / THU THỪA", rows.Count(x => x.AuditStatus == "Overcharged").ToString(), "#DC2626"), ("TỔNG CHÊNH LỆCH", $"{rows.Sum(x => x.VarianceVnd):N0} đ", "#B45309")],
                ["Mã Audit", "Mã GD", "NH", "Kênh", "GD (VND)", "Phí chuẩn", "Thực thu", "Chênh lệch", "Trạng thái"],
                [1.3, 1.4, 0.7, 0.9, 1.3, 1.1, 1.1, 1.0, 1.0],
                [false, false, false, false, true, true, true, true, false],
                rows.Select(a => new[] { a.AuditCode, a.PaymentTxnRef, a.BankCode, a.ChannelCode, $"{a.TxAmount:N0}", $"{a.ExpectedFeeVnd:N0}", $"{a.ActualChargedFeeVnd:N0}", $"{a.VarianceVnd:N0}", a.AuditStatus }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-fee-audit-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // Chargeback Evidence Pack
        g.MapGet("/chargebacks/{id:long}/evidences", async (long id, AppDbContext db, ITenantContext tc) =>
        {
            var cb = await db.ChargebackCases.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (cb is null) return Results.NotFound();
            var items = await db.ChargebackEvidences.Where(e => e.ChargebackCaseId == id && e.OrgId == tc.OrgId)
                .OrderByDescending(e => e.UploadedAt).AsNoTracking().ToListAsync();
            return Results.Ok(new { caseCode = cb.CaseCode, items });
        });

        g.MapPost("/chargebacks/{id:long}/evidences", async (long id, AddEvidenceDto dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var cb = await db.ChargebackCases.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (cb is null) return Results.NotFound(new { error = "Không tìm thấy hồ sơ tranh chấp." });
            if (string.IsNullOrWhiteSpace(dto.FileName)) return Results.BadRequest(new { error = "Cần tên tệp chứng từ." });

            var ev = new ChargebackEvidence
            {
                OrgId = tc.OrgId,
                ChargebackCaseId = id,
                EvidenceCode = $"EVD-{DateTime.Now:yyyyMMdd}-{Random.Shared.Next(100, 999)}",
                DocumentType = string.IsNullOrWhiteSpace(dto.DocumentType) ? "InvoiceTT78" : dto.DocumentType.Trim(),
                FileName = dto.FileName.Trim(),
                Summary = string.IsNullOrWhiteSpace(dto.Summary) ? "Chứng từ bổ sung kháng cáo Chargeback" : dto.Summary.Trim(),
                UploadedBy = GetActorEmail(user),
                UploadedAt = DateTime.Now
            };
            db.ChargebackEvidences.Add(ev);
            await WriteAuditAsync(db, tc.OrgId, user, "AddDisputeEvidence", "ChargebackCase", cb.CaseCode, $"Đính kèm chứng từ {ev.FileName}");
            await db.SaveChangesAsync();
            return Results.Ok(new { ev, msg = $"Đã đính kèm chứng từ {ev.FileName} vào bộ hồ sơ {cb.CaseCode}." });
        });

        g.MapGet("/chargebacks/{id:long}/evidence-pack.pdf", async (long id, AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var cb = await db.ChargebackCases.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (cb is null) return Results.NotFound();
            var pay = await db.Payments.FirstOrDefaultAsync(p => p.Id == cb.PaymentIntentId);
            var evs = await db.ChargebackEvidences.Where(e => e.ChargebackCaseId == id && e.OrgId == tc.OrgId)
                .OrderBy(e => e.UploadedAt).AsNoTracking().ToListAsync();

            var bytes = exp.BuildTablePdf(
                $"BỘ HỒ SƠ CHỨNG TỪ KHÁNG CÁO TRANH CHẤP — {cb.CaseCode}",
                $"Mã tra soát NH: {cb.NetworkCaseRef} | GD gốc: {pay?.TxnRef ?? "-"} | Lý do: {cb.ReasonCode} | Hạn SLA: {cb.SlaDeadlineAt:dd/MM/yyyy}",
                [("SỐ TIỀN TRANH CHẤP", $"{cb.DisputeAmount:N0} đ", "#DC2626"), ("GIÁ TRỊ GD GỐC", $"{(pay?.Amount ?? cb.DisputeAmount):N0} đ", "#0F766E"), ("SỐ CHỨNG TỪ ĐÍNH KÈM", evs.Count.ToString(), "#0284C7"), ("TRẠNG THÁI", cb.Status.ToString(), "#B45309")],
                ["Mã chứng từ", "Loại tài liệu", "Tên tệp đính kèm", "Nội dung chứng minh", "Người tải lên", "Ngày nộp"],
                [1.3, 1.2, 2.0, 2.8, 1.3, 1.1],
                [false, false, false, false, false, false],
                evs.Select(e => new[] { e.EvidenceCode, e.DocumentType, e.FileName, e.Summary, e.UploadedBy, e.UploadedAt.ToString("dd/MM/yy HH:mm") }).ToList());

            return Results.File(bytes, "application/pdf", $"minipay-evidence-pack-{cb.CaseCode}.pdf");
        });
    }

    private static string ComputeHmacSha256(string secret, string payload)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var dataBytes = Encoding.UTF8.GetBytes(payload);
        var hash = HMACSHA256.HashData(keyBytes, dataBytes);
        return "sha256=" + Convert.ToHexString(hash).ToLowerInvariant();
    }
}

public sealed record SplitDisburseDto(string RuleCode, long GrossAmount, string? SourceRefType, string? SourceRefCode, bool ExecuteNow = true);
public sealed record EscrowReconcileDto(long ActualBankClosingBalance);
public sealed record SimulateWebhookDto(string? EventType, string? RefId, string? TargetUrl, long Amount = 2_500_000, int SimulateHttpStatus = 200);
public sealed record RetryWebhookDto(bool ForceFail = false);
public sealed record AddEvidenceDto(string? DocumentType, string FileName, string? Summary);
