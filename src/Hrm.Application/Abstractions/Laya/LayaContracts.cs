namespace Hrm.Application.Abstractions.Laya;

/// <summary>Một câu hỏi typed gửi cho Laya decision model.</summary>
/// <param name="Type">"choice" | "scale" | "noul"</param>
/// <param name="Options">Danh sách nhãn cho choice question.</param>
/// <param name="Range">Phạm vi [min, max] cho scale question.</param>
public sealed record LayaQuestion(string Type, string[]? Options = null, int[]? Range = null);

/// <summary>Yêu cầu gửi đến POST /ask.</summary>
public sealed record LayaAskRequest(
    string State,
    Dictionary<string, LayaQuestion> Questions);

/// <summary>Câu trả lời cho một câu hỏi.</summary>
public sealed record LayaAnswer(
    string Label,
    double Probability,
    Dictionary<string, double>? Distribution = null);

/// <summary>Phản hồi từ POST /ask.</summary>
public sealed record LayaAskResponse(Dictionary<string, LayaAnswer> Answers);
