using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;
using MiniPay.Services;

namespace MiniPay.Endpoints;

public static class EnterpriseFlowEndpoints
{
    public static void MapEnterpriseFlowEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/v1").RequireAuthorization();
        var money = app.MapGroup("/api/v1").RequireMoneyRole();

        // ===== 1. PAYMENTS STATE MACHINE =====
        g.MapGet("/payments", async (
            AppDbContext db, ITenantContext tc,
            string? status, string? provider, string? q,
            int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            page = Math.Max(1, page);

            var query = db.Payments.Where(p => p.OrgId == tc.OrgId);
            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<PayStatus>(status, true, out var st))
                query = query.Where(p => p.Status == st);
            if (!string.IsNullOrWhiteSpace(provider))
                query = query.Where(p => p.Provider == provider);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = $"%{q.Trim()}%";
                query = db.Database.IsNpgsql()
                    ? query.Where(p => EF.Functions.ILike(p.TxnRef, pat) || EF.Functions.ILike(p.OrderId, pat) || EF.Functions.ILike(p.OrderInfo, pat))
                    : query.Where(p => EF.Functions.Like(p.TxnRef, pat) || EF.Functions.Like(p.OrderId, pat) || EF.Functions.Like(p.OrderInfo, pat));
            }

            var totalCount = await query.CountAsync();
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            if (page > totalPages) page = totalPages;

            var items = await query.OrderByDescending(p => p.CreatedAt)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(p => new
                {
                    p.Id, p.TxnRef, p.OrderId, p.Amount, p.OrderInfo, p.Provider,
                    status = p.Status.ToString(), p.ResponseCode, p.BankCode, p.VnpTransactionNo,
                    p.CreatedAt, p.AuthorizedAt, p.PaidAt, p.SettledAt, p.RefundedAt, p.RefundReason,
                    p.ExpiresAt, p.ReceivedAmount, p.RefundedAmount,
                    p.PlatformFeeAmount, p.VatOnFeeAmount, p.NetAmount,
                    p.VietQrPayload, p.IsReconciled, p.ReconciledBatchId, p.SettlementBatchId
                }).AsNoTracking().ToListAsync();

