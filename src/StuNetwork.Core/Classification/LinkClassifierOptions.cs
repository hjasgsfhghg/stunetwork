namespace StuNetwork.Core.Classification;

/// <summary>
/// 分类口径的开关。默认值就是设计文档 11.15 的读法，改之前先和组长确认（见 _docx/接口/Classify.md 的“待拍板”）。
/// </summary>
public sealed class LinkClassifierOptions
{
    /// <summary>
    /// 对端命中“校园网 CIDR 表”时，是否算内网（不计费）。
    /// 默认 true：CIDR 表记录的是学校自己的地址段，命中即“校内”。
    /// 若组长要求按“命中即走外网出口、要计费”，改成 false。
    /// </summary>
    public bool TreatCampusCidrAsInternal { get; init; } = true;

    /// <summary>
    /// 本机地址既不在网卡映射里、也不在任何 CIDR 表里时的兜底：
    /// true = 当成校园网网卡，false = 当成非校园网网卡（默认，保守计费）。
    /// </summary>
    public bool UnknownNicIsCampus { get; init; }

    public static LinkClassifierOptions Default { get; } = new();
}
