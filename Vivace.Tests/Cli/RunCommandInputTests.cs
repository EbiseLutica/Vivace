using System.Collections.Concurrent;
using System.Text;
using Vivace.Cli;
using Vivace.Testing;
using Vivace.Tests.Support;

namespace Vivace.Tests.Cli;

/// <summary>vivace run の標準入力。入力の読み取りが同期に止まっても、エンジンは時計を進め、入力の行を適用する。</summary>
public class RunCommandInputTests
{
    /// <summary>
    /// 読み取りが止まっているあいだも、エンジンは待ちの点（最後の時刻）まで進み、先に来た行は到着として適用される。
    /// 読み取りを呼び出しのスレッドでやると、エンジンが始まらず、ここで時間切れになる。
    /// </summary>
    [Fact]
    public async Task BlockingInputDoesNotStopTheEngine()
    {
        var until = Scenario.Start.AddHours(1);
        var clock = new GatedClock(Scenario.Start, until);
        using var folder = new DefinitionFolder(TestWorld.Files().ToList());
        var output = new Recorder();
        var input = new BlockingLines();
        input.Add("mention taro hanako こんにちは");
        var run = Task.Run(() => RunCommand.RunAsync(folder.Path, clock, Scenario.WorldSeed, true, output, CancellationToken.None, until, input: input));
        try
        {
            await clock.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await WaitForAsync(() => output.Text.Contains("太郎にメンションが届いた（hanako: こんにちは）", StringComparison.Ordinal));

            Assert.False(run.IsCompleted);
        }
        finally
        {
            clock.Release.TrySetResult();
            input.Finish();
        }

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    /// <summary>条件が成り立つまで短い間隔で確かめる。成り立たないまま時間切れになったら、例外にする。</summary>
    /// <param name="condition">確かめる条件。</param>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("条件が時間内に成り立たなかった。");
            }

            await Task.Delay(10);
        }
    }

    /// <summary>複数のスレッドから書かれ、読まれる出力。書いたものをすべて持つ。</summary>
    private sealed class Recorder : TextWriter
    {
        /// <summary>書かれたものすべて。</summary>
        private readonly StringBuilder _text = new();

        /// <summary>書く・読むを1つずつにするロック。</summary>
        private readonly Lock _gate = new();

        /// <inheritdoc />
        public override Encoding Encoding => Encoding.UTF8;

        /// <summary>いままでに書かれたもの。</summary>
        public string Text
        {
            get
            {
                lock (_gate)
                {
                    return _text.ToString();
                }
            }
        }

        /// <inheritdoc />
        public override void Write(char value)
        {
            lock (_gate)
            {
                _text.Append(value);
            }
        }

        /// <inheritdoc />
        public override void Write(string? value)
        {
            lock (_gate)
            {
                _text.Append(value);
            }
        }
    }

    /// <summary>行を渡すまで、同期に止まる入力（Console.In と同じく、非同期の読みも同期に待つ）。Finish で入力の終わりになる。</summary>
    private sealed class BlockingLines : TextReader
    {
        /// <summary>まだ読まれていない行。</summary>
        private readonly BlockingCollection<string> _lines = new();

        /// <summary>行を1つ渡す。</summary>
        /// <param name="line">渡す行。</param>
        public void Add(string line) => _lines.Add(line);

        /// <summary>入力の終わりにする。残りの行は読めるが、そのあとは null を返す。</summary>
        public void Finish() => _lines.CompleteAdding();

        /// <inheritdoc />
        public override string? ReadLine()
        {
            try
            {
                return _lines.Take();
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        /// <inheritdoc />
        public override Task<string?> ReadLineAsync() => Task.FromResult(ReadLine());
    }
}
