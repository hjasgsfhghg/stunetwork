namespace StuNetwork.Core.Models;

public class ChatResponse
{
    public bool Success { get; set; }
    public string Answer { get; set; } = string.Empty;
    public List<string>? ReferenceDocs { get; set; } // 检索参考文档
    public string? ErrorMsg { get; set; }
    public string SessionId { get; set; } = string.Empty;
}
