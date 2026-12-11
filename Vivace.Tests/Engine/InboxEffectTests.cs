using System.Text.Json;
using Vivace.Core;
using Vivace.Core.Domain;
using Vivace.Core.Events;
using Vivace.Core.Events.Payloads;
using Vivace.Core.Handlers;
using Vivace.Core.Llm;
using Vivace.Core.Time;
using Vivace.Testing;
using Vivace.Tests.Storage;
using Vivace.Tests.Support;

namespace Vivace.Tests.Engine;

/// <summary>
/// 受信箱の効果（sns.inbox）を、台本の LLM と仮想の時計で通しに回す。話しかけは次のスマホを開く機会で返事をし、
/// フォローはフォローし返す。LLM がなければ話しかけは受信箱に残る。止めて起動し直しても、同じ通知は一度だけ処理する。
/// </summary>
public class InboxEffectTests
{
    /// <summary>台本の返事。</summary>
    internal const string Reply = "そうだね、今日も静かだった";

    /// <summary>花子からの話しかけに、太郎が次のスマホを開く機会で返事をする。返事は、開いた行動の終わりに出る。</summary>
    [Fact]
    public async Task MentionIsRepliedAtTheNextPhoneOpportunity()
    {
        var ct = TestContext.Current.CancellationToken;
        var channel = new RecordingChannel(Scenario.ChannelKind);
        await using var engine = await Scenario.CreateAsync(llm: new ScriptedLlm().Reply("inbox.reply", Reply), channels: [channel]);
        await engine.InjectAsync(Message("花子", "こんにちは"), ct);

        await engine.RunUntilAsync(Scenario.Start.AddDays(1), ct);

        var arrival = ArrivalSeq(engine, InboxKind.Message);
        var opened = FirstOpening(engine);
        var end = opened.Time + ((ActionStartedPayload)opened.Payload).Duration;
        var speech = Assert.Single(engine.Log, entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.OutboundSpeech);
        var reply = (OutboundSpeechPayload)speech.Event.Payload;
        Assert.Equal(end, speech.Event.Time);
        Assert.Equal(OutboundSpeechPayload.OutboundPostKind.Reply, reply.Kind);
        Assert.Equal("花子", reply.ReplyTo);
        Assert.Equal(Reply, reply.Body);
        Assert.Equal(arrival, Assert.Single(reply.BasisSeqs));

        var handled = Assert.Single(engine.Log, entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.InboxHandled && entry.Event.Time == end);
        var outcome = Assert.Single(((InboxHandledPayload)handled.Event.Payload).Outcomes);
        Assert.Equal(arrival, outcome.ItemSeq);
        Assert.Equal(InboxHandledPayload.InboxOutcomeKind.Reply, outcome.Result);

        var sent = Assert.Single(channel.Sent, request => request.OperationKind == "reply");
        Assert.Equal("花子", sent.Payload.GetProperty("replyTo").GetString());
        Assert.Empty(engine.State.Personas[new PersonaId("taro")].Inbox);
    }

    /// <summary>フォローされたら、次のスマホを開く機会でフォローし返す。発話にはならない。</summary>
    [Fact]
    public async Task FollowIsFollowedBackAtTheNextPhoneOpportunity()
    {
        var ct = TestContext.Current.CancellationToken;
        var channel = new RecordingChannel(Scenario.ChannelKind);
        await using var engine = await Scenario.CreateAsync(llm: new ScriptedLlm(), channels: [channel]);
        await engine.InjectAsync(Follow("花子"), ct);

        await engine.RunUntilAsync(Scenario.Start.AddDays(1), ct);

        var arrival = ArrivalSeq(engine, InboxKind.Follow);
        var opened = FirstOpening(engine);
        var end = opened.Time + ((ActionStartedPayload)opened.Payload).Duration;
        var operation = Assert.Single(engine.Log, entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.OutboundOperation);
        Assert.Equal(end, operation.Event.Time);
        Assert.Equal("follow", ((OutboundOperationPayload)operation.Event.Payload).OperationKind);
        Assert.DoesNotContain(engine.Log, entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.OutboundSpeech);
        var handled = Assert.Single(engine.Log, entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.InboxHandled && entry.Event.Time == end);
        var outcome = Assert.Single(((InboxHandledPayload)handled.Event.Payload).Outcomes);
        Assert.Equal(arrival, outcome.ItemSeq);
        Assert.Equal(InboxHandledPayload.InboxOutcomeKind.FollowBack, outcome.Result);
        var sent = Assert.Single(channel.Sent, request => request.OperationKind == "follow");
        Assert.Equal("花子", sent.Payload.GetProperty("userId").GetString());
    }

    /// <summary>LLM がなければ、話しかけは返事もされず、受信箱に残る。フォローバックは LLM を使わないので、そのまま行う。</summary>
    [Fact]
    public async Task WithoutLlmTheMentionStaysInTheInboxAndFollowStillWorks()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var engine = await Scenario.CreateAsync();
        await engine.InjectAsync(Message("花子", "こんにちは"), ct);
        await engine.InjectAsync(Follow("花子"), ct);

