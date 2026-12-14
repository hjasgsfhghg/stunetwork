using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StuNetwork.Core.Classification;
using StuNetwork.Core.Flows;

namespace StuNetwork.APP.ViewModels;

public sealed class FlowDetailRow
{
    public string ProcessName { get; init; } = string.Empty;
    public string Pid { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Protocol { get; init; } = string.Empty;
    public string LocalPort { get; init; } = string.Empty;
    public string Remote { get; init; } = string.Empty;
    public string Down { get; init; } = string.Empty;
    public string Up { get; init; } = string.Empty;
    public string Total { get; init; } = string.Empty;

    public static FlowDetailRow From(FlowSnapshot flow) => new()
    {
        ProcessName = flow.ProcessName,
        Pid = flow.Key.Pid.ToString(CultureInfo.InvariantCulture),
        Category = flow.Category.DisplayName(),
        Protocol = flow.Key.Protocol,
        LocalPort = flow.Key.LocalPort.ToString(CultureInfo.InvariantCulture),
        Remote = $"{flow.Key.RemoteAddress}:{flow.Key.RemotePort}",
        Down = ByteFormat.Format(flow.BytesIn),
        Up = ByteFormat.Format(flow.BytesOut),
        Total = ByteFormat.Format(flow.PayloadBytes)
    };
}

public sealed partial class ProcessGroupRow : ObservableObject
{
    private readonly IReadOnlyList<FlowSnapshot> _flows;

    [ObservableProperty]
    private bool _isExpanded;

    public ProcessGroupRow(string processName, IReadOnlyList<FlowSnapshot> flows, long denominator, bool expanded)
    {
        ProcessName = processName;
        _flows = flows;

        long bytesIn = 0;
        long bytesOut = 0;
        foreach (var flow in flows)
        {
            bytesIn += flow.BytesIn;
            bytesOut += flow.BytesOut;
        }

        var total = bytesIn + bytesOut;
        Down = ByteFormat.Format(bytesIn);
        Up = ByteFormat.Format(bytesOut);
        Total = ByteFormat.Format(total);
        Percent = denominator > 0 ? total * 100.0 / denominator : 0;

        _isExpanded = expanded;
        if (expanded) PopulateChildren();
    }

    public string ProcessName { get; }
    public string Pid { get; } = string.Empty;
    public string Category { get; } = string.Empty;
    public string Protocol { get; } = string.Empty;
    public string LocalPort { get; } = string.Empty;
    public string Remote { get; } = string.Empty;
    public string Down { get; }
    public string Up { get; }
    public string Total { get; }
    public double Percent { get; }
    public string ExpandGlyph => IsExpanded ? "▾" : "▸";
    public ObservableCollection<FlowDetailRow> Children { get; } = [];

    public event EventHandler<bool>? ExpandedChanged;

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ExpandGlyph));
        if (value) PopulateChildren();
        else Children.Clear();
        ExpandedChanged?.Invoke(this, value);
    }

    private void PopulateChildren()
    {
        if (Children.Count > 0) return;

        foreach (var flow in _flows.OrderByDescending(f => f.PayloadBytes))
        {
            Children.Add(FlowDetailRow.From(flow));
        }
    }
}

public static class ByteFormat
{
    public static string Format(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
    };
}
