using Avalonia;
using Ghost.Profiler.Core;

namespace Ghost.Profiler.ViewModels;

public sealed class CallTreeRow
{
    public ProfileTreeNode Node { get; }
    public int Depth { get; }
    public bool IsExpanded { get; set; }

    public bool HasChildren => Node.Children.Count > 0;
    public Thickness IndentMargin => new(Depth * 16.0, 0, 4, 0);
    public string ExpanderGlyph => HasChildren ? (IsExpanded ? "▼" : "▶") : string.Empty;

    public string Name => Node.Name;
    public string TotalMsText => $"{Node.TotalMs:0.000}";
    public string SelfMsText => $"{Node.SelfMs:0.000}";
    public string FramePercentText => $"{Node.FramePercent:0.0}%";
    public string CallsText => Node.Calls.ToString();
    public string ThreadName => Node.ThreadName;
    public string AllocText => FormatAlloc(Node.AllocBytes);
    public string NativeAllocText => FormatAlloc(Node.NativeAllocBytes);
    public string PersistentAllocText => FormatAlloc(Node.PersistentNativeAllocBytes);

    public CallTreeRow(ProfileTreeNode node, int depth, bool isExpanded)
    {
        Node = node;
        Depth = depth;
        IsExpanded = isExpanded;
    }

    private static string FormatAlloc(long bytes)
    {
        if (bytes <= 0)
        {
            return "-";
        }

        if (bytes >= 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0):0.00} MB";
        }

        if (bytes >= 1024)
        {
            return $"{bytes / 1024.0:0.0} KB";
        }

        return $"{bytes} B";
    }
}
