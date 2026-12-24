using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;
using MiniPay.Services;
using Xunit;

namespace MiniPay.Tests;

public class PayAndReconcileTests
{
    private static async Task<(AppDbContext db, ReconcileService svc, SqliteConnection conn)> NewCtx()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var opt = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        var db = new AppDbContext(opt);
        await Seeder.SeedAsync(db);
        return (db, new ReconcileService(db), conn);
    }

    /// <summary>Mã cũ 26 ký tự, nội dung VietQR chỉ mang 25 ký tự đầu.</summary>
    [Theory]
    [InlineData("TXN-SUB-20261201080000-12", 2_000_000, false, true)]
    [InlineData("TXN-SUB-20261201080000-12", 1_000_000, false, false)] // sai số tiền
    [InlineData("TXN-SUB-20261201080000-12", 2_000_000, true, false)] // hai mã chỉ khác số cuối
    [InlineData("TXN-SUB-20261201080000-129", 2_000_000, false, false)] // mã đủ của khoản khác
    public async Task Cut_reference_is_matched_only_when_one_payment_and_the_amount_agree(string memo, long amount, bool twin, bool matched)
    {
        var (db, svc, conn) = await NewCtx();
        using var _conn = conn;
        var org = TenantContext.DefaultOrgId;
        PaymentIntent Old(string last) => new() { OrgId = org, TxnRef = "TXN-SUB-20261201080000-12" + last, OrderId = "RINV-CU-" + last, Amount = 2_000_000, Provider = "vietqr", Status = PayStatus.Pending };
        db.Payments.Add(Old("3"));
        if (twin) db.Payments.Add(Old("4"));
        await db.SaveChangesAsync();

        // Một dòng có mã ở nội dung chuyển khoản, một dòng ngân hàng tách sẵn mã ra cột riêng.
        foreach (var (no, code, text) in new[] { ("B1", (string?)null, "CK " + memo), ("B2", memo, "") })
        {
            var batch = await svc.ExecuteReconcileAsync(org, "REC-CUT-" + no, "VCB", "001100", DateTime.Today, [new(no, code, amount, text, DateTime.Now, "1", "2")]);
            var row = Assert.Single(batch.Details);
            var paid = matched && no == "B1"; // trả lần hai cho khoản đã đối soát thì chờ người xem
            Assert.Equal(paid ? MatchStatus.Matched : MatchStatus.NotFound, row.MatchStatus);
            Assert.Equal(matched ? 1 : 0, await db.Payments.CountAsync(p => p.TxnRef.StartsWith("TXN-SUB-20261201080000") && p.Status == PayStatus.Paid));
        }
    }

    [Fact]
    public async Task ExecuteReconcile_AutoConfirmsPendingPayment_WhenMatched()
    {
        var (db, svc, conn) = await NewCtx();
        using (conn)
        {
            var org = TenantContext.DefaultOrgId;
            db.Payments.Add(new PaymentIntent
            {
                OrgId = org, TxnRef = "TXN-AUTO-1", OrderId = "ORD-AUTO-1",
                Amount = 2_000_000, Provider = "bank_qr", Status = PayStatus.Pending
            });
            await db.SaveChangesAsync();

            var batch = await svc.ExecuteReconcileAsync(org, "REC-TEST-1", "VCB", "001100", DateTime.Today,
                new List<BankStatementInputDto> { new("BNK-1", "TXN-AUTO-1", 2_000_000, "TT DON ORD-AUTO-1", DateTime.Now, "123", "001100") });

            Assert.Equal(ReconcileStatus.Completed, batch.Status);
            Assert.Equal(1, batch.MatchedCount);
            var pay = await db.Payments.FirstAsync(p => p.TxnRef == "TXN-AUTO-1");
            Assert.Equal(PayStatus.Paid, pay.Status);
        }
    }

    [Fact]
    public async Task ResolveDiscrepancy_MarksBatchCompleted_WhenAllResolved()
    {
        var (db, svc, conn) = await NewCtx();
        using (conn)
        {
            var org = TenantContext.DefaultOrgId;
            var batch = await db.ReconcileBatches.Include(b => b.Details).FirstAsync(b => b.OrgId == org);
            Assert.Equal(ReconcileStatus.Discrepant, batch.Status);

            foreach (var d in batch.Details.Where(x => x.MatchStatus != MatchStatus.Matched).ToList())
            {
                var (ok, _, _) = await svc.ResolveDiscrepancyAsync(batch.Id, d.Id, org, "Xác nhận kế toán", null, "ketoan@minipay.vn");
                Assert.True(ok);
            }

            var updated = await db.ReconcileBatches.FirstAsync(b => b.Id == batch.Id);
            Assert.Equal(ReconcileStatus.Completed, updated.Status);
            Assert.Equal(0, updated.MismatchedCount);
            Assert.Equal(0, updated.UnmatchedCount);
        }
    }

    [Fact]
    public async Task Seeder_IsIdempotent_AndSeeds18PaymentsAndMultiBankBatches()
    {
        var (db, _, conn) = await NewCtx();
        using (conn)
        {
            await Seeder.SeedAsync(db); // gọi lần 2 kiểm tra idempotent
            Assert.True(await db.Payments.CountAsync() >= 18);
            Assert.True(await db.ReconcileBatches.CountAsync() >= 4);
            Assert.True(await db.ReconcileDetails.CountAsync() >= 18);
        }
    }
}
