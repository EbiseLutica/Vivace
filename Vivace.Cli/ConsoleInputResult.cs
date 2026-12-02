using Vivace.Core;

namespace Vivace.Cli;

/// <summary>標準入力の1行を読んだ結果。書式が通れば投入の要求を、通らなければ理由を持つ。</summary>
/// <param name="Request">投入の要求。書式が通らなければ null。</param>
/// <param name="Error">書式が通らなかった理由。通れば null。</param>
public sealed record ConsoleInputResult(InjectRequest? Request, string? Error)
{
    /// <summary>書式が通った結果を作る。</summary>
    /// <param name="request">投入の要求。</param>
    public static ConsoleInputResult Accept(InjectRequest request) => new(request, null);

    /// <summary>書式が通らなかった結果を作る。</summary>
    /// <param name="error">理由。</param>
    public static ConsoleInputResult Invalid(string error) => new(null, error);
}