        await engine.RunUntilAsync(Scenario.Start.AddDays(1), ct);

        var mention = ArrivalSeq(engine, InboxKind.Message);
        var opened = FirstOpening(engine);
        Assert.Contains(engine.Log, entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.OutboundOperation);
        Assert.DoesNotContain(engine.Log, entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.OutboundSpeech);
        var first = engine.Log.Single(entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.InboxHandled && entry.Event.Time == opened.Time + ((ActionStartedPayload)opened.Payload).Duration);
        Assert.Single(((InboxHandledPayload)first.Event.Payload).Outcomes);
        Assert.Contains(engine.State.Personas[new PersonaId("taro")].Inbox, item => item.Seq == mention);
    }

    /// <summary>
    /// 処理の途中で止めて起動し直しても、同じ話しかけには一度だけ返事をする。止めた時点で効果は処理中（出力を待っている）。
    /// </summary>
    [Fact]
    public async Task RestartWhileHandlingRepliesOnlyOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var opening = await FirstOpeningTimeAsync(ct);
        using var temp = new TempDatabase();

        long mention;
        var blocking = new BlockingLlm(InboxHandler.Purpose);
        var first = await OpenAsync(temp.FilePath, new VirtualClock(Scenario.Start), blocking, ct);
        await using (first)
        {
            await InjectWorldAndMentionAsync(first, ct);
            await RunUntilLlmBlocksAsync(first, opening.AddHours(1), blocking, ct);
            mention = ArrivalSeq(first, InboxKind.Message);
            Assert.Single(first.Log, entry => entry.Status == EventStatus.Applied && entry.Event.PersonaId == new PersonaId("taro") && entry.Event.Payload is ActionStartedPayload { ActionId: "core.check_inbox" });
            Assert.DoesNotContain(first.Log, entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.OutboundSpeech);
        }

        var resumedChannel = new RecordingChannel(Scenario.ChannelKind);
        var resumed = await CatchUpTests.OpenAsync(temp.FilePath, new VirtualClock(opening.AddSeconds(30)), new ScriptedLlm().Reply("inbox.reply", Reply), [resumedChannel], ct);
        await using (resumed)
        {
            await resumed.RecoverAsync(ct);
            await resumed.RunUntilAsync(opening.AddHours(1), ct);

            var replies = resumed.Log.Where(entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.OutboundSpeech).ToList();
            var speech = Assert.Single(replies);
            Assert.Equal(mention, Assert.Single(((OutboundSpeechPayload)speech.Event.Payload).BasisSeqs));
            Assert.Empty(resumed.State.Personas[new PersonaId("taro")].Inbox);
            Assert.Single(resumedChannel.Sent, request => request.OperationKind == "reply");
        }
    }

    /// <summary>
    /// 処理の途中で止めて、追いつき（止めていた間が長い）で起動し直すと、効果は LLM を呼ばず、配信もしない。
    /// 処理の結果は空で、話しかけは受信箱に残る（追いつきの間の返信は作らない）。
    /// </summary>
    [Fact]
    public async Task CatchUpWhileHandlingCallsNoLlmAndSendsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var opening = await FirstOpeningTimeAsync(ct);
        using var temp = new TempDatabase();

        var blocking = new BlockingLlm(InboxHandler.Purpose);
        var first = await OpenAsync(temp.FilePath, new VirtualClock(Scenario.Start), blocking, ct);
        await using (first)
        {
            await InjectWorldAndMentionAsync(first, ct);
            await RunUntilLlmBlocksAsync(first, opening.AddHours(1), blocking, ct);
        }

        var llm = new CatchUpTests.CountingLlm(new ScriptedLlm().Reply("inbox.reply", Reply));
        var channel = new RecordingChannel(Scenario.ChannelKind);
        var resumed = await CatchUpTests.OpenAsync(temp.FilePath, new VirtualClock(opening.AddDays(1)), llm, [channel], ct);
        await using (resumed)
        {
            await resumed.RecoverAsync(ct);
            await resumed.RunUntilAsync(opening.AddDays(1), ct);

            Assert.Equal(0, llm.Calls);
            Assert.Empty(channel.Sent);
            Assert.DoesNotContain(resumed.Log, entry => entry.Status == EventStatus.Applied && entry.Event.EventType == EventTypes.OutboundSpeech);
            Assert.Contains(resumed.Log, entry => entry.Event.Origin == Origin.Catchup && entry.Event.EventType == EventTypes.InboxHandled);
            Assert.Single(resumed.State.Personas[new PersonaId("taro")].Inbox);
        }
    }

    /// <summary>
    /// 指定の時刻まで回すとき、その時刻より後に出る出力（返事が止まっている効果）を待たずに返る。待つと、返らないまま時限で失敗する（bound を次のイベントの時刻に戻すと落ちる）。
    /// </summary>
    [Fact]
    public async Task RunUntilReturnsWithoutWaitingForAnOutputAfterItsTime()
    {
        var ct = TestContext.Current.CancellationToken;
        using var temp = new TempDatabase();
        var blocking = new BlockingLlm(SnsPostHandler.Purpose);
        var first = await OpenAsync(temp.FilePath, new VirtualClock(Scenario.Start), blocking, ct);
        await using (first)
        {
            await CatchUpTests.InjectWorldAndPersonasAsync(first, ct);
            await RunUntilLlmBlocksAsync(first, Scenario.Start.AddDays(2), blocking, ct);
            var at = first.Log.Where(entry => entry.Status == EventStatus.Applied).Max(entry => entry.Event.Time);
            await first.RunUntilAsync(at.AddMinutes(1), ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
        }
    }

    /// <summary>
    /// 効果の LLM 呼び出しが始まるまで回してから止める。呼び出しが始まらなければ（待ちが時限を超えれば）失敗する。
    /// </summary>
    /// <param name="engine">回すエンジン。</param>
    /// <param name="until">回す先の時刻（呼び出しで止めるので、ここまでは届かない）。</param>
    /// <param name="llm">止めた LLM。</param>
    /// <param name="ct">テストのキャンセル。</param>
    internal static async Task RunUntilLlmBlocksAsync(SimEngine engine, DateTimeOffset until, BlockingLlm llm, CancellationToken ct)
    {
        using var stop = new CancellationTokenSource();
        var run = engine.RunUntilAsync(until, stop.Token);
        await llm.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    /// <summary>止めずに回したときの、太郎が最初にスマホを開く（受信箱の副行動が始まる）時刻。</summary>
    private static async Task<DateTimeOffset> FirstOpeningTimeAsync(CancellationToken ct)
    {
        await using var engine = await Scenario.CreateAsync(llm: new ScriptedLlm().Reply("inbox.reply", Reply));
        await engine.InjectAsync(Message("花子", "こんにちは"), ct);
        await engine.RunUntilAsync(Scenario.Start.AddDays(1), ct);
        return FirstOpening(engine).Time;
    }

    /// <summary>適用の記録から、太郎が最初に受信箱の副行動を始めたイベント。</summary>
    private static SimEvent FirstOpening(SimEngine engine) =>
        engine.Log.First(entry => entry.Status == EventStatus.Applied
            && entry.Event.PersonaId == new PersonaId("taro")
            && entry.Event.Payload is ActionStartedPayload { ActionId: "core.check_inbox" }).Event;

    /// <summary>適用の記録から、指定の大分類の到着（通知）の連番。</summary>
    private static long ArrivalSeq(SimEngine engine, InboxKind kind) =>
        engine.Log.Last(entry => entry.Status == EventStatus.Applied
            && entry.Event.Payload is NotificationArrivedPayload arrived && arrived.Item.Kind == kind).Event.Seq;

    /// <summary>花子からの話しかけの投入（太郎の受信箱に入る）。</summary>
    internal static InjectRequest Message(string sender, string text) =>
        InjectRequest.NotificationArrived(new PersonaDefId("taro"), Item(InboxKind.Message, "mention", sender, text), Origin.Test);

    /// <summary>花子からのフォローの投入。</summary>
    internal static InjectRequest Follow(string sender) =>
        InjectRequest.NotificationArrived(new PersonaDefId("taro"), Item(InboxKind.Follow, "follow", sender, null), Origin.Test);

    /// <summary>コンソールの行と同じ形の受信箱のアイテム。</summary>
    private static InboxItem Item(InboxKind kind, string channelType, string sender, string? text) =>
        new(0, Scenario.ChannelKind, kind, channelType, new Sender(sender, sender, null), Audience.Public, null, text, [], [], null, null, null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { ["line"] = channelType }));

    /// <summary>世界と2人を入れて、花子からの話しかけを投入する（止めずに始める）。</summary>
    private static async Task InjectWorldAndMentionAsync(SimEngine engine, CancellationToken ct)
    {
        await CatchUpTests.InjectWorldAndPersonasAsync(engine, ct);
        await engine.InjectAsync(Message("花子", "こんにちは"), ct);
    }

    /// <summary>保存先から、テストの町のエンジンを組む（起動し直しのため、保存先を指定する）。</summary>
    private static Task<SimEngine> OpenAsync(string path, IClock clock, ILlmClient llm, CancellationToken ct) =>
        CatchUpTests.OpenAsync(path, clock, llm, [new RecordingChannel(Scenario.ChannelKind)], ct);

    /// <summary>
    /// 指定の目的（受信箱の返事、投稿の文面など）の呼び出しで、返さずに待つ LLM。呼び出しの開始を Started で知らせ、取り消されるまで待つ（処理の途中で止めるため）。
    /// ほかの目的の呼び出しは、空の文面をすぐ返す。
    /// </summary>
    /// <param name="purpose">止める呼び出しの目的。</param>
    internal sealed class BlockingLlm(string purpose) : ILlmClient
    {
        /// <summary>受信箱の返事の呼び出しが始まったことを知らせる。</summary>
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public async Task<LlmResult<string>> GenerateTextAsync(LlmRequest request, CancellationToken ct)
        {
            if (request.Purpose != purpose)
            {
                return new LlmResult<string>(string.Empty, new LlmUsage("blocked", 0, 0));
            }

            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new LlmResult<string>(string.Empty, new LlmUsage("blocked", 0, 0));
        }
    }
}
