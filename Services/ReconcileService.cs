using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;

namespace MiniPay.Services;

public sealed class ReconcileService(AppDbContext db)
{
    private static readonly Regex TxnExtractRegex = new(@"(?:TXN|ORD)-[A-Z0-9-]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<ReconcileBatch> ExecuteReconcileAsync(
        Guid orgId,
        string batchCode,
        string bankCode,
        string? accountNo,
        DateTime statementDate,
        List<BankStatementInputDto> statementItems,
        string? note = null,
        string sourceType = "JSON",
        string? fileName = null)
    {
        var batch = new ReconcileBatch
        {
            OrgId = orgId,
            BatchCode = batchCode,
            BankCode = bankCode,
            AccountNo = accountNo,
            StatementDate = statementDate,
            Note = note,
            SourceType = sourceType,
            FileName = fileName,
            TotalRecords = statementItems.Count,
            TotalAmount = statementItems.Sum(x => x.Amount),
            CreatedAt = DateTime.Now
        };

        db.ReconcileBatches.Add(batch);
        await db.SaveChangesAsync();

        var systemPayments = await db.Payments
            .Where(p => p.OrgId == orgId)
            .ToListAsync();

        var refLookup = systemPayments
            .GroupBy(p => p.TxnRef, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var orderLookup = systemPayments
            .GroupBy(p => p.OrderId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        int matchedCount = 0, mismatchedCount = 0, unmatchedCount = 0;
        long matchedAmount = 0;
        var details = new List<ReconcileDetail>();

        foreach (var item in statementItems)
        {
            var extractedRef = item.TxnRef;
            if (string.IsNullOrWhiteSpace(extractedRef) && !string.IsNullOrWhiteSpace(item.Remark))
            {
                var m = TxnExtractRegex.Match(item.Remark);
                if (m.Success) extractedRef = m.Value.ToUpperInvariant();
            }

            var detail = new ReconcileDetail
            {
                BatchId = batch.Id,
                OrgId = orgId,
                BankTxnNo = item.BankTxnNo,
                TxnRef = extractedRef,
                TxnTime = item.TxnTime ?? DateTime.Now,
                Amount = item.Amount,
                SenderAccount = item.SenderAccount,
                ReceiverAccount = item.ReceiverAccount ?? accountNo,
                Remark = item.Remark ?? "",
                Direction = string.IsNullOrWhiteSpace(item.Direction) ? "Credit" : item.Direction!
            };

            PaymentIntent? matchedPayment = FindMatchingPayment(detail, systemPayments, refLookup, orderLookup);

            if (matchedPayment != null)
            {
                detail.PaymentIntentId = matchedPayment.Id;
                detail.SystemAmount = matchedPayment.Amount;
                if (string.IsNullOrWhiteSpace(detail.TxnRef))
                    detail.TxnRef = matchedPayment.TxnRef;

                if (matchedPayment.IsReconciled && matchedPayment.ReconciledBatchId != batch.Id)
                {
                    detail.MatchStatus = MatchStatus.AmountMismatch;
                    detail.DiscrepancyReason = $"Giao dịch {matchedPayment.TxnRef} đã được đối soát 1-1 ở lô #{matchedPayment.ReconciledBatchId} (trùng sao kê).";
                    mismatchedCount++;
                }
                else if (detail.Amount == matchedPayment.Amount)
                {
                    detail.MatchStatus = MatchStatus.Matched;
                    detail.DiscrepancyReason = "Khớp chuẩn mã giao dịch và số tiền.";
                    detail.MatchedAt = DateTime.Now;
                    matchedCount++;
                    matchedAmount += detail.Amount;

                    await MarkPaymentMatchedAsync(matchedPayment, batch, detail);
                }
                else
                {
                    detail.MatchStatus = MatchStatus.AmountMismatch;
                    var diff = detail.Amount - matchedPayment.Amount;
                    detail.DiscrepancyReason = $"Lệch số tiền: Sao kê {detail.Amount:N0} đ, Hệ thống {matchedPayment.Amount:N0} đ (chênh lệch: {(diff > 0 ? "+" : "")}{diff:N0} đ).";
                    mismatchedCount++;
                }
            }
            else
            {
                detail.MatchStatus = MatchStatus.NotFound;
                detail.DiscrepancyReason = "Không tìm thấy giao dịch tương ứng trong hệ thống.";
                unmatchedCount++;
            }

            details.Add(detail);
        }

        db.ReconcileDetails.AddRange(details);
        batch.MatchedCount = matchedCount;
        batch.MismatchedCount = mismatchedCount;
        batch.UnmatchedCount = unmatchedCount;
        batch.MatchedAmount = matchedAmount;
        batch.Status = (mismatchedCount > 0 || unmatchedCount > 0) ? ReconcileStatus.Discrepant : ReconcileStatus.Completed;
        batch.CompletedAt = DateTime.Now;

        await db.SaveChangesAsync();
        batch.Details = details;
        return batch;
    }

    public async Task<ReconcileBatch?> ReRunBatchAsync(long batchId, Guid orgId)
    {
        var batch = await db.ReconcileBatches
            .Include(b => b.Details)
            .FirstOrDefaultAsync(b => b.Id == batchId && b.OrgId == orgId);

        if (batch == null) return null;

        var systemPayments = await db.Payments.Where(p => p.OrgId == orgId).ToListAsync();
        var refLookup = systemPayments.GroupBy(p => p.TxnRef, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var orderLookup = systemPayments.GroupBy(p => p.OrderId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        int matchedCount = 0, mismatchedCount = 0, unmatchedCount = 0;
        long matchedAmount = 0;

        foreach (var detail in batch.Details)
        {
            if (detail.MatchStatus == MatchStatus.Matched)
            {
                matchedCount++;
                matchedAmount += detail.Amount;
                continue;
            }

            var matchedPayment = FindMatchingPayment(detail, systemPayments, refLookup, orderLookup);
            if (matchedPayment != null)
            {
                detail.PaymentIntentId = matchedPayment.Id;
                detail.SystemAmount = matchedPayment.Amount;
                if (string.IsNullOrWhiteSpace(detail.TxnRef))
                    detail.TxnRef = matchedPayment.TxnRef;

                if (detail.Amount == matchedPayment.Amount)
                {
                    detail.MatchStatus = MatchStatus.Matched;
                    detail.DiscrepancyReason = "Khớp chuẩn mã giao dịch và số tiền.";
                    detail.MatchedAt = DateTime.Now;
                    matchedCount++;
                    matchedAmount += detail.Amount;
                    await MarkPaymentMatchedAsync(matchedPayment, batch, detail);
                }
                else
                {
                    detail.MatchStatus = MatchStatus.AmountMismatch;
                    var diff = detail.Amount - matchedPayment.Amount;
                    detail.DiscrepancyReason = $"Lệch số tiền: Sao kê {detail.Amount:N0} đ, Hệ thống {matchedPayment.Amount:N0} đ (chênh lệch: {(diff > 0 ? "+" : "")}{diff:N0} đ).";
                    mismatchedCount++;
                }
            }
            else
            {
                detail.MatchStatus = MatchStatus.NotFound;
                detail.DiscrepancyReason = "Không tìm thấy giao dịch tương ứng trong hệ thống.";
                unmatchedCount++;
            }
        }

        batch.MatchedCount = matchedCount;
        batch.MismatchedCount = mismatchedCount;
        batch.UnmatchedCount = unmatchedCount;
        batch.MatchedAmount = matchedAmount;
        batch.Status = (mismatchedCount > 0 || unmatchedCount > 0) ? ReconcileStatus.Discrepant : ReconcileStatus.Completed;
        batch.CompletedAt = DateTime.Now;

        await db.SaveChangesAsync();
        return batch;
    }

    public async Task<(bool ok, string msg, ReconcileBatch? batch)> ResolveDiscrepancyAsync(
        long batchId, long detailId, Guid orgId, string? note, string? resolutionAction, string resolvedBy)
    {
        using var tx = await db.Database.BeginTransactionAsync();
        var batch = await db.ReconcileBatches
            .Include(b => b.Details)
            .FirstOrDefaultAsync(b => b.Id == batchId && b.OrgId == orgId);
        if (batch == null) return (false, $"Không tìm thấy đợt đối soát #{batchId}.", null);

        var detail = batch.Details.FirstOrDefault(d => d.Id == detailId);
        if (detail == null) return (false, $"Không tìm thấy dòng sao kê #{detailId}.", null);
        if (detail.MatchStatus == MatchStatus.Matched) return (false, "Dòng sao kê này đã khớp.", batch);

        detail.MatchStatus = MatchStatus.Matched;
        detail.MatchedAt = DateTime.Now;
        detail.ResolutionAction = string.IsNullOrWhiteSpace(resolutionAction) ? "FeeAdjustment" : resolutionAction.Trim();
        detail.ResolvedBy = resolvedBy;
        detail.ResolvedAt = DateTime.Now;
        detail.DiscrepancyReason = string.IsNullOrWhiteSpace(note)
            ? $"Đã xác nhận xử lý ({detail.ResolutionAction})."
            : $"[{detail.ResolutionAction}] {note.Trim()}";

        if (detail.PaymentIntentId.HasValue)
        {
            var pay = await db.Payments.FirstOrDefaultAsync(p => p.Id == detail.PaymentIntentId.Value && p.OrgId == orgId);
            if (pay != null)
            {
                await MarkPaymentMatchedAsync(pay, batch, detail);
            }
        }

        batch.MatchedCount = batch.Details.Count(d => d.MatchStatus == MatchStatus.Matched);
        batch.MismatchedCount = batch.Details.Count(d => d.MatchStatus == MatchStatus.AmountMismatch);
        batch.UnmatchedCount = batch.Details.Count(d => d.MatchStatus == MatchStatus.NotFound);
        batch.MatchedAmount = batch.Details.Where(d => d.MatchStatus == MatchStatus.Matched).Sum(d => d.Amount);
        batch.Status = (batch.MismatchedCount > 0 || batch.UnmatchedCount > 0) ? ReconcileStatus.Discrepant : ReconcileStatus.Completed;
        batch.CompletedAt = DateTime.Now;

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return (true, "Đã xử lý sai lệch và cập nhật kết quả lô đối soát.", batch);
    }

    public static List<BankStatementInputDto> ParseStatementStream(Stream stream, string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext == ".xlsx" || ext == ".xlsm")
        {
            using var wb = new XLWorkbook(stream);
            var ws = wb.Worksheets.First();
            var rows = ws.RowsUsed().ToList();
            var list = new List<BankStatementInputDto>();
            for (var i = 1; i < rows.Count; i++)
            {
                var r = rows[i];
                var bankTxnNo = r.Cell(1).GetString().Trim();
                if (string.IsNullOrWhiteSpace(bankTxnNo)) continue;
                var txnRef = r.Cell(2).GetString().Trim();
                long.TryParse(new string(r.Cell(3).GetString().Where(c => char.IsDigit(c) || c == '-').ToArray()), out var amt);
                if (amt == 0 && r.Cell(3).TryGetValue<double>(out var damt)) amt = (long)damt;
                var remark = r.Cell(4).GetString().Trim();
                var sender = r.Cell(5).GetString().Trim();
                list.Add(new BankStatementInputDto(bankTxnNo, string.IsNullOrWhiteSpace(txnRef) ? null : txnRef, amt, remark, DateTime.Now, sender, null));
            }
            return list;
        }
        else
        {
            using var sr = new StreamReader(stream);
            var lines = sr.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            var list = new List<BankStatementInputDto>();
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (i == 0 && (line.Contains("BankTxn", StringComparison.OrdinalIgnoreCase) || line.Contains("Amount", StringComparison.OrdinalIgnoreCase)))
                    continue;
                var cols = line.Split(',');
                if (cols.Length < 3) continue;
                var bankTxnNo = cols[0].Trim().Trim('"');
                var txnRef = cols[1].Trim().Trim('"');
                long.TryParse(new string(cols[2].Where(c => char.IsDigit(c) || c == '-').ToArray()), out var amt);
                var remark = cols.Length > 3 ? cols[3].Trim().Trim('"') : "";
                var sender = cols.Length > 4 ? cols[4].Trim().Trim('"') : null;
                list.Add(new BankStatementInputDto(bankTxnNo, string.IsNullOrWhiteSpace(txnRef) ? null : txnRef, amt, remark, DateTime.Now, sender, null));
            }
            return list;
        }
    }

    private static PaymentIntent? FindMatchingPayment(
        ReconcileDetail detail,
        List<PaymentIntent> systemPayments,
        Dictionary<string, PaymentIntent> refLookup,
        Dictionary<string, PaymentIntent> orderLookup)
    {
        if (!string.IsNullOrWhiteSpace(detail.TxnRef) && refLookup.TryGetValue(detail.TxnRef.Trim(), out var pByRef))
            return pByRef;
        if (!string.IsNullOrWhiteSpace(detail.TxnRef) && orderLookup.TryGetValue(detail.TxnRef.Trim(), out var pByOrd))
            return pByOrd;
        if (!string.IsNullOrWhiteSpace(detail.Remark))
        {
            var byRemark = systemPayments.FirstOrDefault(p =>
                detail.Remark.Contains(p.TxnRef, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(p.OrderId) && detail.Remark.Contains(p.OrderId, StringComparison.OrdinalIgnoreCase)));
            if (byRemark != null) return byRemark;
        }

        // Mã cũ dài hơn 25 ký tự bị cắt đuôi trong nội dung VietQR: chỉ tự khớp khi đúng một khoản trùng phần đầu và đúng số tiền,
        // còn lại để "không tìm thấy" cho người đối soát.
        var cut = systemPayments.Where(p => p.TxnRef.Length > VietQrService.MaxRefLength && (HasCutRef(detail.TxnRef, p.TxnRef) || HasCutRef(detail.Remark, p.TxnRef))).Take(2).ToList();
        return cut.Count == 1 && cut[0].Amount == detail.Amount && !cut[0].IsReconciled ? cut[0] : null;
    }

    private static bool HasCutRef(string? text, string txnRef)
    {
        var at = text?.IndexOf(txnRef[..VietQrService.MaxRefLength], StringComparison.OrdinalIgnoreCase) ?? -1;
        // Sau phần đầu còn chữ hoặc số nghĩa là mã khác, không phải mã bị cắt.
        return at >= 0 && (at + VietQrService.MaxRefLength == text!.Length || !char.IsLetterOrDigit(text[at + VietQrService.MaxRefLength]));
    }

    private async Task MarkPaymentMatchedAsync(PaymentIntent pay, ReconcileBatch batch, ReconcileDetail detail)
    {
        pay.IsReconciled = true;
        pay.ReconciledBatchId = batch.Id;
        if (pay.Status is PayStatus.Pending or PayStatus.Initiated or PayStatus.Authorized)
        {
            pay.Status = PayStatus.Paid;
            pay.PaidAt = detail.TxnTime;
            pay.ReceivedAmount = detail.Amount;
            pay.ResponseCode = "00";
            pay.BankCode = batch.BankCode;
            pay.VnpTransactionNo = detail.BankTxnNo;
            if (pay.PlatformFeeAmount == 0)
            {
                var (mdr, vat, net) = await VietQrService.ComputeMdrAsync(db, pay.OrgId, pay.Provider, pay.Amount);
                pay.PlatformFeeAmount = mdr;
                pay.VatOnFeeAmount = vat;
                pay.NetAmount = net;
            }
        }
    }
}

public sealed record BankStatementInputDto(
    string BankTxnNo,
    string? TxnRef,
    long Amount,
    string? Remark,
    DateTime? TxnTime,
    string? SenderAccount,
    string? ReceiverAccount,
    string? Direction = "Credit");
