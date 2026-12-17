using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;
using VinaCore.Core.Copilot;

namespace MiniPay.Services;

internal static partial class PayCopilotHelper
{
    public static IServiceScope CreateTenantScope(IServiceScopeFactory scopeFactory, CopilotActorContext actor)
    {
        var scope = scopeFactory.CreateScope();
        var tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        if (Guid.TryParse(actor.TenantId, out var tid) && tid != Guid.Empty)
        {
            tenant.OrgId = tid;
        }
        return scope;
    }

    public static string? ExtractStringArg(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (args.TryGetValue(k, out var val) && val is not null)
            {
                var s = val.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
        }
        return null;
    }

    public static long ExtractAmountVnd(IReadOnlyDictionary<string, object?> args, long fallback = 1_000_000)
    {
        foreach (var key in new[] { "amount", "amountVnd", "soTien" })
        {
            if (args.TryGetValue(key, out var raw) && raw is not null)
            {
                if (raw is long l && l > 0) return l;
                if (raw is int i && i > 0) return i;
                if (raw is decimal d && d > 0) return (long)d;
                if (raw is double db && db > 0) return (long)db;
                var parsed = ParseVietnameseMoney(raw.ToString());
                if (parsed > 0) return parsed;
            }
        }

        var query = ExtractStringArg(args, "query") ?? string.Empty;
        var fromQuery = ParseVietnameseMoney(query);
        return fromQuery > 0 ? fromQuery : fallback;
    }

    private static long ParseVietnameseMoney(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;

        var millionMatch = MillionMoneyRegex().Match(text);
        if (millionMatch.Success &&
            decimal.TryParse(millionMatch.Groups[1].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var milVal) &&
            milVal > 0)
        {
            return (long)Math.Round(milVal * 1_000_000m, MidpointRounding.AwayFromZero);
        }

        var thousandMatch = ThousandMoneyRegex().Match(text);
        if (thousandMatch.Success &&
            decimal.TryParse(thousandMatch.Groups[1].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var kVal) &&
            kVal > 0)
        {
            return (long)Math.Round(kVal * 1_000m, MidpointRounding.AwayFromZero);
        }

        var formattedMatch = FormattedVndRegex().Match(text);
        if (formattedMatch.Success)
        {
            var digits = new string(formattedMatch.Value.Where(char.IsDigit).ToArray());
            if (long.TryParse(digits, out var amt) && amt >= 1_000) return amt;
        }

        foreach (Match m in PlainDigitsRegex().Matches(text))
        {
            if (long.TryParse(m.Value, out var val) && val >= 10_000) return val;
        }

        return 0;
    }

    public static string ExtractBankCode(IReadOnlyDictionary<string, object?> args, string fallback = "VCB")
    {
        var explicitBank = ExtractStringArg(args, "bankCode", "bank");
        if (!string.IsNullOrWhiteSpace(explicitBank)) return explicitBank.ToUpperInvariant();
        var query = (ExtractStringArg(args, "query") ?? string.Empty).ToUpperInvariant();
        var m = BankCodeRegex().Match(query);
        return m.Success ? m.Value : fallback;
    }

    public static string ExtractOrderId(IReadOnlyDictionary<string, object?> args)
    {
        var explicitId = ExtractStringArg(args, "orderId", "code");
        if (!string.IsNullOrWhiteSpace(explicitId) &&
            !explicitId.Equals("VCB", StringComparison.OrdinalIgnoreCase) &&
            !explicitId.Equals("TCB", StringComparison.OrdinalIgnoreCase) &&
            !explicitId.Equals("BIDV", StringComparison.OrdinalIgnoreCase))
        {
            return explicitId.ToUpperInvariant();
        }
        var query = (ExtractStringArg(args, "query") ?? string.Empty).ToUpperInvariant();
        var m = OrderCodeRegex().Match(query);
        return m.Success ? m.Value : $"ORD-{DateTime.Now:HHmmss}";
    }

    public static string BuildActorEmail(CopilotActorContext actor)
        => string.IsNullOrWhiteSpace(actor.Email) ? $"{actor.UserId}@minipay.vn" : actor.Email;

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(?:triệu|trieu|tr)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MillionMoneyRegex();

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(?:nghìn|nghin|k)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ThousandMoneyRegex();

