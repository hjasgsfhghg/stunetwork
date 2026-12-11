using System.Net;
using StuNetwork.Core.Capture;
using StuNetwork.Core.Classification;

namespace StuNetwork.Core.Tests;

/// <summary>
/// LinkClassifier：四类链路判定。
/// 用例直接取自 _docx/ETW.md 的真实抓包样本，保证“校园网内网不计费”这条规则真的成立。
/// </summary>
public class LinkClassifierTests
{
    private static CidrTable CampusPublicCidr() => CidrTable.ParseLines(["1.0.1.0/24", "2001:db8::/32"]);

    private static CidrTable CampusInternalCidr() => CidrTable.ParseLines(["10.141.0.0/16"]);

    private static LinkClassifier Create(
        LocalEndpointMap? endpoints = null,
        bool treatCampusCidrAsInternal = true,
        bool unknownNicIsCampus = false,
        bool withInternalCidr = true)
        => new(
            CampusPublicCidr(),
            withInternalCidr ? CampusInternalCidr() : null,
            endpoints,
            new LinkClassifierOptions
            {
                TreatCampusCidrAsInternal = treatCampusCidrAsInternal,
                UnknownNicIsCampus = unknownNicIsCampus
            });

    [Fact]
    public void 校园网网卡访问校内私网地址算内网_不计费()
    {
        // ETW.md 里的真实样本：本机 10.141.46.5 → 对端 10.141.46.17（校园网内网）
        var endpoints = new LocalEndpointMap().Add(IPAddress.Parse("10.141.46.5"), isCampusNic: true, "校园网");
        var classifier = Create(endpoints);

        var category = classifier.Classify(IPAddress.Parse("10.141.46.5"), IPAddress.Parse("10.141.46.17"));

        Assert.Equal(LinkCategory.CampusInternal, category);
        Assert.False(category.IsBillable());
    }

    [Fact]
    public void 回环与组播是噪音()
    {
        var classifier = Create();

        Assert.Equal(LinkCategory.Noise, classifier.Classify(IPAddress.Parse("127.0.0.1"), IPAddress.Parse("127.0.0.1")));
        Assert.Equal(LinkCategory.Noise, classifier.Classify(IPAddress.Parse("10.141.46.5"), IPAddress.Parse("239.255.255.250")));
        Assert.Equal(LinkCategory.Noise, classifier.Classify(IPAddress.Parse("::1"), IPAddress.Parse("::1")));
    }

    [Fact]
    public void 目标是本机另一个地址也算噪音()
    {
        var endpoints = new LocalEndpointMap()
            .Add(IPAddress.Parse("10.141.46.5"), isCampusNic: true)
            .Add(IPAddress.Parse("192.168.1.10"), isCampusNic: false);
        var classifier = Create(endpoints);

        Assert.Equal(LinkCategory.Noise, classifier.Classify(IPAddress.Parse("10.141.46.5"), IPAddress.Parse("192.168.1.10")));
    }

    [Fact]
    public void 校园网网卡访问公网算计费外网()
    {
        var endpoints = new LocalEndpointMap().Add(IPAddress.Parse("10.141.46.5"), isCampusNic: true);
        var classifier = Create(endpoints);

        // 抓包样本里的 103.4.13.33，不在校园网表里
        var category = classifier.Classify(IPAddress.Parse("10.141.46.5"), IPAddress.Parse("103.4.13.33"));

        Assert.Equal(LinkCategory.CampusExternal, category);
        Assert.True(category.IsBillable());
    }

    [Fact]
    public void 命中校园网CIDR默认算内网()
    {
        var endpoints = new LocalEndpointMap().Add(IPAddress.Parse("10.141.46.5"), isCampusNic: true);
        var classifier = Create(endpoints);

        Assert.Equal(LinkCategory.CampusInternal, classifier.Classify(IPAddress.Parse("10.141.46.5"), IPAddress.Parse("1.0.1.5")));
    }

    [Fact]
    public void 口径翻转后命中校园网CIDR算外网()
    {
        var endpoints = new LocalEndpointMap().Add(IPAddress.Parse("10.141.46.5"), isCampusNic: true);
        var classifier = Create(endpoints, treatCampusCidrAsInternal: false);

        Assert.Equal(LinkCategory.CampusExternal, classifier.Classify(IPAddress.Parse("10.141.46.5"), IPAddress.Parse("1.0.1.5")));
    }

