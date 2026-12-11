using Vivace.Core;

namespace Vivace.Cli;

/// <summary>標準入力を1行ずつ読み、到着の投入として engine に入れる。書式が通らない行と、拒否された投入は理由を書く。</summary>
public static class ConsoleInputReader
{
    /// <summary>
    /// 入力の終わり（EOF）か、キャンセルまで読む。空の行は読み飛ばす。EOF のあとも、エンジンは止めない。
    /// </summary>
    /// <param name="input">入力。</param>
    /// <param name="engine">投入先のエンジン。</param>
    /// <param name="output">理由を書く先。</param>
    /// <param name="ct">止めるためのキャンセル。</param>
    public static async Task ReadAsync(TextReader input, VivaceEngine engine, TextWriter output, CancellationToken ct)
    {
        try
        {
            while (await input.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var parsed = ConsoleInputParser.Parse(line);
                if (parsed.Request is not { } request)
                {
                    output.WriteLine(parsed.Error);
                    continue;
                }

                var result = await engine.InjectAsync(request, ct);
                if (!result.Accepted)
                {
                    output.WriteLine($"受け付けなかった: {result.Reason}");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }
}