    [GeneratedRegex(@"\b\d{1,3}(?:[.,]\d{3}){1,4}(?![.,\d])")]
    private static partial Regex FormattedVndRegex();

    [GeneratedRegex(@"\b\d{5,12}(?!\d)")]
    private static partial Regex PlainDigitsRegex();

    [GeneratedRegex(@"\b(VCB|TCB|BIDV|ACB|VPBANK|TPB|MB)\b")]
    private static partial Regex BankCodeRegex();

    [GeneratedRegex(@"\b(?:ORD|DH|INV|SO|PO)-[A-Z0-9-]{2,18}\b")]
    private static partial Regex OrderCodeRegex();
}

public sealed class CheckPaymentAndEscrowBalanceTool(IServiceScopeFactory scopeFactory) : IVinaCopilotTool
{
    public string Name => "check_payment_and_escrow_balance";
    public string DisplayName => "Kiểm tra Số dư Escrow & Dòng tiền Thanh toán";
    public string Description => "Tra cứu số dư Sổ cái Kép (Escrow, Khả dụng, Rolling Reserve, Phong tỏa tranh chấp, Phí sàn) và tình trạng thanh toán hiện tại.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["Admin", "ThuQuy", "Treasury", "DoiSoat", "Reconciler", "Accountant", "Finance", "User"];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("bucket", "string", "Ngăn sổ cái cần lọc (tùy chọn: EscrowAsset, Available, RollingReserve, DisputeHold)", false)
    ];
    public IReadOnlyList<string> VietnameseKeywords =>
        ["so du", "escrow", "ky quy", "rolling reserve", "available", "tien giu ho", "so cai", "dispute hold", "thanh khoan", "kiem tra so du"];

    public async Task<CopilotToolResult> ExecuteAsync(IReadOnlyDictionary<string, object?> arguments, CopilotActorContext actor, CancellationToken ct = default)
    {
        using var scope = PayCopilotHelper.CreateTenantScope(scopeFactory, actor);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orgId = scope.ServiceProvider.GetRequiredService<ITenantContext>().OrgId;

        var accounts = await db.LedgerAccounts.AsNoTracking()
            .Where(a => a.OrgId == orgId || a.OrgId == null)
            .ToListAsync(ct);

        var escrow = accounts.Where(a => a.BucketType == LedgerBucket.EscrowAsset).Sum(a => a.Balance);
        var available = accounts.Where(a => a.BucketType == LedgerBucket.Available).Sum(a => a.Balance);
        var reserve = accounts.Where(a => a.BucketType == LedgerBucket.RollingReserve).Sum(a => a.Balance);
        var dispute = accounts.Where(a => a.BucketType == LedgerBucket.DisputeHold).Sum(a => a.Balance);
        var pending = accounts.Where(a => a.BucketType == LedgerBucket.PendingUnreconciled).Sum(a => a.Balance);
        var platformFee = accounts.Where(a => a.BucketType == LedgerBucket.PlatformFeeRevenue).Sum(a => a.Balance);

        var payments = await db.Payments.AsNoTracking().Where(p => p.OrgId == orgId).ToListAsync(ct);
        var paidTotal = payments.Where(p => p.Status is PayStatus.Paid or PayStatus.SettledToBank).Sum(p => p.Amount);
        var reserveHolds = await db.RollingReserveHolds.AsNoTracking().Where(r => r.OrgId == orgId).ToListAsync(ct);
        var activeReserves = reserveHolds.Count(r => r.Status != "Released");

        IReadOnlyList<IReadOnlyList<string>> rows =
        [
            ["Tài khoản Đảm bảo (Escrow TT40)", escrow.ToString("N0") + " đ", "Tài sản bảo chứng ngân hàng"],
            ["Số dư Khả dụng (Available)", available.ToString("N0") + " đ", "Sẵn sàng chi hộ quyết toán T+N"],
            ["Ký quỹ Dự phòng (Rolling Reserve)", reserve.ToString("N0") + " đ", $"{activeReserves} khoản đang giữ"],
            ["Phong tỏa Tranh chấp (Dispute Hold)", dispute.ToString("N0") + " đ", "Tạm giữ chờ kháng cáo Chargeback"],
            ["Chờ đối soát (Pending Unreconciled)", pending.ToString("N0") + " đ", "Đợi khớp sao kê ngân hàng"],
            ["Doanh thu Phí sàn (Platform Fee)", platformFee.ToString("N0") + " đ", $"{payments.Count} GD tổng ({paidTotal:N0} đ thu xong)"]
        ];

        return new CopilotToolResult(
            Summary: $"Số dư **Escrow** hiện đạt **{escrow:N0} đ**, **Khả dụng** **{available:N0} đ**, **Ký quỹ Rolling Reserve** **{reserve:N0} đ** ({activeReserves} khoản), **Phong tỏa Dispute** **{dispute:N0} đ**.",
            Table: new CopilotTableData(
                Title: "Tổng hợp Sổ cái Escrow & Dòng tiền MiniPay",
                Columns: ["Ngăn Số dư (Ledger Bucket)", "Số tiền (VND)", "Ghi chú kiểm soát"],
                Rows: rows),
            ExportLinks:
            [
                new("Xuất Excel Thanh toán (.xlsx)", "xlsx", "/api/v1/export/payments.xlsx"),
                new("In PDF Báo cáo Thanh toán", "pdf", "/api/v1/export/payments.pdf"),
                new("Xuất Excel Quyết toán (.xlsx)", "xlsx", "/api/v1/settlements/export.xlsx")
            ]);
    }
}

