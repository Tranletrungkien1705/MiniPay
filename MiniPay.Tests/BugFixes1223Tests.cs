using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;
using MiniPay.Services;
using Xunit;

namespace MiniPay.Tests;

public class BugFixes1223Tests : IDisposable
{
    private static readonly Guid OrgA = Guid.NewGuid();
    private static readonly Guid OrgB = Guid.NewGuid();
    private readonly SqliteConnection _conn = new("Data Source=:memory:");

    public BugFixes1223Tests()
    {
        _conn.Open();
        using var db = Db();
        db.Database.EnsureCreated();
    }

    private AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
    public void Dispose() => _conn.Dispose();

    private static BankAccount Escrow(Guid org, string no) => new()
    {
        OrgId = org, AccountCode = $"E-{no}", Purpose = "Escrow", BankCode = "MB", BankBin = "970422", AccountNumber = no, IsActive = true
    };

    [Fact]
    public async Task Qr_ChiDungTaiKhoanCuaChinhDonVi()
    {
        await using var db = Db();
        db.BankAccounts.Add(Escrow(OrgB, "999888777"));
        await db.SaveChangesAsync();
        Assert.Equal("", await VietQrService.BuildEscrowQrAsync(db, OrgA, 1000, "T1", "X")); // không mượn tài khoản đơn vị khác

        db.BankAccounts.Add(Escrow(OrgA, "111222333"));
        await db.SaveChangesAsync();
        var qr = await VietQrService.BuildEscrowQrAsync(db, OrgA, 1000, "T1", "X");
        Assert.Contains("111222333", qr);
        Assert.Contains("970422", qr); // mã ngân hàng đi cùng số tài khoản
        Assert.DoesNotContain("0011004123456", qr);

        // Mã dài hơn 25 ký tự bị cắt trong QR nên không được dùng.
        var code = VietQrService.NewTxnRef("SUB", DateTime.Now);
        Assert.Equal(25, code.Length);
        Assert.Contains(code, await VietQrService.BuildEscrowQrAsync(db, OrgA, 1000, code, "X"));
        await Assert.ThrowsAsync<ArgumentException>(() => VietQrService.BuildEscrowQrAsync(db, OrgA, 1000, code + "1", "X"));
    }

    [Fact]
    public async Task ThuTien_HaiNguoiCungLuc_ChiGhiSoMotLan()
    {
        await using (var seed = Db())
        {
            seed.Payments.Add(new PaymentIntent { OrgId = OrgA, TxnRef = "T2", OrderId = "O2", Amount = 100_000, Provider = "vietqr", Status = PayStatus.Pending });
            await seed.SaveChangesAsync();
        }
        await using var db1 = Db();
        await using var db2 = Db();
        var p1 = await db1.Payments.SingleAsync(x => x.TxnRef == "T2");
        var p2 = await db2.Payments.SingleAsync(x => x.TxnRef == "T2");
        await VietQrService.MarkPaidAsync(db1, p1);
        await db1.SaveChangesAsync();
        await Assert.ThrowsAnyAsync<DbUpdateException>(async () =>
        {
            await VietQrService.MarkPaidAsync(db2, p2);
            await db2.SaveChangesAsync();
        });
        await using var check = Db();
        Assert.Equal(1, await check.LedgerEntries.CountAsync(l => l.RefId == "T2" && l.Description.StartsWith("Thu hộ")));
        Assert.Equal(100_000, (await check.LedgerAccounts.SingleAsync(a => a.BucketType == LedgerBucket.EscrowAsset)).Balance);
    }
}
