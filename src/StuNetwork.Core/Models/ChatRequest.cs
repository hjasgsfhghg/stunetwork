namespace StuNetwork.Core.Models;

public class ChatRequest
{
    public ActionType Action { get; set; }
    public string UserMessage { get; set; } = string.Empty;
    public string? SessionId { get; set; }
}