public sealed class ListUnmatchedBankRecordsTool(IServiceScopeFactory scopeFactory) : IVinaCopilotTool
{
    public string Name => "list_unmatched_bank_records";
    public string DisplayName => "Danh sách Giao dịch / Sao kê Chưa khớp Đối soát";
    public string Description => "Liệt kê các dòng sao kê ngân hàng bị lệch tiền (AmountMismatch), chưa tìm thấy (NotFound) hoặc giao dịch đã thu chưa đối soát.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["Admin", "ThuQuy", "Treasury", "DoiSoat", "Reconciler", "Accountant", "Finance", "User"];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("bankCode", "string", "Mã ngân hàng lọc (VCB, TCB, MB...)", false),
        new("q", "string", "Từ khóa mã GD / TxnRef", false)
    ];
    public IReadOnlyList<string> VietnameseKeywords =>
        ["chua khop", "unmatched", "sai lech", "lech sao ke", "doi soat", "khong tim thay", "mismatch", "sao ke", "sao ke ngan hang"];

    public async Task<CopilotToolResult> ExecuteAsync(IReadOnlyDictionary<string, object?> arguments, CopilotActorContext actor, CancellationToken ct = default)
    {
        using var scope = PayCopilotHelper.CreateTenantScope(scopeFactory, actor);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orgId = scope.ServiceProvider.GetRequiredService<ITenantContext>().OrgId;
        var bankFilter = PayCopilotHelper.ExtractStringArg(arguments, "bankCode");

        var batchLookup = await db.ReconcileBatches.AsNoTracking()
            .Where(b => b.OrgId == orgId)
            .ToDictionaryAsync(b => b.Id, b => new { b.BatchCode, b.BankCode }, ct);

        var detailQuery = db.ReconcileDetails.AsNoTracking()
            .Where(d => d.OrgId == orgId && d.MatchStatus != MatchStatus.Matched);

        var unmatchedDetails = await detailQuery
            .OrderByDescending(d => d.TxnTime)
            .Take(20)
            .AsNoTracking().ToListAsync(ct);

        var rows = new List<IReadOnlyList<string>>();
        foreach (var d in unmatchedDetails)
        {
            var batchInfo = batchLookup.TryGetValue(d.BatchId, out var bi) ? bi : null;
            if (!string.IsNullOrWhiteSpace(bankFilter) &&
                !(batchInfo?.BankCode.Equals(bankFilter, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                continue;
            }
            rows.Add(new[]
            {
                batchInfo?.BatchCode ?? $"REC#{d.BatchId}",
                string.IsNullOrWhiteSpace(d.TxnRef) ? d.BankTxnNo : d.TxnRef!,
                batchInfo?.BankCode ?? "-",
                d.Amount.ToString("N0") + " đ",
                d.MatchStatus.ToString(),
                d.DiscrepancyReason ?? "Cần kiểm tra"
            });
        }

        var unreconciledPayments = await db.Payments.AsNoTracking()
            .Where(p => p.OrgId == orgId && (p.Status == PayStatus.Paid || p.Status == PayStatus.SettledToBank) && !p.IsReconciled)
            .OrderByDescending(p => p.CreatedAt)
            .Take(10)
            .ToListAsync(ct);

        foreach (var p in unreconciledPayments)
        {
            if (!string.IsNullOrWhiteSpace(bankFilter) &&
                !(p.BankCode?.Equals(bankFilter, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                continue;
            }
            rows.Add(new[]
            {
                "Hệ thống chưa lên sao kê",
                p.TxnRef,
                p.BankCode ?? p.Provider.ToUpperInvariant(),
                p.Amount.ToString("N0") + " đ",
                p.Status.ToString(),
                p.OrderInfo
            });
        }

        return new CopilotToolResult(
            Summary: $"Phát hiện **{unmatchedDetails.Count} dòng sao kê sai lệch/chưa khớp** và **{unreconciledPayments.Count} giao dịch đã thu chờ đối soát**.",
            Table: new CopilotTableData(
                Title: "Danh sách Dòng Sao kê & Giao dịch Chưa khớp",
                Columns: ["Đợt / Nguồn", "Mã GD / TxnRef", "NH / Kênh", "Số tiền (VND)", "Trạng thái", "Chi tiết sai lệch"],
                Rows: rows),
            ExportLinks:
            [
                new("Xuất Excel Đối soát (.xlsx)", "xlsx", "/api/v1/reconcile/batches/export.xlsx"),
                new("In PDF Báo cáo Đối soát", "pdf", "/api/v1/reconcile/batches/export.pdf")
            ]);
    }
}

public sealed class CreateVietQrPaymentDraftTool(IServiceScopeFactory scopeFactory) : IVinaCopilotTool
{
    public string Name => "create_vietqr_payment_draft";
    public string DisplayName => "Tạo Mã Thanh toán VietQR EMVCo";
    public string Description => "Khởi tạo ý định thanh toán VietQR NAPAS 247 (EMVCo CRC16), tính tự động phí MDR/VAT và lưu nháp chờ thanh toán (có Thẻ Xác Nhận).";
    public CopilotAccessMode AccessMode => CopilotAccessMode.Mutating;
    public IReadOnlyList<string> AllowedRoles => ["Admin", "ThuQuy", "Treasury", "DoiSoat", "Reconciler", "Accountant", "Sales", "User"];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("amount", "number", "Số tiền cần thu (VND, > 0)", true),
        new("orderId", "string", "Mã đơn hàng (VD: ORD-2026)", false),
        new("bankCode", "string", "Mã ngân hàng thụ hưởng (VCB, TCB, MB, BIDV...)", false),
        new("orderInfo", "string", "Nội dung chuyển khoản", false)
    ];
    public IReadOnlyList<string> VietnameseKeywords =>
        ["vietqr", "tao ma qr", "tao thanh toan", "qr napas", "tao don thanh toan", "thu tien", "emvco", "tao giao dich"];

    public async Task<CopilotToolResult> ExecuteAsync(IReadOnlyDictionary<string, object?> arguments, CopilotActorContext actor, CancellationToken ct = default)
    {
        using var scope = PayCopilotHelper.CreateTenantScope(scopeFactory, actor);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orgId = scope.ServiceProvider.GetRequiredService<ITenantContext>().OrgId;

        var amount = PayCopilotHelper.ExtractAmountVnd(arguments, 1_500_000);
        if (amount <= 0)
        {
            return new CopilotToolResult("Số tiền tạo VietQR phải lớn hơn 0 VND.");
        }

        var bankCode = PayCopilotHelper.ExtractBankCode(arguments, "VCB");
        var orderId = PayCopilotHelper.ExtractOrderId(arguments);
        var orderInfo = PayCopilotHelper.ExtractStringArg(arguments, "orderInfo") ?? $"Thanh toan VietQR don {orderId}";
        var txnRef = $"TXN-VQR-{DateTime.Now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}";

        var bankParser = await db.BankCatalogAndParsers.FirstOrDefaultAsync(b => b.BankCode == bankCode, ct);
        var escrowAcc = await db.BankAccounts.FirstOrDefaultAsync(a => a.Purpose == "Escrow" && a.IsActive, ct);
        var bankBin = bankParser?.NapasBin ?? escrowAcc?.BankBin ?? "970436";
        var acctNo = escrowAcc?.AccountNumber ?? "0011004123456";

        var qrPayload = VietQrService.BuildEmvCoPayload(bankBin, acctNo, amount, txnRef, "MINIPAY");
        var (mdr, vat, net) = await VietQrService.ComputeMdrAsync(db, orgId, "vietqr", amount);

        var intent = new PaymentIntent
        {
            OrgId = orgId,
            TxnRef = txnRef,
            OrderId = orderId,
            Amount = amount,
            OrderInfo = orderInfo,
            Provider = "vietqr",
            BankCode = bankCode,
            Status = PayStatus.Pending,
            PlatformFeeAmount = mdr,
            VatOnFeeAmount = vat,
            NetAmount = net,
            VietQrPayload = qrPayload,
            CreatedAt = DateTime.Now,
            ExpiresAt = DateTime.Now.AddHours(24)
        };
        db.Payments.Add(intent);
        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = PayCopilotHelper.BuildActorEmail(actor),
            Role = string.Join(",", actor.Roles),
            Action = "CopilotCreateVietQR",
            EntityName = "PaymentIntent",
            EntityId = txnRef,
            Detail = $"Khởi tạo VietQR {amount:N0} đ cho đơn {orderId} qua {bankCode} (MDR+VAT {mdr + vat:N0} đ)",
            CreatedAt = DateTime.Now
        });
        await db.SaveChangesAsync(ct);

        return new CopilotToolResult(
            Summary: $"Đã tạo giao dịch VietQR **{txnRef}** số tiền **{amount:N0} đ** (Ngân hàng **{bankCode}** · Phí MDR+VAT **{mdr + vat:N0} đ** · Thực nhận **{net:N0} đ**).",
            EntityCode: txnRef,
            Table: new CopilotTableData(
                Title: $"Chi tiết VietQR {txnRef}",
                Columns: ["Mã GD", "Mã Đơn", "Ngân hàng", "Số tiền (VND)", "Phí MDR + VAT", "Net Thực nhận", "EMVCo QR (trích đoạn)"],
                Rows:
                [
                    [
                        txnRef,
                        orderId,
                        $"{bankCode} ({bankBin})",
                        amount.ToString("N0") + " đ",
                        (mdr + vat).ToString("N0") + " đ",
                        net.ToString("N0") + " đ",
                        qrPayload.Length > 36 ? qrPayload[..36] + "..." : qrPayload
                    ]
                ]),
            ExportLinks:
            [
                new("In Biên lai PDF", "pdf", $"/api/v1/export/payments/{intent.Id}/receipt.pdf"),
                new("Xuất Excel Giao dịch (.xlsx)", "xlsx", "/api/v1/export/payments.xlsx")
            ]);
    }
}

