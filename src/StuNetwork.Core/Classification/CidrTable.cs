using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace StuNetwork.Core.Classification;

/// <summary>
/// 校园网 CIDR 表 + 最长前缀匹配。
/// 实现：二进制 Trie，查询 O(32/128) 且零分配；表构建完成后只读，可多线程并发查询。
/// 用法与性能见 _docx/接口/Classify.md。
/// </summary>
public sealed class CidrTable
{
    private static readonly string[] CommentTokens = ["#", "//", ";"];
    private static readonly char[] TokenSeparators = [' ', '\t', ','];

    private struct Node
    {
        public int Zero;    // 0 分支，-1 = 没有
        public int One;     // 1 分支，-1 = 没有
        public int Range;   // 命中到第几个 CIDR，-1 = 该节点不是前缀的终点
    }

    private readonly List<CidrRange> _ranges = [];
    private readonly List<Node> _nodes = [];
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly int _rootV4;
    private readonly int _rootV6;

    public CidrTable()
    {
        _rootV4 = NewNode();
        _rootV6 = NewNode();
    }

    /// <summary>表里有几个网段（重复行会被忽略）。</summary>
    public int Count => _ranges.Count;

    public bool IsEmpty => _ranges.Count == 0;

    /// <summary>表内的所有网段，给 UI/日志展示用；不要改它。</summary>
    public IReadOnlyList<CidrRange> Ranges => _ranges;

    // ================= 构建 =================

    /// <summary>加一个网段。重复加同一个网段会被忽略（幂等）。</summary>
    public void Add(CidrRange range)
    {
        if (!_keys.Add(range.ToString())) return;

        var rangeIndex = _ranges.Count;
        _ranges.Add(range);

        var current = range.Family == AddressFamily.InterNetwork ? _rootV4 : _rootV6;
        var bytes = range.Network.GetAddressBytes();

        for (var i = 0; i < range.PrefixLength; i++)
        {
            var bit = (bytes[i >> 3] >> (7 - (i & 7))) & 1;
            var next = GetChild(current, bit);

            if (next < 0)
            {
                // NewNode 可能让 _nodes 扩容，所以先取新索引再回写父节点，别持有旧的 Span
                next = NewNode();
                SetChild(current, bit, next);
            }

            current = next;
        }

        SetRange(current, rangeIndex);
    }

    /// <summary>清空表，可以重新加载。</summary>
    public void Clear()
    {
        _ranges.Clear();
        _keys.Clear();
        _nodes.Clear();
        _nodes.Add(new Node { Zero = -1, One = -1, Range = -1 });  // 0 = rootV4
        _nodes.Add(new Node { Zero = -1, One = -1, Range = -1 });  // 1 = rootV6
    }

    // ================= 查询 =================

    /// <summary>最长前缀匹配：命中哪个网段。嵌套前缀（如 /8 与 /24）返回更长的那个。</summary>
    public bool TryMatch(IPAddress address, out CidrRange match)
    {
        ArgumentNullException.ThrowIfNull(address);

        match = default;
        if (_ranges.Count == 0) return false;

        var target = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var isV4 = target.AddressFamily == AddressFamily.InterNetwork;
        if (!isV4 && target.AddressFamily != AddressFamily.InterNetworkV6) return false;

        var bytes = target.GetAddressBytes();
        var current = isV4 ? _rootV4 : _rootV6;
        var best = -1;

        var nodes = CollectionsMarshal.AsSpan(_nodes);
        if (nodes[current].Range >= 0) best = nodes[current].Range;   // /0 前缀

        for (var i = 0; i < bytes.Length * 8; i++)
        {
            var bit = (bytes[i >> 3] >> (7 - (i & 7))) & 1;
            var next = bit == 0 ? nodes[current].Zero : nodes[current].One;
            if (next < 0) break;

            current = next;
            if (nodes[current].Range >= 0) best = nodes[current].Range;
        }

        if (best < 0) return false;

        match = _ranges[best];
        return true;
    }

    public bool Contains(IPAddress address) => TryMatch(address, out _);

    // ================= 加载 =================

    /// <summary>从文件加载。支持 #、//、; 注释和行内空格备注。</summary>
    public static CidrTable Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var reader = new StreamReader(path, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Parse(reader);
    }

    public static CidrTable Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return ParseLines(lines);
    }

    /// <summary>
    /// 从若干行文本构建。
    /// 传了 invalidLines 时：坏行记进去并跳过（适合公开的脏表）；不传则抛 FormatException（适合自己维护的表）。
    /// </summary>
    public static CidrTable ParseLines(IEnumerable<string> lines, ICollection<string>? invalidLines = null)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var table = new CidrTable();
        var lineNumber = 0;

        foreach (var raw in lines)
        {
            lineNumber++;
            var text = StripComment(raw);
            if (text.Length == 0) continue;

            if (!CidrRange.TryParse(text, out var range))
            {
                var message = $"第 {lineNumber} 行无法解析为 CIDR: \"{raw}\"";
                if (invalidLines is null) throw new FormatException(message);
                invalidLines.Add(message);
                continue;
            }

            table.Add(range);
        }

        return table;
    }

    private static string StripComment(string line)
    {
        var text = line;

        foreach (var token in CommentTokens)
        {
            var at = text.IndexOf(token, StringComparison.Ordinal);
            if (at >= 0) text = text[..at];
        }

        text = text.Trim();
        var separator = text.IndexOfAny(TokenSeparators);
        return separator >= 0 ? text[..separator].Trim() : text;
    }

    // ================= Trie 内部 =================

    private int NewNode()
    {
        _nodes.Add(new Node { Zero = -1, One = -1, Range = -1 });
        return _nodes.Count - 1;
    }

    private int GetChild(int node, int bit)
    {
        var nodes = CollectionsMarshal.AsSpan(_nodes);
        return bit == 0 ? nodes[node].Zero : nodes[node].One;
    }

    private void SetChild(int node, int bit, int child)
    {
        var nodes = CollectionsMarshal.AsSpan(_nodes);
        if (bit == 0) nodes[node].Zero = child;
        else nodes[node].One = child;
    }

    private void SetRange(int node, int range)
    {
        var nodes = CollectionsMarshal.AsSpan(_nodes);
        nodes[node].Range = range;
    }
}
