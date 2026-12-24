using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;

namespace MiniPay.Services;

/// <summary>
/// Tạo chuỗi VietQR chuẩn EMVCo Merchant-Presented QR (NAPAS 247) kèm CRC16-CCITT (0x1021),
/// tính phí MDR/VAT theo FeeSchedule và ghi nhận bút toán Sổ cái Kép.
/// </summary>
public static class VietQrService
{
    /// <summary>Số ký tự tối đa của mã giao dịch trong nội dung VietQR.</summary>
    public const int MaxRefLength = 25;

    /// <summary>Mã giao dịch vừa đúng nội dung VietQR; kind gồm 3 chữ. Phần ngẫu nhiên đủ dài vì chạy lô lập nhiều khoản trong một giây.</summary>
    public static string NewTxnRef(string kind, DateTime now)
        => $"TXN-{kind}-{now:yyMMdd}-{Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(5))}";

    public static string BuildEmvCoPayload(string bankBin, string accountNumber, long amountVnd, string txnRef, string? merchantName = null)
    {
        if (string.IsNullOrWhiteSpace(bankBin) || string.IsNullOrWhiteSpace(accountNumber))
            throw new ArgumentException("Mã QR cần mã ngân hàng và số tài khoản nhận tiền.");
        var bin = bankBin.Trim();
        var acct = accountNumber.Trim();

        // Tag 38: Merchant Account Information (NAPAS GUID A000000727)
        var bankInfo = Tlv("00", bin) + Tlv("01", acct);
        var tag38 = Tlv("00", "A000000727") + Tlv("01", bankInfo) + Tlv("02", "QRIBFTTA");

        // Tag 62: Additional Data Field Template (Subtag 08: Purpose / TxnRef)
        var cleanRef = new string(txnRef.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        if (cleanRef.Length > MaxRefLength) cleanRef = cleanRef[..MaxRefLength];
        var tag62 = Tlv("08", cleanRef);

        var sb = new StringBuilder();
        sb.Append(Tlv("00", "01"));            // Payload Format Indicator
        sb.Append(Tlv("01", "12"));            // Point of Initiation Method: Dynamic QR
        sb.Append(Tlv("38", tag38));           // NAPAS 247
        sb.Append(Tlv("53", "704"));           // Currency: VND
        if (amountVnd > 0) sb.Append(Tlv("54", amountVnd.ToString()));
        sb.Append(Tlv("58", "VN"));            // Country Code
        if (!string.IsNullOrWhiteSpace(merchantName))
        {
            var mName = merchantName.Trim();
            if (mName.Length > 25) mName = mName[..25];
            sb.Append(Tlv("59", mName));
        }
        sb.Append(Tlv("62", tag62));
        sb.Append("6304");

        var crc = ComputeCrc16Ccitt(sb.ToString());
        sb.Append(crc);
        return sb.ToString();
    }

    private static string Tlv(string tag, string value)
    {
        var len = value.Length.ToString("D2");
        return $"{tag}{len}{value}";
    }

    public static string ComputeCrc16Ccitt(string input)
    {
        ushort crc = 0xFFFF;
        var bytes = Encoding.UTF8.GetBytes(input);
        foreach (var b in bytes)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
            {
                if ((crc & 0x8000) != 0)
                    crc = (ushort)((crc << 1) ^ 0x1021);
                else
                    crc <<= 1;
            }
        }
        return crc.ToString("X4");
    }

    public const string NoEscrowAccount = "Chưa khai báo tài khoản nhận tiền (Escrow). Hãy thêm tài khoản trong Danh mục trước khi tạo mã QR.";

    /// <summary>QR vào đúng tài khoản nhận tiền của đơn vị (hoặc của nền tảng). Trả chuỗi rỗng khi chưa khai báo; không dùng tài khoản mặc định.</summary>
    public static async Task<string> BuildEscrowQrAsync(AppDbContext db, Guid orgId, long amount, string txnRef, string merchantName, CancellationToken ct = default)
    {
        if (txnRef.Length > MaxRefLength) throw new ArgumentException($"Mã giao dịch dài hơn {MaxRefLength} ký tự sẽ bị cắt trong QR và không đối soát được.", nameof(txnRef));
        var a = await db.BankAccounts.AsNoTracking()
            .Where(x => x.Purpose == "Escrow" && x.IsActive && (x.OrgId == orgId || x.OrgId == null) && x.AccountNumber != "" && x.BankBin != "")
            .OrderByDescending(x => x.OrgId == orgId).ThenByDescending(x => x.IsDefault).ThenBy(x => x.Id)
            .FirstOrDefaultAsync(ct);
        return a is null ? "" : BuildEmvCoPayload(a.BankBin, a.AccountNumber, amount, txnRef, merchantName);
    }