public sealed class RunFeeAuditCheckTool(IServiceScopeFactory scopeFactory) : IVinaCopilotTool
{
    public string Name => "run_fee_audit_check";
    public string DisplayName => "Chạy Kiểm toán Phí Ngân hàng & MDR";
    public string Description => "Đối chiếu phí ngân hàng/cổng thực thu với Biểu phí MDR chuẩn cho các giao dịch đã thu, phát hiện thu thừa (Overcharged) và ghi nhận kết quả kiểm toán.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.Mutating;
    public IReadOnlyList<string> AllowedRoles => ["Admin", "ThuQuy", "Treasury", "DoiSoat", "Reconciler", "Accountant", "Finance"];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("channel", "string", "Lọc kênh cần kiểm toán (tùy chọn: VIETQR, VNPAY, MOMO)", false)
    ];
    public IReadOnlyList<string> VietnameseKeywords =>
        ["kiem toan phi", "audit phi", "doi chieu phi", "chenh lech phi", "vuot tran", "mdr", "chay kiem toan", "fee audit"];

    public async Task<CopilotToolResult> ExecuteAsync(IReadOnlyDictionary<string, object?> arguments, CopilotActorContext actor, CancellationToken ct = default)
    {
        using var scope = PayCopilotHelper.CreateTenantScope(scopeFactory, actor);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orgId = scope.ServiceProvider.GetRequiredService<ITenantContext>().OrgId;
        var channelFilter = PayCopilotHelper.ExtractStringArg(arguments, "channel")?.ToUpperInvariant();

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.OrgId == orgId && (p.Status == PayStatus.Paid || p.Status == PayStatus.SettledToBank))
            .OrderByDescending(p => p.CreatedAt)
            .Take(20)
            .ToListAsync(ct);

        var existingRefs = (await db.BankFeeAuditItems.AsNoTracking()
            .Where(a => a.OrgId == orgId)
            .Select(a => a.PaymentTxnRef)
            .ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int created = 0;
        foreach (var p in payments)
        {
            if (existingRefs.Contains(p.TxnRef)) continue;
            var channel = VietQrService.MapProviderToChannel(p.Provider);
            if (!string.IsNullOrWhiteSpace(channelFilter) && !channel.Equals(channelFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            var (expectedFee, _, _) = await VietQrService.ComputeMdrAsync(db, orgId, p.Provider, p.Amount);
            var cogs = (long)Math.Round(expectedFee * 0.55m, MidpointRounding.AwayFromZero);
            var actual = p.PlatformFeeAmount > 0 ? p.PlatformFeeAmount : expectedFee;
            var variance = actual - expectedFee;
            var status = variance > 0 ? "Overcharged" : variance < 0 ? "Undercharged" : "Matched";

            db.BankFeeAuditItems.Add(new BankFeeAuditItem
            {
                OrgId = orgId,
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
            existingRefs.Add(p.TxnRef);
            created++;
        }

        var runCode = $"AUDRUN-{DateTime.Now:yyyyMMddHHmmss}";
        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = PayCopilotHelper.BuildActorEmail(actor),
            Role = string.Join(",", actor.Roles),
            Action = "CopilotRunBankFeeAudit",
            EntityName = "BankFeeAuditItem",
            EntityId = runCode,
            Detail = $"PayOpsCopilot chạy kiểm toán phí ngân hàng: bổ sung {created} dòng mới.",
            CreatedAt = DateTime.Now
        });
        await db.SaveChangesAsync(ct);

        var allItems = await db.BankFeeAuditItems.AsNoTracking()
            .Where(a => a.OrgId == orgId)
            .OrderByDescending(a => a.AuditedAt)
            .Take(12)
            .ToListAsync(ct);

        var overcharged = allItems.Count(x => x.AuditStatus == "Overcharged");
        var totalVariance = allItems.Sum(x => x.VarianceVnd);

        var rows = allItems.Select(x => (IReadOnlyList<string>)new[]
        {
            x.AuditCode,
            x.PaymentTxnRef,
            x.ChannelCode,
            x.ExpectedFeeVnd.ToString("N0") + " đ",
            x.ActualChargedFeeVnd.ToString("N0") + " đ",
            x.VarianceVnd.ToString("N0") + " đ",
            x.AuditStatus
        }).ToList();

        return new CopilotToolResult(
            Summary: $"Đã hoàn tất kiểm toán phí ngân hàng (**+{created} dòng mới**). Hiện có **{overcharged} dòng Overcharged** với tổng chênh lệch **{totalVariance:N0} đ**.",
            EntityCode: runCode,
            Table: new CopilotTableData(
                Title: "Kết quả Kiểm toán Phí Ngân hàng & MDR",
                Columns: ["Mã Audit", "Mã GD", "Kênh", "Phí Chuẩn MDR", "Phí Thực Thu", "Chênh Lệch", "Trạng thái"],
                Rows: rows),
            ExportLinks:
            [
                new("Xuất Excel Kiểm toán Phí (.xlsx)", "xlsx", "/api/v1/fee-audit/export.xlsx"),
                new("In PDF Báo cáo Kiểm toán Phí", "pdf", "/api/v1/fee-audit/export.pdf")
            ]);
    }
}
