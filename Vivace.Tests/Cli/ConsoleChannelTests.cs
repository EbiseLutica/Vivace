using System.Text.Json;
using Vivace.Cli;
using Vivace.Core.Channels;
using Vivace.Core.Domain;
using Vivace.Core.Llm;
using Vivace.Core.Time;
using Vivace.Testing;
using Vivace.Tests.Support;

namespace Vivace.Tests.Cli;

/// <summary>コンソールのチャンネル。投稿を、ペルソナの表示名と現地の時刻つきで1行に書き、送ったものとして返す。</summary>
public class ConsoleChannelTests
{
    /// <summary>送った投稿は、現地の時刻、チャンネルの種類、表示名、本文の1行になる。</summary>
    [Fact]
    public async Task SendWritesOneLineWithLocalTimeAndDisplayName()
    {
        var definitions = TestWorld.LoadOrThrow();
        var offsets = definitions.Worlds.Values.ToDictionary(world => new WorldId(world.Id.Value), world => world.UtcOffset);
        var output = new StringWriter { NewLine = "\n" };
        var channel = new ConsoleChannel(new DisplayNames(definitions), offsets, output);
        var request = new OutboundRequest(
            Seq: 22,
            Persona: new PersonaId("taro"),
            At: new DateTimeOffset(2026, 11, 1, 14, 8, 0, TimeSpan.Zero),
            OperationKind: "post",
            IsSpeech: true,
            Payload: JsonDocument.Parse("""{"body":"今日の授業眠い"}""").RootElement.Clone());

        var result = await channel.SendAsync(request, CancellationToken.None);

        Assert.Equal("console", channel.Kind);
        Assert.Equal("11-01 23:08 [送信 console] 太郎: 今日の授業眠い\n", output.ToString());
        Assert.Equal(new SendResult.Sent("console-22"), result);
    }

    /// <summary>返信は、誰へ何と返したかが1行に残る。</summary>
    [Fact]
    public async Task ReplyWritesWhoRepliedToWhomWithWhat()
    {
        var output = new StringWriter { NewLine = "\n" };
        var channel = Channel(output);

        var result = await channel.SendAsync(Request("reply", """{"body":"こんにちは","replyTo":"花子"}"""), CancellationToken.None);

        Assert.Equal("11-01 23:08 [送信 console] 太郎 → 花子: こんにちは\n", output.ToString());
        Assert.Equal(new SendResult.Sent("console-22"), result);
    }

    /// <summary>フォローバックは、誰をフォローし返したかが1行に残る。</summary>
    [Fact]
    public async Task FollowWritesWhoFollowedBack()
    {
        var output = new StringWriter { NewLine = "\n" };
        var channel = Channel(output);

        var result = await channel.SendAsync(Request("follow", """{"userId":"花子"}"""), CancellationToken.None);

        Assert.Equal("11-01 23:08 [送信 console] 太郎が花子をフォローし返した\n", output.ToString());
        Assert.Equal(new SendResult.Sent("console-22"), result);
    }

    /// <summary>コンソールが送れない操作は、送っていない失敗として返し、何も書かない。</summary>
    [Fact]
    public async Task UnsupportedOperationFailsWithoutSending()
    {
        var output = new StringWriter { NewLine = "\n" };
        var channel = Channel(output);

        var result = await channel.SendAsync(Request("react", "{}"), CancellationToken.None);

        Assert.Equal(string.Empty, output.ToString());
        var failed = Assert.IsType<SendResult.Failed>(result);
        Assert.True(failed.SurelyNotSent);
    }

    /// <summary>テスト用のコンソールのチャンネル（テスト用の町の時差）。</summary>
    private static ConsoleChannel Channel(TextWriter output)
    {
        var definitions = TestWorld.LoadOrThrow();
        var offsets = definitions.Worlds.Values.ToDictionary(world => new WorldId(world.Id.Value), world => world.UtcOffset);
        return new ConsoleChannel(new DisplayNames(definitions), offsets, output);
    }

    /// <summary>太郎の、14:08 UTC（現地 23:08）の操作。連番は 22。</summary>
    private static OutboundRequest Request(string kind, string payload) =>
        new(Seq: 22, Persona: new PersonaId("taro"), At: new DateTimeOffset(2026, 11, 1, 14, 8, 0, TimeSpan.Zero), OperationKind: kind, IsSpeech: kind == "reply", Payload: JsonDocument.Parse(payload).RootElement.Clone());

    /// <summary>run は投稿を送信の行として書く。文面は渡した LLM が作る。</summary>
    [Fact]
    public async Task RunPrintsPostsAsChannelLines()
    {
        using var folder = new DefinitionFolder(TestWorld.Files().ToList());
        var output = new StringWriter { NewLine = "\n" };
        var llm = new ScriptedLlm().Reply("post.compose", "テストの文面");

        var code = await RunCommand.RunAsync(folder.Path, new VirtualClock(Scenario.Start), Scenario.WorldSeed, false, output, CancellationToken.None, Scenario.Start.AddDays(2), llm: llm);

        Assert.Equal(0, code);
        Assert.Contains("[送信 console] 太郎: テストの文面\n", output.ToString(), StringComparison.Ordinal);
    }
}