    /// <summary>Ghi nhận đã thu tiền: đổi trạng thái và ghi sổ cái cùng lúc, dùng chung cho cổng, IPN và xác nhận tay.</summary>
    public static async Task MarkPaidAsync(AppDbContext db, PaymentIntent p)
    {
        p.Status = PayStatus.Paid;
        p.PaidAt = DateTime.Now;
        p.ReceivedAmount = p.Amount;
        if (p.PlatformFeeAmount == 0)
            (p.PlatformFeeAmount, p.VatOnFeeAmount, p.NetAmount) = await ComputeMdrAsync(db, p.OrgId, p.Provider, p.Amount);
        await PostLedgerAsync(db, p.OrgId, LedgerBucket.EscrowAsset, "Credit", p.Amount, "PaymentIntent", p.TxnRef, $"Thu hộ giao dịch {p.TxnRef}");
        await PostLedgerAsync(db, p.OrgId, LedgerBucket.PendingUnreconciled, "Credit", p.NetAmount, "PaymentIntent", p.TxnRef, $"Ghi nhận số dư chờ đối soát {p.TxnRef}");
        await PostLedgerAsync(db, p.OrgId, LedgerBucket.PlatformFeeRevenue, "Credit", p.PlatformFeeAmount + p.VatOnFeeAmount, "PaymentIntent", p.TxnRef, $"Phí MDR + VAT {p.TxnRef}");
    }

    public static string MapProviderToChannel(string? provider) => (provider ?? "").Trim().ToLowerInvariant() switch
    {
        "vietqr" or "bank_qr" => "VIETQR",
        "vnpay" => "VNPAY",
        "momo" => "MOMO",
        "bank_transfer" => "BANK_TRANSFER",
        "cod_settlement" => "COD",
        _ => "VIETQR"
    };

    public static async Task<(long mdrFee, long vat, long netAmount)> ComputeMdrAsync(
        AppDbContext db, Guid orgId, string? provider, long amount)
    {
        var channel = MapProviderToChannel(provider);
        var feeRule = await db.FeeSchedules
            .Where(f => f.IsActive && f.TxType == "PayIn" && (f.ChannelCode == channel || f.ChannelCode == "ALL"))
            .OrderByDescending(f => f.OrgId == orgId)
            .ThenBy(f => f.Id)
            .FirstOrDefaultAsync();

        decimal mdrPct = feeRule?.MdrPercent ?? (channel == "VIETQR" ? 0.55m : channel == "VNPAY" ? 1.15m : 1.50m);
        long fixedFee = feeRule?.FixedFeeVnd ?? 1_100;
        long minFee = feeRule?.MinFeeVnd ?? 1_100;
        long? maxFee = feeRule?.MaxFeeVnd;
        decimal vatPct = feeRule?.VatPercent ?? 10m;

        long rawFee = feeRule?.CalcMode switch
        {
            "PercentageOnly" => (long)Math.Round(amount * mdrPct / 100m, MidpointRounding.AwayFromZero),
            "FixedOnly" => fixedFee,
            _ => (long)Math.Round(amount * mdrPct / 100m, MidpointRounding.AwayFromZero) + fixedFee
        };
        if (rawFee < minFee) rawFee = minFee;
        if (maxFee.HasValue && rawFee > maxFee.Value) rawFee = maxFee.Value;

        var vat = (long)Math.Round(rawFee * vatPct / 100m, MidpointRounding.AwayFromZero);
        var net = Math.Max(0, amount - rawFee - vat);
        return (rawFee, vat, net);
    }

    public static async Task PostLedgerAsync(
        AppDbContext db, Guid? orgId, LedgerBucket bucket, string direction, long amount,
        string refType, string refId, string description, string actor = "system")
    {
        if (amount <= 0) return;
        var acctNo = orgId.HasValue
            ? $"LDG-{orgId.Value.ToString("N")[..6].ToUpperInvariant()}-{bucket}"
            : $"LDG-PLAT-{bucket}";

        var acct = await db.LedgerAccounts.FirstOrDefaultAsync(a => a.AccountNo == acctNo);
        if (acct is null)
        {
            acct = new LedgerAccount
            {
                OrgId = orgId,
                AccountNo = acctNo,
                BucketType = bucket,
                Balance = 0,
                UpdatedAt = DateTime.Now
            };
            db.LedgerAccounts.Add(acct);
            await db.SaveChangesAsync();
        }

        var before = acct.Balance;
        var after = direction == "Credit" ? before + amount : before - amount;
        acct.Balance = after;
        acct.UpdatedAt = DateTime.Now;

        db.LedgerEntries.Add(new LedgerEntry
        {
            JournalBatchId = $"JRN-{DateTime.Now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}",
            OrgId = orgId,
            LedgerAccountId = acct.Id,
            Direction = direction,
            Amount = amount,
            BalanceBefore = before,
            BalanceAfter = after,
            RefType = refType,
            RefId = refId,
            Description = description,
            CreatedBy = actor,
            CreatedAt = DateTime.Now
        });
    }
}
