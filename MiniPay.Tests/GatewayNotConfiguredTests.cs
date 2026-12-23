using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using MiniPay.Services;
using Xunit;

// VinaMediaMeshAccessTests đổi ASPNETCORE_ENVIRONMENT của cả tiến trình: chạy song song thì app của test khác khởi động nhầm môi trường.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MiniPay.Tests;

/// <summary>Khóa thử của VNPay, MoMo nằm công khai trong mã nguồn: bản thật thiếu khóa riêng thì không ký, không nhận "đã thanh toán".</summary>
public class GatewayNotConfiguredTests
{
    private const string VnpTestKey = "RAOEXHYVSDDIIENYWSLDIIZTANRPADBB";
    private const string MomoTestKey = "K951B6PE1waDMi640xX08PD3vg6EkVlz";

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "MiniPay";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Cfg(string key, string? value) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();

    private static List<KeyValuePair<string, string>> SignedVnp(string key)
    {
        const string data = "vnp_Amount=10000000&vnp_ResponseCode=00&vnp_TxnRef=T1";
        var hash = Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(data)));
        return [.. data.Split('&').Select(x => x.Split('=')).Select(x => new KeyValuePair<string, string>(x[0], x[1])), new("vnp_SecureHash", hash)];
    }

    private static MomoIpn SignedMomo(string key)
    {
        var d = new MomoIpn { orderId = "T1", amount = 100000, partnerCode = "MOMO" };
        var raw = $"accessKey=F8BBA842ECF85&amount={d.amount}&extraData=&message=&orderId=T1&orderInfo=&orderType=&partnerCode=MOMO&payType=&requestId=&responseTime=0&resultCode=0&transId=0";
        d.signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(raw)));
        return d;
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData(VnpTestKey)]
    public void VnPay_BanThatThieuKhoa_TuChoiChuKyLamBangKhoaThu(string? secret)
    {
        var svc = new VnPayService(Cfg("VNP_HASHSECRET", secret), new Env("Production"));
        Assert.False(svc.Configured);
        Assert.False(svc.ValidateSignature(SignedVnp(VnpTestKey), out _));
        Assert.Throws<InvalidOperationException>(() => svc.BuildPaymentUrl("T1", 1000, "x", "", "http://x"));
    }

    [Fact]
    public void VnPay_CoKhoaRieng_ChiNhanChuKyDungKhoa()
    {
        var svc = new VnPayService(Cfg("VNP_HASHSECRET", "khoa-rieng"), new Env("Production"));
        Assert.True(svc.ValidateSignature(SignedVnp("khoa-rieng"), out _));
        Assert.False(svc.ValidateSignature(SignedVnp(VnpTestKey), out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData(MomoTestKey)]
    public async Task MoMo_BanThatThieuKhoa_TuChoi(string? secret)
    {
        var svc = new MomoService(null!, Cfg("MOMO_SECRETKEY", secret), new Env("Production"));
        Assert.False(svc.ValidateIpn(SignedMomo(MomoTestKey)));
        Assert.Equal(MomoService.NotConfigured, (await svc.CreateAsync("T1", "T1", 1000, "x", "", "")).Message);
    }

    [Fact]
    public void MoMo_CoKhoaRieng_ChiNhanChuKyDungKhoa()
    {
        var svc = new MomoService(null!, Cfg("MOMO_SECRETKEY", "khoa-rieng"), new Env("Production"));
        Assert.True(svc.ValidateIpn(SignedMomo("khoa-rieng")));
        Assert.False(svc.ValidateIpn(SignedMomo(MomoTestKey)));
    }
}