    [Fact]
    public void 非校园网网卡一律按另外计费()
    {
        var endpoints = new LocalEndpointMap()
            .Add(IPAddress.Parse("192.168.1.10"), isCampusNic: false)
            .Add(IPAddress.Parse("172.20.10.2"), isCampusNic: false);
        var classifier = Create(endpoints);

        Assert.Equal(LinkCategory.NonCampusExternal, classifier.Classify(IPAddress.Parse("192.168.1.10"), IPAddress.Parse("8.8.8.8")));
        Assert.Equal(LinkCategory.NonCampusExternal, classifier.Classify(IPAddress.Parse("172.20.10.2"), IPAddress.Parse("103.4.13.33")));
        // 就算目标是校园网地址，只要走的是非校园网网卡，也归“非校园网-外网”
        Assert.Equal(LinkCategory.NonCampusExternal, classifier.Classify(IPAddress.Parse("192.168.1.10"), IPAddress.Parse("1.0.1.5")));
    }

    [Fact]
    public void 没有网卡映射时用本机地址自己推断网卡()
    {
        var classifier = Create();

        // 10.141.46.5 命中“校园网内网段”，推断为校园网网卡
        Assert.Equal(LinkCategory.CampusExternal, classifier.Classify(IPAddress.Parse("10.141.46.5"), IPAddress.Parse("8.8.8.8")));
        Assert.Equal(LinkCategory.CampusInternal, classifier.Classify(IPAddress.Parse("10.141.46.5"), IPAddress.Parse("10.141.1.1")));
    }

    [Fact]
    public void 完全未知的本机地址默认按非校园网处理()
    {
        var classifier = Create(withInternalCidr: false);

        Assert.Equal(LinkCategory.NonCampusExternal,
            classifier.Classify(IPAddress.Parse("198.51.100.7"), IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public void 打开未知网卡兜底后按校园网处理()
    {
        var classifier = Create(withInternalCidr: false, unknownNicIsCampus: true);

        Assert.Equal(LinkCategory.CampusExternal,
            classifier.Classify(IPAddress.Parse("198.51.100.7"), IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public void IPv6也能分类()
    {
        var endpoints = new LocalEndpointMap().Add(IPAddress.Parse("2001:db8:1::5"), isCampusNic: true);
        var classifier = Create(endpoints);

        // 命中 IPv6 校园网段 → 内网
        Assert.Equal(LinkCategory.CampusInternal,
            classifier.Classify(IPAddress.Parse("2001:db8:1::5"), IPAddress.Parse("2001:db8:abcd::1")));

        // 公网 IPv6 → 计费外网
        Assert.Equal(LinkCategory.CampusExternal,
            classifier.Classify(IPAddress.Parse("2001:db8:1::5"), IPAddress.Parse("2001:4860:4860::8888")));
    }

    [Fact]
    public void 从LogEntry分类时按方向取对端()
    {
        var endpoints = new LocalEndpointMap().Add(IPAddress.Parse("10.141.46.5"), isCampusNic: true);
        var classifier = Create(endpoints);

        // Recv：saddr 是对端，本机在 daddr
        var receive = new LogEntry(
            DateTimeOffset.UtcNow, "TcpIp/Recv", 145888, "msedgewebview2", "TCP", "Recv",
            SourceAddress: "103.4.13.33", SourcePort: 443,
            DestinationAddress: "10.141.46.5", DestinationPort: 6265,
            Bytes: 475);

        Assert.True(classifier.TryClassify(receive, out var receiveCategory));
        Assert.Equal(LinkCategory.CampusExternal, receiveCategory);

        // Send：saddr 是本机，daddr 是对端
        var send = new LogEntry(
            DateTimeOffset.UtcNow, "TcpIp/Send", 150804, "chrome", "TCP", "Send",
            SourceAddress: "10.141.46.5", SourcePort: 6265,
            DestinationAddress: "10.141.46.17", DestinationPort: 8080,
            Bytes: 179);

        Assert.True(classifier.TryClassify(send, out var sendCategory));
        Assert.Equal(LinkCategory.CampusInternal, sendCategory);
    }

    [Fact]
    public void 地址解析失败时TryClassify返回false()
    {
        var classifier = Create();
        var broken = new LogEntry(
            DateTimeOffset.UtcNow, "TcpIp/Recv", 1, "x", "TCP", "Recv",
            "不是IP", 1, "10.0.0.1", 2, 3);

        Assert.False(classifier.TryClassify(broken, out _));
    }

    [Theory]
    [InlineData(LinkCategory.Noise, false)]
    [InlineData(LinkCategory.CampusInternal, false)]
    [InlineData(LinkCategory.CampusExternal, true)]
    [InlineData(LinkCategory.NonCampusExternal, true)]
    public void 计费标记与展示名(LinkCategory category, bool billable)
    {
        Assert.Equal(billable, category.IsBillable());
        Assert.False(string.IsNullOrWhiteSpace(category.DisplayName()));
    }

    [Fact]
    public void 构造时传空表会抛异常()
    {
        Assert.Throws<ArgumentNullException>(() => new LinkClassifier(null!));
    }
}
