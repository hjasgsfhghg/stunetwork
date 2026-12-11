using System.Net;

namespace StuNetwork.Core.Classification;

/// <summary>
/// 链路分类结果，四类对应设计文档里的四种网络链路。
/// 顺序不要改：会被序列化进数据库（任务④）。
/// </summary>
public enum LinkCategory
{
    /// <summary>本地回环 / 组播 / 链路本地：噪音，不参与计费。</summary>
    Noise = 0,

    /// <summary>校园网网卡-内网：不计费。</summary>
    CampusInternal = 1,

    /// <summary>校园网网卡-外网：计费。</summary>
    CampusExternal = 2,

    /// <summary>非校园网网卡-外网：另外计费。</summary>
    NonCampusExternal = 3
}

/// <summary>四类的展示名与计费标记，UI（任务⑤）直接用，别各自硬编码中文。</summary>
public static class LinkCategoryInfo
{
    public static string DisplayName(this LinkCategory category) => category switch
    {
        LinkCategory.Noise => "本地回环/组播",
        LinkCategory.CampusInternal => "校园网网卡-内网",
        LinkCategory.CampusExternal => "校园网网卡-外网",
        LinkCategory.NonCampusExternal => "非校园网网卡-外网",
        _ => category.ToString()
    };

    /// <summary>是否计入计费（内网与噪音不计）。</summary>
    public static bool IsBillable(this LinkCategory category)
        => category is LinkCategory.CampusExternal or LinkCategory.NonCampusExternal;
}