            return Results.Ok(new { items, totalCount, page, pageSize, totalPages });
        });

        // Màn hình dùng để ghi rõ cổng nào chưa cấu hình
        g.MapGet("/payments/gateways", (VnPayService vnp, MomoService momo) => Results.Ok(new { vnpay = vnp.Configured, momo = momo.Configured }));

        g.MapPost("/payments", async (
            CreatePaymentV1Dto dto, VnPayService vnp, MomoService momo, AppDbContext db, ITenantContext tc, HttpContext ctx) =>
        {
            if (dto.Amount <= 0) return Results.BadRequest(new { error = "Số tiền thanh toán phải > 0 VND." });

            var idemKey = ctx.Request.Headers["Idempotency-Key"].FirstOrDefault() ?? dto.IdempotencyKey;
            if (!string.IsNullOrWhiteSpace(idemKey))
            {
                var existing = await db.Payments.FirstOrDefaultAsync(p => p.OrgId == tc.OrgId && p.IdempotencyKey == idemKey.Trim());
                if (existing != null)
                {
                    return Results.Ok(new
                    {
                        existing.Id, existing.TxnRef, existing.OrderId, existing.Amount, existing.OrderInfo,
                        existing.Provider, existing.BankCode, status = existing.Status.ToString(),
                        qrContent = existing.VietQrPayload, existing.PlatformFeeAmount, existing.VatOnFeeAmount,
                        existing.NetAmount, existing.ExpiresAt, existing.CreatedAt, idempotentHit = true
                    });
                }
            }

            var provider = string.IsNullOrWhiteSpace(dto.Provider) ? "vietqr" : dto.Provider.Trim().ToLowerInvariant();
            if (provider == "vnpay" && !vnp.Configured) return Results.BadRequest(new { error = VnPayService.NotConfigured });
            if (provider == "momo" && !momo.Configured) return Results.BadRequest(new { error = MomoService.NotConfigured });
            var txnRef = $"TXN-{DateTime.Now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}";
            var orderId = string.IsNullOrWhiteSpace(dto.OrderId) ? $"ORD-{DateTime.Now:HHmmss}" : dto.OrderId.Trim();
            var orderInfo = string.IsNullOrWhiteSpace(dto.OrderInfo) ? $"Thanh toan don {orderId}" : dto.OrderInfo.Trim();
            var bankCode = string.IsNullOrWhiteSpace(dto.BankCode) ? (provider == "momo" ? "MOMO" : "VCB") : dto.BankCode.Trim();

            var qrContent = await VietQrService.BuildEscrowQrAsync(db, tc.OrgId, dto.Amount, txnRef, "MINIPAY");
            if (qrContent == "" && provider is ("vietqr" or "bank_qr")) return Results.BadRequest(new { error = VietQrService.NoEscrowAccount });

            var (mdr, vat, net) = await VietQrService.ComputeMdrAsync(db, tc.OrgId, provider, dto.Amount);
            var timeoutMin = provider is "vietqr" or "bank_qr" ? 1440 : 15;
            var initialStatus = dto.StartAsInitiated ? PayStatus.Initiated : PayStatus.Pending;

            var intent = new PaymentIntent
            {
                OrgId = tc.OrgId,
                TxnRef = txnRef,
                OrderId = orderId,
                Amount = dto.Amount,
                OrderInfo = orderInfo,
                Provider = provider,
                BankCode = bankCode,
                Status = initialStatus,
                IdempotencyKey = string.IsNullOrWhiteSpace(idemKey) ? null : idemKey.Trim(),
                ExpiresAt = DateTime.Now.AddMinutes(timeoutMin),
                PlatformFeeAmount = mdr,
                VatOnFeeAmount = vat,
                NetAmount = net,
                VietQrPayload = qrContent
            };
            db.Payments.Add(intent);
            await db.SaveChangesAsync();

            var baseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
            var payUrl = !vnp.Configured ? null : vnp.BuildPaymentUrl(txnRef, dto.Amount, orderInfo, "127.0.0.1", $"{baseUrl}/api/pay/return", bankCode);

            return Results.Ok(new
            {
                intent.Id, intent.TxnRef, intent.OrderId, intent.Amount, intent.OrderInfo,
                intent.Provider, intent.BankCode, status = intent.Status.ToString(),
                payUrl, qrContent, intent.PlatformFeeAmount, intent.VatOnFeeAmount, intent.NetAmount,
                intent.ExpiresAt, intent.CreatedAt
            });
        });

        g.MapGet("/payments/{id:long}", async (long id, AppDbContext db, ITenantContext tc) =>
        {
            var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (p is null) return Results.NotFound(new { error = $"Không tìm thấy giao dịch #{id}." });

            var refunds = await db.RefundRequests.Where(r => r.PaymentIntentId == id && r.OrgId == tc.OrgId)
                .OrderByDescending(r => r.CreatedAt).AsNoTracking().ToListAsync();
            var chargebacks = await db.ChargebackCases.AsNoTracking().Where(c => c.PaymentIntentId == id && c.OrgId == tc.OrgId)
                .OrderByDescending(c => c.OpenedAt).ToListAsync();

            var refundCodes = refunds.Select(r => r.RefundCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cbCodes = chargebacks.Select(c => c.CaseCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var accountsMap = await db.LedgerAccounts
                .Where(a => a.OrgId == tc.OrgId || a.OrgId == null)
                .ToDictionaryAsync(a => a.Id, a => new { a.AccountNo, bucket = a.BucketType.ToString() });

            var ledgerRows = await db.LedgerEntries
                .Where(l => (l.OrgId == tc.OrgId || l.OrgId == null) &&
                    (l.RefId == p.TxnRef || refundCodes.Contains(l.RefId) || cbCodes.Contains(l.RefId)))
                .OrderByDescending(l => l.CreatedAt).Take(50).AsNoTracking().ToListAsync();

            var reconcileDetails = await db.ReconcileDetails.AsNoTracking()
                .Where(d => d.OrgId == tc.OrgId && (d.PaymentIntentId == id || d.TxnRef == p.TxnRef))
                .OrderByDescending(d => d.TxnTime).ToListAsync();

            var recBatchIds = reconcileDetails.Select(d => d.BatchId).ToHashSet();
            if (p.ReconciledBatchId.HasValue) recBatchIds.Add(p.ReconciledBatchId.Value);
            var recBatches = recBatchIds.Count > 0
                ? await db.ReconcileBatches.AsNoTracking().Where(b => b.OrgId == tc.OrgId && recBatchIds.Contains(b.Id))
                    .Select(b => new { b.Id, b.BatchCode, b.BankCode, b.AccountNo, b.StatementDate, status = b.Status.ToString(), b.MatchedCount, b.TotalRecords })
                    .ToListAsync()
                : [];
            var reconcileBatch = p.ReconciledBatchId.HasValue
                ? recBatches.FirstOrDefault(b => b.Id == p.ReconciledBatchId.Value)
                : recBatches.FirstOrDefault();

            var settlementBatch = p.SettlementBatchId.HasValue
                ? await db.SettlementBatches.Where(s => s.Id == p.SettlementBatchId.Value && s.OrgId == tc.OrgId)
                    .Select(s => new
                    {
                        s.Id, s.SettlementCode, status = s.Status.ToString(), s.TxCount,
                        s.GrossAmount, s.MdrFeeTotal, s.VatTotal, s.ReserveHeld, s.NetPayoutAmount,
                        s.PeriodFrom, s.PeriodTo, s.CreatedAt, s.SettledAt
                    }).FirstOrDefaultAsync()
                : null;

            var feeAudits = await db.BankFeeAuditItems
                .Where(a => a.OrgId == tc.OrgId && a.PaymentTxnRef == p.TxnRef)
                .OrderByDescending(a => a.AuditedAt).AsNoTracking().ToListAsync();

            var webhooks = await db.OutboundWebhookLogs.AsNoTracking()
                .Where(w => w.OrgId == tc.OrgId && (w.RefId == p.TxnRef || w.RefId == p.OrderId))
                .OrderByDescending(w => w.CreatedAt).Take(30).ToListAsync();

            var idStr = p.Id.ToString();
            var auditLogs = await db.AuditLogs
                .Where(a => (a.OrgId == tc.OrgId || a.OrgId == null) &&
                    (a.EntityId == p.TxnRef || a.EntityId == idStr || refundCodes.Contains(a.EntityId) || cbCodes.Contains(a.EntityId)))
                .OrderByDescending(a => a.CreatedAt).Take(40).AsNoTracking().ToListAsync();

            var reasonCodes = await db.ReasonCodes.AsNoTracking()
                .Where(rc => rc.IsActive && (rc.Category == "Refund" || rc.Category == "Chargeback"))
                .OrderBy(rc => rc.Category).ThenBy(rc => rc.Code)
                .Select(rc => new { rc.Code, rc.Category, rc.TitleVi, rc.SlaResponseDays })
                .ToListAsync();

            return Results.Ok(new
            {
                payment = new
                {
                    p.Id, p.OrgId, p.TxnRef, p.OrderId, p.Amount, p.OrderInfo, p.Provider,
                    status = p.Status.ToString(), p.ResponseCode, p.BankCode, p.VnpTransactionNo,
                    p.IdempotencyKey, p.CreatedAt, p.AuthorizedAt, p.PaidAt, p.SettledAt, p.RefundedAt, p.RefundReason,
                    p.ExpiresAt, p.ReceivedAmount, p.RefundedAmount,
                    p.PlatformFeeAmount, p.VatOnFeeAmount, p.NetAmount,
                    p.VietQrPayload, p.IsReconciled, p.ReconciledBatchId, p.SettlementBatchId
                },
                refunds = refunds.Select(r => new
                {
                    r.Id, r.RefundCode, r.RefundType, r.Amount, status = r.Status.ToString(),
                    r.ReasonCode, r.ReasonNote, r.RefundChannel, r.TargetBankCode, r.TargetAccountNo,
                    r.GatewayRefundRef, r.FeeReturnedAmount, r.MakerUser, r.CheckerUser,
                    r.CreatedAt, r.ApprovedAt, r.CompletedAt, r.FailureReason
                }),
                chargebacks = chargebacks.Select(c => new
                {
                    c.Id, c.CaseCode, c.NetworkCaseRef, c.ReasonCode, c.DisputeAmount, c.PenaltyFeeAmount,
                    status = c.Status.ToString(), c.EvidenceSummary, c.SlaDeadlineAt,
                    c.OpenedAt, c.SubmittedAt, c.ResolvedAt, c.ResolutionNote
                }),
                ledger = ledgerRows.Select(l => new
                {
                    l.Id, l.JournalBatchId, l.LedgerAccountId,
                    accountNo = accountsMap.TryGetValue(l.LedgerAccountId, out var acc) ? acc.AccountNo : $"ACC-{l.LedgerAccountId}",
                    bucket = accountsMap.TryGetValue(l.LedgerAccountId, out var acc2) ? acc2.bucket : "Unknown",
                    l.Direction, l.Amount, l.BalanceBefore, l.BalanceAfter, l.RefType, l.RefId, l.Description, l.CreatedBy, l.CreatedAt
                }),
                reconcileDetails = reconcileDetails.Select(d => new
                {
                    d.Id, d.BatchId, d.BankTxnNo, d.TxnRef, d.TxnTime, d.Amount, d.SystemAmount,
                    d.SenderAccount, d.ReceiverAccount, d.Remark, d.Direction,
                    matchStatus = d.MatchStatus.ToString(), d.DiscrepancyReason, d.MatchedAt,
                    d.ResolutionAction, d.ResolvedBy, d.ResolvedAt
                }),
                reconcileBatch,
                settlementBatch,
                feeAudits,
                webhooks,
                auditLogs,
                reasonCodes
            });
        });

        money.MapPost("/payments/{id:long}/authorize", async (long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (p is null) return Results.NotFound(new { error = $"Không tìm thấy giao dịch #{id}." });
            if (p.Status is not (PayStatus.Initiated or PayStatus.Pending))
                return Results.BadRequest(new { error = $"Chỉ ủy quyền được giao dịch đang Khởi tạo / Chờ thanh toán (hiện tại: {p.Status})." });

            p.Status = PayStatus.Authorized;
            p.AuthorizedAt = DateTime.Now;
            await WriteAuditAsync(db, tc.OrgId, user, "Authorize", "PaymentIntent", p.TxnRef, $"Ủy quyền giao dịch {p.TxnRef}");
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.TxnRef, status = p.Status.ToString(), p.AuthorizedAt, msg = "Đã chuyển trạng thái Ủy quyền (Authorized)." });
        });

        money.MapPost("/payments/{id:long}/capture", async (long id, CaptureDto? dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (p is null) return Results.NotFound(new { error = $"Không tìm thấy giao dịch #{id}." });
            if (p.Status is not (PayStatus.Initiated or PayStatus.Pending or PayStatus.Authorized))
                return Results.BadRequest(new { error = $"Không thể Capture từ trạng thái {p.Status}." });

            p.ResponseCode = "00";
            if (!string.IsNullOrWhiteSpace(dto?.BankCode)) p.BankCode = dto.BankCode.Trim();
            p.VnpTransactionNo = string.IsNullOrWhiteSpace(dto?.BankTxnNo) ? $"CAP-{DateTime.Now:HHmmssfff}" : dto.BankTxnNo.Trim();
            await using var tx = await db.Database.BeginTransactionAsync();
            await VietQrService.MarkPaidAsync(db, p);
            await WriteAuditAsync(db, tc.OrgId, user, "Capture", "PaymentIntent", p.TxnRef, $"Capture thành công {p.Amount:N0} đ");
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            return Results.Ok(new { p.Id, p.TxnRef, status = p.Status.ToString(), p.PaidAt, p.VnpTransactionNo, p.NetAmount, msg = "Đã Capture / Xác nhận thu tiền thành công." });
        });

        money.MapPost("/payments/{id:long}/cancel", async (long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (p is null) return Results.NotFound(new { error = $"Không tìm thấy giao dịch #{id}." });
            if (p.Status is not (PayStatus.Initiated or PayStatus.Pending or PayStatus.Authorized))
                return Results.BadRequest(new { error = $"Chỉ hủy được giao dịch chưa thu tiền (hiện tại: {p.Status})." });

            p.Status = PayStatus.Cancelled;
            await WriteAuditAsync(db, tc.OrgId, user, "Cancel", "PaymentIntent", p.TxnRef, "Hủy yêu cầu thanh toán");
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.TxnRef, status = p.Status.ToString(), msg = "Đã hủy yêu cầu thanh toán." });
        });

        money.MapPost("/payments/{id:long}/settle-to-bank", async (long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (p is null) return Results.NotFound(new { error = $"Không tìm thấy giao dịch #{id}." });
            if (p.Status != PayStatus.Paid)
                return Results.BadRequest(new { error = $"Chỉ quyết toán được giao dịch đã Paid (hiện tại: {p.Status})." });
            if (p.SettlementBatchId != null)
                return Results.BadRequest(new { error = "Giao dịch đang nằm trong một kỳ quyết toán. Hãy giải ngân theo kỳ để không chi hai lần." });

            p.Status = PayStatus.SettledToBank;
            p.SettledAt = DateTime.Now;
            await WriteAuditAsync(db, tc.OrgId, user, "SettleToBank", "PaymentIntent", p.TxnRef, "Quyết toán trực tiếp về TK Merchant");
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.TxnRef, status = p.Status.ToString(), p.SettledAt, msg = "Đã chuyển trạng thái Quyết toán về Ngân hàng (SettledToBank)." });
        });

        // ===== 2. REFUNDS APPROVAL WORKFLOW (Requested -> Approved -> Refunded) =====
        g.MapGet("/refunds", async (AppDbContext db, ITenantContext tc, string? status, string? q, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            page = Math.Max(1, page);

            var query = from r in db.RefundRequests
                        join p in db.Payments on r.PaymentIntentId equals p.Id
                        where r.OrgId == tc.OrgId
                        select new { r, p.TxnRef, p.OrderId, PaymentAmount = p.Amount, p.Provider };

            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<RefundStatus>(status, true, out var st))
                query = query.Where(x => x.r.Status == st);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim().ToLowerInvariant();
                var all = await query.OrderByDescending(x => x.r.CreatedAt).AsNoTracking().ToListAsync();
                var filtered = all.Where(x =>
                    x.r.RefundCode.Contains(ql, StringComparison.OrdinalIgnoreCase) ||
                    x.TxnRef.Contains(ql, StringComparison.OrdinalIgnoreCase) ||
                    x.r.ReasonNote.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
                return Results.Ok(Paginate(filtered.Select(MapRefund), page, pageSize));
            }

            var totalCount = await query.CountAsync();
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            if (page > totalPages) page = totalPages;
            var rows = await query.OrderByDescending(x => x.r.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();
            return Results.Ok(new { items = rows.Select(MapRefund), totalCount, page, pageSize, totalPages });

            object MapRefund(dynamic x) => new
            {
                x.r.Id, x.r.RefundCode, x.r.PaymentIntentId, x.TxnRef, x.OrderId, x.PaymentAmount, x.Provider,
                x.r.RefundType, x.r.Amount, x.r.ReasonCode, x.r.ReasonNote, x.r.RefundChannel,
                x.r.TargetBankCode, x.r.TargetAccountNo, status = x.r.Status.ToString(),
                x.r.GatewayRefundRef, x.r.MakerUser, x.r.CheckerUser,
                x.r.CreatedAt, x.r.ApprovedAt, x.r.CompletedAt, x.r.FailureReason
            };
        });

        money.MapPost("/refunds", async (CreateRefundDto dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == dto.PaymentIntentId && x.OrgId == tc.OrgId);
            if (p is null) return Results.NotFound(new { error = "Không tìm thấy giao dịch gốc." });
            if (p.Status is not (PayStatus.Paid or PayStatus.PartiallyRefunded or PayStatus.SettledToBank))
                return Results.BadRequest(new { error = $"Chỉ hoàn tiền được giao dịch đã thanh toán (trạng thái hiện tại: {p.Status})." });

            var pendingRefundAmount = await db.RefundRequests
                .Where(r => r.OrgId == tc.OrgId && r.PaymentIntentId == p.Id && (r.Status == RefundStatus.Requested || r.Status == RefundStatus.Approved))
                .SumAsync(r => (long?)r.Amount) ?? 0L;
            var remaining = Math.Max(0, p.Amount - p.RefundedAmount - pendingRefundAmount);
            var reqAmount = dto.Amount > 0 ? dto.Amount : remaining;
            if (reqAmount <= 0 || reqAmount > remaining)
                return Results.BadRequest(new { error = $"Số tiền hoàn không hợp lệ. Tối đa có thể hoàn: {remaining:N0} đ." });

            var refundType = reqAmount < p.Amount ? "Partial" : "Full";
            var actor = GetActorEmail(user);
            var rf = new RefundRequest
            {
                OrgId = tc.OrgId,
                PaymentIntentId = p.Id,
                RefundCode = $"RF-{DateTime.Now:yyyyMMdd}-{Random.Shared.Next(1000, 9999)}",
                RefundType = refundType,
                Amount = reqAmount,
                ReasonCode = string.IsNullOrWhiteSpace(dto.ReasonCode) ? "RF-CUST-CANCEL" : dto.ReasonCode.Trim(),
                ReasonNote = string.IsNullOrWhiteSpace(dto.ReasonNote) ? "Yêu cầu hoàn tiền từ khách hàng" : dto.ReasonNote.Trim(),
                RefundChannel = string.IsNullOrWhiteSpace(dto.RefundChannel) ? (p.Provider is "vietqr" or "bank_qr" ? "Payout247" : "Gateway") : dto.RefundChannel.Trim(),
                TargetBankCode = dto.TargetBankCode ?? p.BankCode,
                TargetAccountNo = dto.TargetAccountNo,
                Status = RefundStatus.Requested,
                MakerUser = actor,
                CreatedAt = DateTime.Now
            };
            db.RefundRequests.Add(rf);
            await WriteAuditAsync(db, tc.OrgId, user, "CreateRefund", "RefundRequest", rf.RefundCode, $"Tạo yêu cầu hoàn {reqAmount:N0} đ cho {p.TxnRef}");
            await db.SaveChangesAsync();

            return Results.Ok(new { rf.Id, rf.RefundCode, status = rf.Status.ToString(), rf.Amount, rf.RefundType, msg = "Đã tạo yêu cầu hoàn tiền (Chờ duyệt Checker)." });
        });

        money.MapPost("/refunds/{id:long}/approve", async (long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var rf = await db.RefundRequests.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (rf is null) return Results.NotFound(new { error = "Không tìm thấy yêu cầu hoàn tiền." });
            if (rf.Status != RefundStatus.Requested)
                return Results.BadRequest(new { error = $"Chỉ duyệt được yêu cầu ở trạng thái Requested (hiện tại: {rf.Status})." });

            var checker = GetActorEmail(user);
            if (string.Equals(checker, rf.MakerUser, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Người lập yêu cầu không được tự duyệt. Cần một người khác duyệt." });
            rf.Status = RefundStatus.Approved;
            rf.CheckerUser = checker;
            rf.ApprovedAt = DateTime.Now;
            await WriteAuditAsync(db, tc.OrgId, user, "ApproveRefund", "RefundRequest", rf.RefundCode, $"Duyệt hoàn tiền {rf.Amount:N0} đ");
            await db.SaveChangesAsync();
            return Results.Ok(new { rf.Id, rf.RefundCode, status = rf.Status.ToString(), rf.ApprovedAt, msg = "Đã duyệt yêu cầu hoàn tiền (Approved)." });
        });

        money.MapPost("/refunds/{id:long}/execute", async (long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            using var tx = await db.Database.BeginTransactionAsync();
            var rf = await db.RefundRequests.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (rf is null) return Results.NotFound(new { error = "Không tìm thấy yêu cầu hoàn tiền." });
            if (rf.Status != RefundStatus.Approved)
                return Results.BadRequest(new { error = $"Cần phê duyệt (Approved) trước khi giải ngân hoàn tiền (hiện tại: {rf.Status})." });

            var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == rf.PaymentIntentId && x.OrgId == tc.OrgId);
            if (p is null) return Results.NotFound(new { error = "Không tìm thấy giao dịch gốc." });
            if (rf.Amount <= 0 || p.RefundedAmount + rf.Amount > p.Amount)
                return Results.BadRequest(new { error = $"Số tiền hoàn ({rf.Amount:N0} đ) vượt quá phần còn lại có thể hoàn của giao dịch ({Math.Max(0, p.Amount - p.RefundedAmount):N0} đ)." });

            rf.Status = RefundStatus.Refunded;
            rf.CompletedAt = DateTime.Now;
            rf.GatewayRefundRef = $"RFGW-{DateTime.Now:HHmmssfff}";

            p.RefundedAmount += rf.Amount;
            p.RefundedAt = DateTime.Now;
            p.RefundReason = rf.ReasonNote;
            p.Status = p.RefundedAmount >= p.Amount ? PayStatus.Refunded : PayStatus.PartiallyRefunded;

            await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.Available, "Debit", rf.Amount, "RefundRequest", rf.RefundCode, $"Hoàn tiền {rf.RefundCode} cho {p.TxnRef}");
            await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.EscrowAsset, "Debit", rf.Amount, "RefundRequest", rf.RefundCode, $"Chi hoàn từ Escrow {rf.RefundCode}");
            await WriteAuditAsync(db, tc.OrgId, user, "ExecuteRefund", "RefundRequest", rf.RefundCode, $"Hoàn tất hoàn tiền {rf.Amount:N0} đ");
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            return Results.Ok(new { rf.Id, rf.RefundCode, status = rf.Status.ToString(), paymentStatus = p.Status.ToString(), rf.GatewayRefundRef, msg = "Đã thực thi hoàn tiền thành công." });
        });

        money.MapPost("/refunds/{id:long}/reject", async (long id, RejectDto? dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var rf = await db.RefundRequests.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (rf is null) return Results.NotFound(new { error = "Không tìm thấy yêu cầu hoàn tiền." });
            if (rf.Status is not (RefundStatus.Requested or RefundStatus.Approved))
                return Results.BadRequest(new { error = $"Không thể từ chối ở trạng thái {rf.Status}." });

            rf.Status = RefundStatus.Rejected;
            rf.FailureReason = string.IsNullOrWhiteSpace(dto?.Reason) ? "Từ chối bởi bộ phận phê duyệt" : dto!.Reason!.Trim();
            rf.CheckerUser = GetActorEmail(user);
            await WriteAuditAsync(db, tc.OrgId, user, "RejectRefund", "RefundRequest", rf.RefundCode, rf.FailureReason);
            await db.SaveChangesAsync();
            return Results.Ok(new { rf.Id, rf.RefundCode, status = rf.Status.ToString(), msg = "Đã từ chối yêu cầu hoàn tiền." });
        });

        g.MapGet("/refunds/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await (from r in db.RefundRequests
                              join p in db.Payments on r.PaymentIntentId equals p.Id
                              where r.OrgId == tc.OrgId
                              orderby r.CreatedAt descending
                              select new { r, p.TxnRef, p.OrderId }).AsNoTracking().ToListAsync();
            var bytes = exp.BuildGenericTableExcel("HoanTien",
                ["Mã hoàn tiền", "Mã GD gốc", "Mã đơn", "Loại", "Số tiền hoàn (VND)", "Kênh hoàn", "Mã lý do", "Trạng thái", "Người tạo", "Người duyệt", "Ngày tạo"],
                list.Select(x => new object?[] { x.r.RefundCode, x.TxnRef, x.OrderId, x.r.RefundType, x.r.Amount, x.r.RefundChannel, x.r.ReasonCode, x.r.Status.ToString(), x.r.MakerUser, x.r.CheckerUser ?? "-", x.r.CreatedAt.ToString("yyyy-MM-dd HH:mm") }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-hoan-tien-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/refunds/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await (from r in db.RefundRequests
                              join p in db.Payments on r.PaymentIntentId equals p.Id
                              where r.OrgId == tc.OrgId
                              orderby r.CreatedAt descending
                              select new { r, p.TxnRef }).AsNoTracking().ToListAsync();
            var totalRefunded = list.Where(x => x.r.Status == RefundStatus.Refunded).Sum(x => x.r.Amount);
            var bytes = exp.BuildTablePdf(
                "DANH SÁCH YÊU CẦU HOÀN TIỀN (REFUND WORKFLOW)",
                $"Tổng số yêu cầu: {list.Count} | Tổng đã hoàn: {totalRefunded:N0} đ",
                [("TỔNG YÊU CẦU", list.Count.ToString(), "#0F766E"), ("CHỜ DUYỆT", list.Count(x => x.r.Status == RefundStatus.Requested).ToString(), "#B45309"), ("ĐÃ DUYỆT", list.Count(x => x.r.Status == RefundStatus.Approved).ToString(), "#0284C7"), ("ĐÃ HOÀN TIỀN", $"{totalRefunded:N0} đ", "#059669")],
                ["Mã hoàn", "Mã GD gốc", "Loại", "Số tiền (VND)", "Kênh", "Lý do", "Trạng thái", "Ngày tạo"],
                [1.3, 1.5, 0.8, 1.3, 1.0, 1.4, 1.1, 1.2],
                [false, false, false, true, false, false, false, false],
                list.Select(x => new[] { x.r.RefundCode, x.TxnRef, x.r.RefundType, $"{x.r.Amount:N0}", x.r.RefundChannel, x.r.ReasonCode, x.r.Status.ToString(), x.r.CreatedAt.ToString("dd/MM/yy HH:mm") }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-hoan-tien-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== 3. CHARGEBACK / DISPUTE QUEUE =====
        g.MapGet("/chargebacks", async (AppDbContext db, ITenantContext tc, string? status, string? q, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            page = Math.Max(1, page);
            var rows = await (from c in db.ChargebackCases
                              join p in db.Payments on c.PaymentIntentId equals p.Id
                              where c.OrgId == tc.OrgId
                              orderby c.OpenedAt descending
                              select new { c, p.TxnRef, p.OrderId, p.Provider }).AsNoTracking().ToListAsync();

            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ChargebackStatus>(status, true, out var st))
                rows = rows.Where(x => x.c.Status == st).ToList();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var ql = q.Trim();
                rows = rows.Where(x => x.c.CaseCode.Contains(ql, StringComparison.OrdinalIgnoreCase) || x.TxnRef.Contains(ql, StringComparison.OrdinalIgnoreCase) || x.c.NetworkCaseRef.Contains(ql, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            return Results.Ok(Paginate(rows.Select(x => new
            {
                x.c.Id, x.c.CaseCode, x.c.NetworkCaseRef, x.c.PaymentIntentId, x.TxnRef, x.OrderId, x.Provider,
                x.c.ReasonCode, x.c.DisputeAmount, x.c.PenaltyFeeAmount, status = x.c.Status.ToString(),
                x.c.EvidenceSummary, x.c.SlaDeadlineAt, x.c.OpenedAt, x.c.SubmittedAt, x.c.ResolvedAt, x.c.ResolutionNote
            }), page, pageSize));
        });

        money.MapPost("/chargebacks", async (CreateChargebackDto dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == dto.PaymentIntentId && x.OrgId == tc.OrgId);
            if (p is null) return Results.NotFound(new { error = "Không tìm thấy giao dịch gốc." });
            if (p.Status is not (PayStatus.Paid or PayStatus.PartiallyRefunded or PayStatus.SettledToBank))
                return Results.BadRequest(new { error = $"Chỉ mở khiếu nại cho giao dịch đã thu tiền (hiện tại: {p.Status})." });

            var amount = dto.DisputeAmount > 0 ? Math.Min(dto.DisputeAmount, p.Amount) : p.Amount;
            var cb = new ChargebackCase
            {
                OrgId = tc.OrgId,
                PaymentIntentId = p.Id,
                CaseCode = $"CB-{DateTime.Now:yyyyMMdd}-{Random.Shared.Next(100, 999)}",
                NetworkCaseRef = string.IsNullOrWhiteSpace(dto.NetworkCaseRef) ? $"DISP-{Random.Shared.Next(10000, 99999)}" : dto.NetworkCaseRef.Trim(),
                ReasonCode = string.IsNullOrWhiteSpace(dto.ReasonCode) ? "CB-10.4" : dto.ReasonCode.Trim(),
                DisputeAmount = amount,
                PenaltyFeeAmount = 250_000,
                Status = ChargebackStatus.EvidenceRequested,
                EvidenceSummary = dto.EvidenceSummary ?? "Chờ Merchant bổ sung hóa đơn & vận đơn giao hàng.",
                SlaDeadlineAt = DateTime.Now.AddDays(5),
                OpenedAt = DateTime.Now
            };
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync() : null;
            p.Status = PayStatus.Disputed;
            db.ChargebackCases.Add(cb);
            await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.Available, "Debit", amount, "ChargebackCase", cb.CaseCode, $"Trích tạm giữ tranh chấp {cb.CaseCode}");
            await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.DisputeHold, "Credit", amount, "ChargebackCase", cb.CaseCode, $"Tạm giữ tranh chấp {cb.CaseCode}");
            await WriteAuditAsync(db, tc.OrgId, user, "OpenChargeback", "ChargebackCase", cb.CaseCode, $"Mở khiếu nại {amount:N0} đ cho {p.TxnRef}");
            await db.SaveChangesAsync();
            if (tx is not null) await tx.CommitAsync();

            return Results.Ok(new { cb.Id, cb.CaseCode, status = cb.Status.ToString(), msg = "Đã mở hồ sơ khiếu nại & tạm giữ DisputeHold." });
        });

        money.MapPost("/chargebacks/{id:long}/submit-evidence", async (long id, SubmitEvidenceDto dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var cb = await db.ChargebackCases.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (cb is null) return Results.NotFound(new { error = "Không tìm thấy hồ sơ tranh chấp." });
            if (cb.Status is ChargebackStatus.Won or ChargebackStatus.Lost)
                return Results.BadRequest(new { error = $"Hồ sơ tranh chấp đã ở trạng thái kết thúc ({cb.Status}), không thể nộp thêm chứng từ." });
            cb.EvidenceSummary = string.IsNullOrWhiteSpace(dto.EvidenceSummary) ? cb.EvidenceSummary : dto.EvidenceSummary.Trim();
            cb.Status = ChargebackStatus.SubmittedToIssuer;
            cb.SubmittedAt = DateTime.Now;
            await WriteAuditAsync(db, tc.OrgId, user, "SubmitEvidence", "ChargebackCase", cb.CaseCode, "Nộp chứng từ kháng cáo ngân hàng");
            await db.SaveChangesAsync();
            return Results.Ok(new { cb.Id, cb.CaseCode, status = cb.Status.ToString(), msg = "Đã nộp chứng từ kháng cáo (SubmittedToIssuer)." });
        });

        money.MapPost("/chargebacks/{id:long}/resolve", async (long id, ResolveChargebackDto dto, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var cb = await db.ChargebackCases.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (cb is null) return Results.NotFound(new { error = "Không tìm thấy hồ sơ tranh chấp." });
            if (cb.Status is ChargebackStatus.Won or ChargebackStatus.Lost)
                return Results.BadRequest(new { error = $"Hồ sơ tranh chấp đã được xử lý ({cb.Status}), không thể ghi nhận lại." });
            var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == cb.PaymentIntentId && x.OrgId == tc.OrgId);

            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync() : null;
            var won = dto.Won;
            cb.Status = won ? ChargebackStatus.Won : ChargebackStatus.Lost;
            cb.ResolvedAt = DateTime.Now;
            cb.ResolutionNote = string.IsNullOrWhiteSpace(dto.Note) ? (won ? "Thắng tranh chấp — giải tỏa DisputeHold" : "Thua tranh chấp — khấu trừ ví Merchant + phí phạt") : dto.Note.Trim();

            await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.DisputeHold, "Debit", cb.DisputeAmount, "ChargebackCase", cb.CaseCode, cb.ResolutionNote);
            if (won)
            {
                await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.Available, "Credit", cb.DisputeAmount, "ChargebackCase", cb.CaseCode, $"Giải tỏa thắng kiện {cb.CaseCode}");
                if (p != null) p.Status = p.SettledAt != null ? PayStatus.SettledToBank : p.RefundedAmount > 0 ? PayStatus.PartiallyRefunded : PayStatus.Paid;
            }
            else
            {
                await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.EscrowAsset, "Debit", cb.DisputeAmount, "ChargebackCase", cb.CaseCode, $"Hoàn trả ngân hàng phát hành do thua tranh chấp {cb.CaseCode}");
                await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.PlatformFeeRevenue, "Credit", cb.PenaltyFeeAmount, "ChargebackCase", cb.CaseCode, $"Phí xử lý Chargeback {cb.CaseCode}");
                if (p != null) p.Status = PayStatus.ChargebackLost;
            }
            await WriteAuditAsync(db, tc.OrgId, user, won ? "ChargebackWon" : "ChargebackLost", "ChargebackCase", cb.CaseCode, cb.ResolutionNote);
            await db.SaveChangesAsync();
            if (tx is not null) await tx.CommitAsync();
            return Results.Ok(new { cb.Id, cb.CaseCode, status = cb.Status.ToString(), msg = cb.ResolutionNote });
        });

        g.MapGet("/chargebacks/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await (from c in db.ChargebackCases
                              join p in db.Payments on c.PaymentIntentId equals p.Id
                              where c.OrgId == tc.OrgId
                              orderby c.OpenedAt descending
                              select new { c, p.TxnRef }).AsNoTracking().ToListAsync();
            var bytes = exp.BuildGenericTableExcel("KhieuNaiChargeback",
                ["Mã hồ sơ", "Mã tra soát NH", "Mã GD gốc", "Mã lý do", "Số tiền tranh chấp", "Phí phạt", "Trạng thái", "Hạn SLA", "Ghi chú chứng từ"],
                list.Select(x => new object?[] { x.c.CaseCode, x.c.NetworkCaseRef, x.TxnRef, x.c.ReasonCode, x.c.DisputeAmount, x.c.PenaltyFeeAmount, x.c.Status.ToString(), x.c.SlaDeadlineAt.ToString("yyyy-MM-dd"), x.c.EvidenceSummary ?? "" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-chargebacks-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/chargebacks/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var list = await (from c in db.ChargebackCases
                              join p in db.Payments on c.PaymentIntentId equals p.Id
                              where c.OrgId == tc.OrgId
                              orderby c.OpenedAt descending
                              select new { c, p.TxnRef }).AsNoTracking().ToListAsync();
            var bytes = exp.BuildTablePdf(
                "HÀNG ĐỢI KHIẾU NẠI & TRANH CHẤP (CHARGEBACK DISPUTE QUEUE)",
                $"Tổng hồ sơ: {list.Count} | Đang mở/chờ xử lý: {list.Count(x => x.c.Status is ChargebackStatus.Opened or ChargebackStatus.EvidenceRequested or ChargebackStatus.SubmittedToIssuer)}",
                [("TỔNG HỒ SƠ", list.Count.ToString(), "#0F766E"), ("GIÁ TRỊ TRANH CHẤP", $"{list.Sum(x => x.c.DisputeAmount):N0} đ", "#B45309"), ("THẮNG KIỆN", list.Count(x => x.c.Status == ChargebackStatus.Won).ToString(), "#059669"), ("THUA KIỆN", list.Count(x => x.c.Status == ChargebackStatus.Lost).ToString(), "#DC2626")],
                ["Mã hồ sơ", "Mã NH", "Mã GD", "Lý do", "Tranh chấp (VND)", "Trạng thái", "Hạn SLA"],
                [1.3, 1.3, 1.5, 1.0, 1.4, 1.3, 1.1],
                [false, false, false, false, true, false, false],
                list.Select(x => new[] { x.c.CaseCode, x.c.NetworkCaseRef, x.TxnRef, x.c.ReasonCode, $"{x.c.DisputeAmount:N0}", x.c.Status.ToString(), x.c.SlaDeadlineAt.ToString("dd/MM/yyyy") }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-chargebacks-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== 4. RECONCILE V2 (FILE UPLOAD & RESOLUTION ACTION) =====
        money.MapPost("/reconcile/upload-statement", async (HttpRequest req, ReconcileService recService, ITenantContext tc) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "Cần gửi multipart/form-data kèm file .xlsx hoặc .csv." });
            var form = await req.ReadFormAsync();
            var file = form.Files["file"];
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = "Chưa chọn file sao kê." });

            var bankCode = form["bankCode"].FirstOrDefault() ?? "VCB";
            var accountNo = form["accountNo"].FirstOrDefault() ?? "0011004123456";
            var note = form["note"].FirstOrDefault() ?? $"Nạp sao kê từ file {file.FileName}";

            using var stream = file.OpenReadStream();
            var items = ReconcileService.ParseStatementStream(stream, file.FileName);
            if (items.Count == 0) return Results.BadRequest(new { error = "Không đọc được dòng giao dịch nào từ file." });

            var ext = Path.GetExtension(file.FileName).TrimStart('.').ToUpperInvariant();
            var batchCode = $"REC-{bankCode}-{DateTime.Now:yyyyMMddHHmmss}";
            var batch = await recService.ExecuteReconcileAsync(tc.OrgId, batchCode, bankCode, accountNo, DateTime.Today, items, note, ext, file.FileName);
            return Results.Ok(new { batch.Id, batch.BatchCode, batch.TotalRecords, batch.MatchedCount, batch.MismatchedCount, batch.UnmatchedCount, status = batch.Status.ToString() });
        });

        money.MapPost("/reconcile/batches/{id:long}/details/{detailId:long}/resolve", async (
            long id, long detailId, ResolveV2Dto? dto, ReconcileService recService, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var actor = GetActorEmail(user);
            var (ok, msg, batch) = await recService.ResolveDiscrepancyAsync(id, detailId, tc.OrgId, dto?.Note, dto?.ResolutionAction, actor);
            if (!ok) return Results.BadRequest(new { error = msg });
            return Results.Ok(new { ok, msg, batchStatus = batch!.Status.ToString(), batch.MatchedCount, batch.MismatchedCount, batch.UnmatchedCount, batch.MatchedAmount });
        });

        money.MapPost("/reconcile/batches/{id:long}/approve", async (
            long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var batch = await db.ReconcileBatches.Include(b => b.Details)
                .FirstOrDefaultAsync(b => b.Id == id && b.OrgId == tc.OrgId);
            if (batch is null) return Results.NotFound(new { error = $"Không tìm thấy đợt đối soát #{id}." });
            if (batch.MismatchedCount > 0 || batch.UnmatchedCount > 0)
                return Results.BadRequest(new { error = $"Còn {batch.MismatchedCount + batch.UnmatchedCount} dòng sai lệch chưa xử lý, chưa thể phê duyệt Maker-Checker." });

            var checker = GetActorEmail(user);
            batch.ApprovedBy = checker;
            batch.ApprovedAt = DateTime.Now;
            batch.Status = ReconcileStatus.Completed;
            batch.CompletedAt ??= DateTime.Now;
            await WriteAuditAsync(db, tc.OrgId, user, "ApproveReconcileBatch", "ReconcileBatch", batch.BatchCode, $"Phê duyệt Maker-Checker lô đối soát {batch.BatchCode} ({batch.MatchedCount}/{batch.TotalRecords} khớp)");
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                batch.Id, batch.BatchCode, status = batch.Status.ToString(),
                batch.ApprovedBy, batch.ApprovedAt,
                msg = $"Đã phê duyệt Maker-Checker đợt đối soát {batch.BatchCode}."
            });
        });

        g.MapGet("/reconcile/batches/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var bytes = await exp.BuildPaymentsExcelAsync(db, tc.OrgId);
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-doi-soat-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/reconcile/batches/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var batches = await db.ReconcileBatches.AsNoTracking().Where(b => b.OrgId == tc.OrgId).OrderByDescending(b => b.CreatedAt).ToListAsync();
            var totalRec = batches.Sum(b => b.TotalRecords);
            var matched = batches.Sum(b => b.MatchedCount);
            var rate = totalRec > 0 ? Math.Round(matched * 100.0 / totalRec, 1) : 0;
            var bytes = exp.BuildTablePdf(
                "BÁO CÁO ĐỐI SOÁT SAO KÊ NGÂN HÀNG",
                $"Tổng số đợt đối soát: {batches.Count} | Tỷ lệ khớp: {rate:0.0}% ({matched}/{totalRec})",
                [("TỔNG ĐỢT", batches.Count.ToString(), "#0F766E"), ("TỔNG DÒNG", totalRec.ToString(), "#0284C7"), ("ĐÃ KHỚP", matched.ToString(), "#059669"), ("SAI LỆCH", (totalRec - matched).ToString(), "#DC2626")],
                ["Mã đợt", "NH", "Số TK", "Ngày sao kê", "Tổng dòng", "Khớp", "Lệch", "Tổng sao kê (VND)", "Đã khớp (VND)", "Trạng thái"],
                [1.8, 0.7, 1.3, 1.0, 0.8, 0.7, 0.7, 1.4, 1.4, 1.2],
                [false, false, false, false, true, true, true, true, true, false],
                batches.Select(b => new[] { b.BatchCode, b.BankCode, b.AccountNo ?? "-", b.StatementDate.ToString("dd/MM/yyyy"), b.TotalRecords.ToString(), b.MatchedCount.ToString(), (b.MismatchedCount + b.UnmatchedCount).ToString(), $"{b.TotalAmount:N0}", $"{b.MatchedAmount:N0}", ExportService.FormatBatchStatus(b.Status) }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-doi-soat-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // ===== 5. SETTLEMENT BATCHES, PAYOUTS & LEDGER =====
        g.MapGet("/settlements", async (AppDbContext db, ITenantContext tc, string? status, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            page = Math.Max(1, page);
            var q = db.SettlementBatches.Where(s => s.OrgId == tc.OrgId);
            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<SettlementBatchStatus>(status, true, out var st))
                q = q.Where(s => s.Status == st);

            var totalCount = await q.CountAsync();
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            var rows = await q.OrderByDescending(s => s.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                items = rows.Select(s => new
                {
                    s.Id, s.SettlementCode, s.PeriodFrom, s.PeriodTo, s.CutOffAt, s.TxCount,
                    s.GrossAmount, s.MdrFeeTotal, s.VatTotal, s.RefundDeducted, s.ChargebackDeducted,
                    s.ReserveHeld, s.ReserveReleased, s.AdjustmentAmount, s.NetPayoutAmount,
                    status = s.Status.ToString(), s.PayoutOrderId, s.EInvoiceRef, s.MakerUser, s.CheckerUser, s.CreatedAt, s.ApprovedAt, s.SettledAt
                }),
                totalCount, page, pageSize, totalPages
            });
        });

        g.MapGet("/settlements/{id:long}", async (long id, AppDbContext db, ITenantContext tc) =>
        {
            var s = await db.SettlementBatches.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
            if (s is null) return Results.NotFound(new { error = $"Không tìm thấy kỳ quyết toán #{id}." });

            var payments = await db.Payments.AsNoTracking()
                .Where(p => p.OrgId == tc.OrgId && p.SettlementBatchId == id)
                .OrderByDescending(p => p.CreatedAt)
                .Select(p => new
                {
                    p.Id, p.TxnRef, p.OrderId, p.Amount, p.OrderInfo, p.Provider, p.BankCode,
                    status = p.Status.ToString(), p.PlatformFeeAmount, p.VatOnFeeAmount, p.NetAmount,
                    p.RefundedAmount, p.IsReconciled, p.PaidAt, p.SettledAt, p.CreatedAt
                }).ToListAsync();

            var paymentRefs = payments.Select(p => p.TxnRef).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var payoutOrders = await db.PayoutOrders
                .Where(po => po.OrgId == tc.OrgId && (po.SettlementBatchId == id || (s.PayoutOrderId.HasValue && po.Id == s.PayoutOrderId.Value)))
                .OrderByDescending(po => po.CreatedAt)
                .Select(po => new
                {
                    po.Id, po.PayoutCode, po.PayoutType, po.Amount, po.FeeAmount,
                    po.DestBankCode, po.DestBankBin, po.DestAccountNo, po.DestAccountName,
                    po.Remark, po.Channel, po.BankTraceNo, status = po.Status.ToString(),
                    po.RequiresTwoFactor, po.MakerUser, po.CheckerUser,
                    po.CreatedAt, po.ApprovedAt, po.ExecutedAt, po.FailureReason
                }).AsNoTracking().ToListAsync();

            var splits = await db.SplitDisbursements.AsNoTracking()
                .Where(sp => sp.OrgId == tc.OrgId && (sp.SourceRefCode == s.SettlementCode || paymentRefs.Contains(sp.SourceRefCode)))
                .OrderByDescending(sp => sp.CreatedAt).ToListAsync();

            var reserves = await db.RollingReserveHolds
                .Where(r => r.OrgId == tc.OrgId && r.SettlementBatchCode == s.SettlementCode)
                .OrderByDescending(r => r.CreatedAt).AsNoTracking().ToListAsync();
            foreach (var h in reserves.Where(x => x.Status == "Held" && x.ReleaseDueAt <= DateTime.Now))
                h.Status = "Matured";

            var reserveCodes = reserves.Select(r => r.HoldCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var splitCodes = splits.Select(sp => sp.SplitBatchCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var accountsMap = await db.LedgerAccounts
                .Where(a => a.OrgId == tc.OrgId || a.OrgId == null)
                .ToDictionaryAsync(a => a.Id, a => new { a.AccountNo, bucket = a.BucketType.ToString() });

            var ledgerRows = await db.LedgerEntries
                .Where(l => (l.OrgId == tc.OrgId || l.OrgId == null) &&
                    (l.RefId == s.SettlementCode || reserveCodes.Contains(l.RefId) || splitCodes.Contains(l.RefId)))
                .OrderByDescending(l => l.CreatedAt).Take(60).AsNoTracking().ToListAsync();

            var auditLogs = await db.AuditLogs.AsNoTracking()
                .Where(a => (a.OrgId == tc.OrgId || a.OrgId == null) && a.EntityId == s.SettlementCode)
                .OrderByDescending(a => a.CreatedAt).Take(30).ToListAsync();

            var payoutBankAccount = await db.BankAccounts
                .Where(a => (a.OrgId == tc.OrgId || a.OrgId == null) && a.Purpose == "Payout" && a.IsActive)
                .OrderByDescending(a => a.IsDefault)
                .Select(a => new { a.AccountCode, a.BankCode, a.BankBin, a.AccountNumber, a.AccountHolderName, a.BranchName, a.VerificationStatus })
                .FirstOrDefaultAsync();

            return Results.Ok(new
            {
                batch = new
                {
                    s.Id, s.OrgId, s.SettlementCode, s.PeriodFrom, s.PeriodTo, s.CutOffAt, s.TxCount,
                    s.GrossAmount, s.MdrFeeTotal, s.VatTotal, s.RefundDeducted, s.ChargebackDeducted,
                    s.ReserveHeld, s.ReserveReleased, s.AdjustmentAmount, s.NetPayoutAmount,
                    status = s.Status.ToString(), s.PayoutOrderId, s.EInvoiceRef,
                    s.MakerUser, s.CheckerUser, s.CreatedAt, s.ApprovedAt, s.SettledAt
                },
                payments,
                payoutOrders,
                splits,
                reserves,
                ledger = ledgerRows.Select(l => new
                {
                    l.Id, l.JournalBatchId, l.LedgerAccountId,
                    accountNo = accountsMap.TryGetValue(l.LedgerAccountId, out var acc) ? acc.AccountNo : $"ACC-{l.LedgerAccountId}",
                    bucket = accountsMap.TryGetValue(l.LedgerAccountId, out var acc2) ? acc2.bucket : "Unknown",
                    l.Direction, l.Amount, l.BalanceBefore, l.BalanceAfter, l.RefType, l.RefId, l.Description, l.CreatedBy, l.CreatedAt
                }),
                auditLogs,
                payoutBankAccount
            });
        });

        money.MapPost("/settlements/generate", async (AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var eligible = await db.Payments.Where(p => p.OrgId == tc.OrgId && (p.Status == PayStatus.Paid || p.Status == PayStatus.PartiallyRefunded) && p.SettlementBatchId == null).ToListAsync();
            if (eligible.Count == 0)
                return Results.BadRequest(new { error = "Không còn giao dịch Paid nào chưa đưa vào lô quyết toán." });

            var org = await db.Orgs.FirstOrDefaultAsync(o => o.Id == tc.OrgId);
            var reservePct = org?.RollingReservePercent ?? 2.0m;

            var gross = eligible.Sum(p => p.Amount);
            var mdr = eligible.Sum(p => p.PlatformFeeAmount);
            var vat = eligible.Sum(p => p.VatOnFeeAmount);
            var reserve = (long)Math.Round(gross * reservePct / 100m, MidpointRounding.AwayFromZero);
            var refunded = eligible.Sum(p => p.RefundedAmount);
            var net = Math.Max(0, gross - mdr - vat - reserve - refunded);

            var batch = new SettlementBatch
            {
                OrgId = tc.OrgId,
                SettlementCode = $"STL-{DateTime.Now:yyyyMMdd}-{Random.Shared.Next(100, 999)}",
                PeriodFrom = eligible.Min(p => p.CreatedAt),
                PeriodTo = DateTime.Now,
                CutOffAt = DateTime.Now,
                TxCount = eligible.Count,
                GrossAmount = gross,
                MdrFeeTotal = mdr,
                VatTotal = vat,
                ReserveHeld = reserve,
                RefundDeducted = refunded,
                NetPayoutAmount = net,
                Status = SettlementBatchStatus.PendingReview,
                MakerUser = GetActorEmail(user),
                CreatedAt = DateTime.Now
            };
            await using var tx = await db.Database.BeginTransactionAsync();
            db.SettlementBatches.Add(batch);
            await db.SaveChangesAsync();

            foreach (var p in eligible) p.SettlementBatchId = batch.Id;
            await WriteAuditAsync(db, tc.OrgId, user, "GenerateSettlement", "SettlementBatch", batch.SettlementCode, $"Tạo kỳ quyết toán {eligible.Count} GD, Net {net:N0} đ");
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            return Results.Ok(new { batch.Id, batch.SettlementCode, batch.TxCount, batch.GrossAmount, batch.NetPayoutAmount, status = batch.Status.ToString(), msg = $"Đã tạo kỳ quyết toán {batch.SettlementCode} ({eligible.Count} GD)." });
        });

        money.MapPost("/settlements/{id:long}/approve", async (long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            var batch = await db.SettlementBatches.FirstOrDefaultAsync(s => s.Id == id && s.OrgId == tc.OrgId);
            if (batch is null) return Results.NotFound(new { error = "Không tìm thấy kỳ quyết toán." });
            if (batch.Status is not (SettlementBatchStatus.PendingReview or SettlementBatchStatus.Open or SettlementBatchStatus.CutOffLocked))
                return Results.BadRequest(new { error = $"Không thể duyệt kỳ quyết toán ở trạng thái {batch.Status}." });

            var checker = GetActorEmail(user);
            if (string.Equals(checker, batch.MakerUser, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Người lập kỳ quyết toán không được tự duyệt. Cần một người khác duyệt." });
            batch.Status = SettlementBatchStatus.Approved;
            batch.CheckerUser = checker;
            batch.ApprovedAt = DateTime.Now;
            await WriteAuditAsync(db, tc.OrgId, user, "ApproveSettlement", "SettlementBatch", batch.SettlementCode, "Duyệt kỳ quyết toán");
            await db.SaveChangesAsync();
            return Results.Ok(new { batch.Id, batch.SettlementCode, status = batch.Status.ToString(), msg = "Đã duyệt kỳ quyết toán (Approved)." });
        });

        money.MapPost("/settlements/{id:long}/payout", async (long id, AppDbContext db, ITenantContext tc, ClaimsPrincipal user) =>
        {
            using var tx = await db.Database.BeginTransactionAsync();
            var batch = await db.SettlementBatches.FirstOrDefaultAsync(s => s.Id == id && s.OrgId == tc.OrgId);
            if (batch is null) return Results.NotFound(new { error = "Không tìm thấy kỳ quyết toán." });
            if (batch.Status != SettlementBatchStatus.Approved)
                return Results.BadRequest(new { error = $"Kỳ quyết toán phải ở trạng thái Approved trước khi giải ngân (hiện tại: {batch.Status})." });

            var bankAcc = await db.BankAccounts.Where(a => a.OrgId == tc.OrgId && a.Purpose == "Payout" && a.IsActive).OrderByDescending(a => a.IsDefault).FirstOrDefaultAsync();
            if (bankAcc is null || string.IsNullOrWhiteSpace(bankAcc.AccountNumber))
                return Results.BadRequest(new { error = "Chưa khai báo tài khoản nhận tiền quyết toán. Hãy thêm tài khoản chi (Payout) trước khi giải ngân." });
            var destBank = bankAcc.BankCode;
            var destBin = bankAcc.BankBin;
            var destAcc = bankAcc.AccountNumber;
            var destName = bankAcc.AccountHolderName;

            // Hoàn tiền hoặc khiếu nại phát sinh sau khi lập kỳ phải trừ ra, nếu không sẽ chi thừa.
            var inBatch = await db.Payments.Where(p => p.OrgId == tc.OrgId && p.SettlementBatchId == batch.Id).ToListAsync();
            var disputed = inBatch.Where(p => p.Status is PayStatus.Disputed or PayStatus.ChargebackLost).ToList();
            var refundedNow = inBatch.Except(disputed).Sum(p => p.RefundedAmount);
            var disputedNow = disputed.Sum(p => p.Amount);
            batch.NetPayoutAmount = Math.Max(0, batch.NetPayoutAmount - (refundedNow - batch.RefundDeducted) - (disputedNow - batch.ChargebackDeducted));
            batch.RefundDeducted = refundedNow;
            batch.ChargebackDeducted = disputedNow;

            // Auto chunk if > 499,999,999 VND per NAPAS 247 limit
            const long max247 = 499_000_000;
            var remaining = batch.NetPayoutAmount;
            var chunkIndex = 1;
            PayoutOrder? firstOrder = null;
            var actor = GetActorEmail(user);

            while (remaining > 0)
            {
                var amt = Math.Min(remaining, max247);
                var po = new PayoutOrder
                {
                    OrgId = tc.OrgId,
                    SettlementBatchId = batch.Id,
                    PayoutCode = $"PO-{DateTime.Now:yyyyMMdd}-{Random.Shared.Next(100, 999)}-{chunkIndex}",
                    PayoutType = "Settlement",
                    Amount = amt,
                    FeeAmount = 3_300,
                    DestBankCode = destBank,
                    DestBankBin = destBin,
                    DestAccountNo = destAcc,
                    DestAccountName = destName,
                    Remark = $"MINIPAY QUYET TOAN {batch.SettlementCode}",
                    Channel = "NAPAS247",
                    BankTraceNo = $"NP247-{DateTime.Now:HHmmssfff}{chunkIndex}",
                    Status = PayoutStatus.Succeeded,
                    RequiresTwoFactor = amt >= 10_000_000,
                    MakerUser = batch.MakerUser,
                    CheckerUser = actor,
                    CreatedAt = DateTime.Now,
                    ApprovedAt = DateTime.Now,
                    ExecutedAt = DateTime.Now
                };
                db.PayoutOrders.Add(po);
                await db.SaveChangesAsync();
                firstOrder ??= po;
                remaining -= amt;
                chunkIndex++;
            }

            batch.Status = SettlementBatchStatus.Settled;
            batch.PayoutOrderId = firstOrder?.Id;
            batch.SettledAt = DateTime.Now;

            foreach (var p in inBatch.Where(p => p.Status is PayStatus.Paid or PayStatus.PartiallyRefunded))
            {
                p.Status = PayStatus.SettledToBank;
                p.SettledAt = DateTime.Now;
            }

            await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.Available, "Debit", batch.NetPayoutAmount, "SettlementBatch", batch.SettlementCode, $"Giải ngân kỳ {batch.SettlementCode}");
            await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.EscrowAsset, "Debit", batch.NetPayoutAmount, "SettlementBatch", batch.SettlementCode, $"Chi chuyển khoản quyết toán {batch.SettlementCode}");
            if (batch.ReserveHeld > 0)
            {
                var org = await db.Orgs.AsNoTracking().FirstOrDefaultAsync(o => o.Id == tc.OrgId);
                var holdDays = org is { ReserveHoldDays: > 0 } ? org.ReserveHoldDays : 30;
                var reservePct = org?.RollingReservePercent ?? 2.0m;
                var now = DateTime.Now;

                await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.Available, "Debit", batch.ReserveHeld, "SettlementBatch", batch.SettlementCode, $"Chuyển trích ký quỹ dự phòng {batch.SettlementCode}", actor);
                await VietQrService.PostLedgerAsync(db, tc.OrgId, LedgerBucket.RollingReserve, "Credit", batch.ReserveHeld, "SettlementBatch", batch.SettlementCode, $"Trích ký quỹ dự phòng {batch.SettlementCode}", actor);
                db.RollingReserveHolds.Add(new RollingReserveHold
                {
                    OrgId = tc.OrgId,
                    HoldCode = $"RES-{now:yyyyMMdd}-{batch.Id}-{Random.Shared.Next(100, 999)}",
                    SettlementBatchCode = batch.SettlementCode,
                    HoldAmount = batch.ReserveHeld,
                    ReservePercent = reservePct,
                    HoldDays = holdDays,
                    ReleaseDueAt = now.AddDays(holdDays),
                    Status = "Held",
                    CreatedAt = now
                });
            }

            await WriteAuditAsync(db, tc.OrgId, user, "SettlePayout", "SettlementBatch", batch.SettlementCode, $"Giải ngân {batch.NetPayoutAmount:N0} đ ({chunkIndex - 1} lệnh)");
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            return Results.Ok(new { batch.Id, batch.SettlementCode, status = batch.Status.ToString(), payoutChunks = chunkIndex - 1, msg = $"Đã giải ngân thành công {batch.NetPayoutAmount:N0} đ sang TK {destBank} {destAcc}." });
        });

        g.MapGet("/settlements/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.SettlementBatches.AsNoTracking().Where(s => s.OrgId == tc.OrgId).OrderByDescending(s => s.CreatedAt).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("QuyetToan",
                ["Mã kỳ quyết toán", "Số GD", "Gross (VND)", "Phí MDR", "VAT", "Hoàn tiền", "Giữ Rolling Reserve", "Thực nhận Net (VND)", "Trạng thái", "Ngày tạo", "Ngày giải ngân"],
                rows.Select(s => new object?[] { s.SettlementCode, s.TxCount, s.GrossAmount, s.MdrFeeTotal, s.VatTotal, s.RefundDeducted, s.ReserveHeld, s.NetPayoutAmount, s.Status.ToString(), s.CreatedAt.ToString("yyyy-MM-dd HH:mm"), s.SettledAt?.ToString("yyyy-MM-dd HH:mm") ?? "-" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-quyet-toan-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/settlements/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.SettlementBatches.AsNoTracking().Where(s => s.OrgId == tc.OrgId).OrderByDescending(s => s.CreatedAt).ToListAsync();
            var bytes = exp.BuildTablePdf(
                "BẢNG KÊ QUYẾT TOÁN ĐỊNH KỲ T+N (SETTLEMENT BATCHES)",
                $"Tổng kỳ: {rows.Count} | Tổng Gross: {rows.Sum(x => x.GrossAmount):N0} đ | Tổng Net giải ngân: {rows.Sum(x => x.NetPayoutAmount):N0} đ",
                [("TỔNG GROSS", $"{rows.Sum(x => x.GrossAmount):N0} đ", "#0F766E"), ("TỔNG PHÍ MDR+VAT", $"{rows.Sum(x => x.MdrFeeTotal + x.VatTotal):N0} đ", "#0284C7"), ("ROLLING RESERVE", $"{rows.Sum(x => x.ReserveHeld):N0} đ", "#B45309"), ("THỰC NHẬN NET", $"{rows.Sum(x => x.NetPayoutAmount):N0} đ", "#059669")],
                ["Mã kỳ QT", "Số GD", "Gross (VND)", "MDR + VAT", "Reserve", "Thực nhận Net", "Trạng thái", "Ngày tạo"],
                [1.6, 0.6, 1.4, 1.2, 1.2, 1.5, 1.2, 1.2],
                [false, true, true, true, true, true, false, false],
                rows.Select(s => new[] { s.SettlementCode, s.TxCount.ToString(), $"{s.GrossAmount:N0}", $"{(s.MdrFeeTotal + s.VatTotal):N0}", $"{s.ReserveHeld:N0}", $"{s.NetPayoutAmount:N0}", s.Status.ToString(), s.CreatedAt.ToString("dd/MM/yy") }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-quyet-toan-{DateTime.Now:yyyyMMdd}.pdf");
        });

        // Payouts & Ledger
        g.MapGet("/payouts", async (AppDbContext db, ITenantContext tc, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            page = Math.Max(1, page);
            var q = db.PayoutOrders.Where(p => p.OrgId == tc.OrgId);
            var totalCount = await q.CountAsync();
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            var rows = await q.OrderByDescending(p => p.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                items = rows.Select(p => new
                {
                    p.Id, p.PayoutCode, p.PayoutType, p.Amount, p.FeeAmount, p.DestBankCode, p.DestBankBin,
                    p.DestAccountNo, p.DestAccountName, p.Remark, p.Channel, p.BankTraceNo,
                    status = p.Status.ToString(), p.RequiresTwoFactor, p.MakerUser, p.CheckerUser,
                    p.CreatedAt, p.ApprovedAt, p.ExecutedAt
                }),
                totalCount, page, pageSize, totalPages
            });
        });

        g.MapGet("/payouts/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.PayoutOrders.AsNoTracking().Where(p => p.OrgId == tc.OrgId).OrderByDescending(p => p.CreatedAt).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("LenhChiHo",
                ["Mã lệnh chi", "Loại", "Kênh", "Số tiền (VND)", "Phí", "NH nhận", "Số TK nhận", "Chủ TK", "Mã Trace NH", "2FA QĐ2345", "Trạng thái", "Ngày thực hiện"],
                rows.Select(p => new object?[] { p.PayoutCode, p.PayoutType, p.Channel, p.Amount, p.FeeAmount, p.DestBankCode, p.DestAccountNo, p.DestAccountName, p.BankTraceNo ?? "-", p.RequiresTwoFactor ? "Có" : "Không", p.Status.ToString(), p.ExecutedAt?.ToString("yyyy-MM-dd HH:mm") ?? "-" }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-chi-ho-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/payouts/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var rows = await db.PayoutOrders.AsNoTracking().Where(p => p.OrgId == tc.OrgId).OrderByDescending(p => p.CreatedAt).ToListAsync();
            var bytes = exp.BuildTablePdf(
                "BÁO CÁO LỆNH CHI HỘ (NAPAS 24/7 & CITAD PAYOUTS)",
                $"Tổng số lệnh: {rows.Count} | Tổng giá trị giải ngân: {rows.Sum(x => x.Amount):N0} đ",
                [("TỔNG LỆNH", rows.Count.ToString(), "#0F766E"), ("THÀNH CÔNG", rows.Count(x => x.Status == PayoutStatus.Succeeded).ToString(), "#059669"), ("TỔNG CHI", $"{rows.Sum(x => x.Amount):N0} đ", "#0284C7"), ("QĐ 2345 2FA", rows.Count(x => x.RequiresTwoFactor).ToString(), "#B45309")],
                ["Mã lệnh", "Loại", "Kênh", "NH", "STK nhận", "Số tiền (VND)", "Mã Trace", "Trạng thái"],
                [1.5, 1.0, 1.0, 0.7, 1.3, 1.4, 1.3, 1.1],
                [false, false, false, false, false, true, false, false],
                rows.Select(p => new[] { p.PayoutCode, p.PayoutType, p.Channel, p.DestBankCode, p.DestAccountNo, $"{p.Amount:N0}", p.BankTraceNo ?? "-", p.Status.ToString() }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-chi-ho-{DateTime.Now:yyyyMMdd}.pdf");
        });

        g.MapGet("/ledger", async (AppDbContext db, ITenantContext tc, int page = 1, int pageSize = 15) =>
        {
            pageSize = NormalizePageSize(pageSize);
            page = Math.Max(1, page);
            var accounts = await db.LedgerAccounts.AsNoTracking().Where(a => a.OrgId == tc.OrgId || a.OrgId == null).OrderBy(a => a.BucketType).ToListAsync();
            var eq = db.LedgerEntries.AsNoTracking().Where(e => e.OrgId == tc.OrgId || e.OrgId == null);
            var totalCount = await eq.CountAsync();
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            var entries = await eq.OrderByDescending(e => e.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                accounts = accounts.Select(a => new { a.Id, a.AccountNo, bucket = a.BucketType.ToString(), a.Currency, a.Balance, a.UpdatedAt }),
                entries = new { items = entries, totalCount, page, pageSize, totalPages }
            });
        });

        g.MapGet("/ledger/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var entries = await db.LedgerEntries.AsNoTracking().Where(e => e.OrgId == tc.OrgId || e.OrgId == null).OrderByDescending(e => e.CreatedAt).ToListAsync();
            var bytes = exp.BuildGenericTableExcel("SoCaiKep",
                ["Mã lô bút toán", "Chiều", "Số tiền (VND)", "Số dư trước", "Số dư sau", "Loại chứng từ", "Mã tham chiếu", "Diễn giải", "Người ghi", "Thời gian"],
                entries.Select(e => new object?[] { e.JournalBatchId, e.Direction, e.Amount, e.BalanceBefore, e.BalanceAfter, e.RefType, e.RefId, e.Description, e.CreatedBy, e.CreatedAt.ToString("yyyy-MM-dd HH:mm") }));
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"minipay-so-cai-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/ledger/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp) =>
        {
            var accounts = await db.LedgerAccounts.AsNoTracking().Where(a => a.OrgId == tc.OrgId || a.OrgId == null).ToListAsync();
            var entries = await db.LedgerEntries.Where(e => e.OrgId == tc.OrgId || e.OrgId == null).OrderByDescending(e => e.CreatedAt).Take(100).ToListAsync();
            var escrow = accounts.Where(a => a.BucketType == LedgerBucket.EscrowAsset).Sum(a => a.Balance);
            var avail = accounts.Where(a => a.BucketType == LedgerBucket.Available).Sum(a => a.Balance);
            var reserve = accounts.Where(a => a.BucketType == LedgerBucket.RollingReserve).Sum(a => a.Balance);
            var dispute = accounts.Where(a => a.BucketType == LedgerBucket.DisputeHold).Sum(a => a.Balance);

            var bytes = exp.BuildTablePdf(
                "SỔ CÁI KÉP TÀI KHOẢN ĐẢM BẢO (DOUBLE-ENTRY ESCROW LEDGER)",
                $"Tổng bút toán: {entries.Count} | Tuân thủ tách bạch tiền giữ hộ TT 40/2024/TT-NHNN",
                [("ESCROW ASSET", $"{escrow:N0} đ", "#0F766E"), ("KHẢ DỤNG (AVAILABLE)", $"{avail:N0} đ", "#059669"), ("ROLLING RESERVE", $"{reserve:N0} đ", "#B45309"), ("DISPUTE HOLD", $"{dispute:N0} đ", "#DC2626")],
                ["Mã bút toán", "Chiều", "Số tiền (VND)", "Sau GD (VND)", "Chứng từ", "Diễn giải", "Thời gian"],
                [1.5, 0.7, 1.2, 1.2, 1.3, 2.5, 1.1],
                [false, false, true, true, false, false, false],
                entries.Select(e => new[] { e.JournalBatchId, e.Direction, $"{e.Amount:N0}", $"{e.BalanceAfter:N0}", e.RefId, e.Description, e.CreatedAt.ToString("dd/MM/yy HH:mm") }).ToList());
            return Results.File(bytes, "application/pdf", $"minipay-so-cai-{DateTime.Now:yyyyMMdd}.pdf");
        });
    }

    internal static int NormalizePageSize(int pageSize) => pageSize is 15 or 25 or 50 ? pageSize : 15;

    internal static object Paginate<T>(IEnumerable<T> source, int page, int pageSize)
    {
        var list = source.ToList();
        var totalCount = list.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        if (page > totalPages) page = totalPages;
        var items = list.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return new { items, totalCount, page, pageSize, totalPages };
    }

    /// <summary>Người thực hiện thật. Không có danh tính thì từ chối, không ghi tên mặc định vào sổ.</summary>
    internal static string GetActorEmail(ClaimsPrincipal user)
        => RealActor(user) ?? throw new UnauthorizedAccessException("Phiên đăng nhập không có danh tính người thực hiện.");

    private static string? RealActor(ClaimsPrincipal user)
        => new[] { user.FindFirst("email")?.Value, user.Identity?.Name, user.FindFirst("sub")?.Value }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    // Tên vai kế toán, thủ quỹ, đối soát trùng danh sách vai của trợ lý (PayCopilotTools).
    private static readonly HashSet<string> MoneyRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Admin", "SuperAdmin", "Manager", "QuanLy", "Quản lý", "Accountant", "KeToan", "Kế toán",
        "Finance", "Treasury", "ThuQuy", "Reconciler", "DoiSoat"
    };

    internal static bool CanMoveMoney(ClaimsPrincipal user) =>
        RealActor(user) is not null && user.Claims.Any(c => c.Type is "role" or ClaimTypes.Role && MoneyRoles.Contains(c.Value));

    /// <summary>Lệnh chi, hoàn tiền, ghi sổ cái, đổi trạng thái giao dịch: chỉ Kế toán, Quản lý, Admin có danh tính thật.</summary>
    internal static T RequireMoneyRole<T>(this T builder) where T : IEndpointConventionBuilder =>
        builder.RequireAuthorization(p => p.RequireAssertion(c => CanMoveMoney(c.User)));

    internal static async Task WriteAuditAsync(AppDbContext db, Guid? orgId, ClaimsPrincipal user, string action, string entity, string entityId, string detail)
    {
        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = GetActorEmail(user),
            Role = user.FindFirst("role")?.Value ?? "Operator",
            Action = action,
            EntityName = entity,
            EntityId = entityId,
            Detail = detail,
            CreatedAt = DateTime.Now
        });
        await Task.CompletedTask;
    }
}

public sealed record CreatePaymentV1Dto(long Amount, string? OrderId, string? OrderInfo, string? Provider, string? BankCode, string? IdempotencyKey, bool StartAsInitiated = false);
public sealed record CaptureDto(string? BankCode, string? BankTxnNo);
public sealed record CreateRefundDto(long PaymentIntentId, long Amount, string? ReasonCode, string? ReasonNote, string? RefundChannel, string? TargetBankCode, string? TargetAccountNo);
public sealed record RejectDto(string? Reason);
public sealed record CreateChargebackDto(long PaymentIntentId, long DisputeAmount, string? NetworkCaseRef, string? ReasonCode, string? EvidenceSummary);
public sealed record SubmitEvidenceDto(string? EvidenceSummary);
public sealed record ResolveChargebackDto(bool Won, string? Note);
public sealed record ResolveV2Dto(string? ResolutionAction, string? Note);
