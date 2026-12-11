using Vivace.Core.Decision;
using Vivace.Core.Domain.State;
using Vivace.Core.Domain;
using Vivace.Core.Events.Guards;
using Vivace.Core.Events.Payloads;
using Vivace.Core.Events;
using Vivace.Core.Randomness;
using Vivace.Core;
using Vivace.Tests.Support;

namespace Vivace.Tests.Decision;

/// <summary>
/// スマホを開く機会の決定。候補は「投稿する」（sns.post）、「スマホを開く（受信箱を見る）」（sns.inbox）と「何もしない」。投稿はブロックの残りで切る。
/// </summary>
public class PhoneDeciderTests
{
    private static readonly PlaceId TaroRoom = new("taro_room");
    private const string Block = "reading@2026-11-01";
    private const string Post = "post_sns";
    private const string Inbox = "core.check_inbox";
    private const int Positions = 40;

    /// <summary>読書の固定ブロック（残りが length）の中で、読書を始めた太郎の状態。</summary>
    private static SimState InBlock(TimeSpan length)
    {
        var plan = new DayPlan(
            1,
            Fixture.Now,
            Fixture.Now.AddHours(24),
            Fixture.Now.AddHours(21),
            PlanSource.Fallback,
            [new PlanBlock(Block, BlockKind.Fixed, Fixture.Now, Fixture.Now + length, "read_book", TaroRoom, PhonePolicy.Open, null, [], PartnerAbsentPolicy.Continue)],
            null);
        var committed = Fixture.Event(10, Fixture.Now, EventTypes.PlanCommitted, new PlanCommittedPayload(plan), Fixture.Taro, new Guard([new PlanVersionCheck(0)], RejectAction.Drop));
        var state = Fixture.Apply(Fixture.WithTaro(), committed).State;
        var started = Fixture.Event(11, Fixture.Now, EventTypes.ActionStarted, new ActionStartedPayload("read_book", TaroRoom, length, ActivityReason.Block, 0, Block), Fixture.Taro);
        return Fixture.Apply(state, started).State;
    }

    /// <summary>位置を指定して、スマホを開く機会の決定を1回する。</summary>
    private static DeciderOutput Decide(SimState state, ulong position) => Decide(state, position, Fixture.Context);

    /// <summary>規則のコンテキストを指定して、スマホを開く機会の決定を1回する。</summary>
    private static DeciderOutput Decide(SimState state, ulong position, RuleContext context)
    {
        var random = new SplitMixRandomSource().Open(state.Worlds[Fixture.World].Seed, Fixture.Taro.Value, "decide", position);
        return new UtilityDecider().Decide(new DecisionContext(state, Fixture.Taro, Fixture.Now, DecisionReason.Phone, Block, context, random));
    }

    /// <summary>位置を変えて、決定を集める。</summary>
    private static List<DeciderOutput> Outputs(SimState state) =>
        Enumerable.Range(0, Positions).Select(position => Decide(state, (ulong)position)).ToList();

    /// <summary>投稿の送り先がないペルソナは、スマホを開く機会に投稿を候補にしない。何もしないだけになる（投稿がある場合の対照は CandidatesAreOnlyPostAndIdle）。</summary>
    [Fact]
    public void PersonaWithoutChannelNeverPostsOnPhone()
    {
        var context = Fixture.ContextWithoutTaroChannels();

        var outputs = Enumerable.Range(0, Positions).Select(position => Decide(InBlock(TimeSpan.FromHours(1)), (ulong)position, context)).ToList();

        Assert.All(outputs, output => Assert.Equal(UtilityDecider.Idle, output.Payload.ActionId));
    }

    /// <summary>投稿をスキップした直後は、スマホを開く機会に投稿を候補にしない。投稿以外（受信箱と何もしない）は残る。</summary>
    [Fact]
    public void SkipJustBeforeLeavesNoPost()
    {
        var skipped = Fixture.Apply(InBlock(TimeSpan.FromHours(1)), Fixture.Event(20, Fixture.Now, EventTypes.PostSkipped, new PostSkippedPayload(PostSkippedPayload.PostSkipReason.AllRejected, null), Fixture.Taro)).State;

        var outputs = Outputs(skipped);

        Assert.DoesNotContain(outputs, output => output.Payload.ActionId == Post);
        Assert.Contains(outputs, output => output.Payload.ActionId == Inbox);
    }

    /// <summary>候補は投稿、受信箱を見る、何もしない。どれも副行動として、いまの場所のまま（移動なし）。何もしないは所要時間 0。</summary>
    [Fact]
    public void CandidatesArePostInboxAndIdle()
    {
        var outputs = Outputs(InBlock(TimeSpan.FromHours(1)));

        Assert.All(outputs, output => Assert.Contains(output.Payload.ActionId, new[] { Post, Inbox, UtilityDecider.Idle }));
        Assert.Contains(outputs, output => output.Payload.ActionId == Post);
        Assert.Contains(outputs, output => output.Payload.ActionId == Inbox);
        Assert.All(outputs, output =>
        {
            Assert.True(output.Payload.IsSubAction);
            Assert.Equal(TaroRoom, output.Payload.Place);
            Assert.Equal(0, output.Payload.TravelMinutes);
            Assert.True(output.Payload.Route.IsEmpty);
        });
        Assert.All(
            outputs.Where(output => output.Payload.ActionId == UtilityDecider.Idle),
            output => Assert.Equal(TimeSpan.Zero, output.Payload.Duration));
    }

    /// <summary>残りが投稿の最短（3 分）より短くても、投稿は残りで切って候補に残る。残り 2 分なら、どの投稿も 2 分になる。</summary>
    [Fact]
    public void ShortRemainderCutsPostToRemainder()
    {
        var outputs = Outputs(InBlock(TimeSpan.FromMinutes(2)));

        Assert.Contains(outputs, output => output.Payload.ActionId == Post);
        Assert.All(outputs.Where(output => output.Payload.ActionId == Post), output => Assert.Equal(TimeSpan.FromMinutes(2), output.Payload.Duration));
    }

    /// <summary>行動の制限（投稿のクールダウン 60 分）は、副行動の投稿にも効く。10 分前に投稿を始めていれば外れ、61 分前なら候補に戻る。</summary>
    [Fact]
    public void ActionCooldownAppliesToPhonePost()
    {
        var recent = WithLastStarted(InBlock(TimeSpan.FromHours(1)), Fixture.Now.AddMinutes(-10));
        var old = WithLastStarted(InBlock(TimeSpan.FromHours(1)), Fixture.Now.AddMinutes(-61));

        Assert.DoesNotContain(Outputs(recent), output => output.Payload.ActionId == Post);
        Assert.Contains(Outputs(old), output => output.Payload.ActionId == Post);
    }

    /// <summary>投稿の行動の、最後に始めた時刻を書き換えた状態。</summary>
    private static SimState WithLastStarted(SimState state, DateTimeOffset at)
    {
        var persona = state.Personas[Fixture.Taro];
        var usage = new ActionUsage(at, new DateOnly(2026, 11, 2), 1, 0);
        return Fixture.With(state, persona with { Usage = persona.Usage.SetItem(Post, usage) });
    }

    /// <summary>
    /// 出力が guard で却下されると（ここでは行動のバージョンが違う）、決定中を下ろし、ブロックの行動は残し、決め直しを積む。
    /// 却下の動きが Redecide である必要がある（Drop だと決定中のまま残る）。
    /// </summary>
    [Fact]
    public void RejectedPhoneDecisionClearsDecidingAndKeepsBlockAction()
    {
        var state = InBlock(TimeSpan.FromHours(1));
        var request = Fixture.Event(12, Fixture.Now, EventTypes.DecisionRequested, new DecisionRequestedPayload(DecisionReason.Phone, Block), Fixture.Taro);
        var deciding = Fixture.Apply(state, request).State;
        var output = Decide(deciding, 0);
        var stale = Fixture.With(deciding, deciding.Personas[Fixture.Taro] with { ActivityVersion = 1 });

        var result = Fixture.Apply(stale, Fixture.Event(13, Fixture.Now, EventTypes.ActivityChosen, output.Payload, Fixture.Taro, output.Guard, 12));

        Assert.Equal(EventStatus.Rejected, result.Status);
        var taro = result.State.Personas[Fixture.Taro];
        Assert.False(taro.Deciding);
        Assert.Equal("read_book", taro.Activity!.ActionId);
        Assert.Equal(new DecisionRequestedPayload(DecisionReason.Retry, null), Assert.Single(result.FollowUps).Payload);
    }

    /// <summary>
    /// 受信箱を見る行動の重みは、base 0.1 × 未読の倍率 (1 + 0.5 × 未読)。投稿はクールダウン中で候補にならず、候補は受信箱と「何もしない」（重み 1.0）だけ。
    /// 手計算：未読 0 なら 0.1 / 1.1 ≒ 9.1%、未読 4 なら 0.3 / 1.3 ≒ 23.1%。400 回の位置で、その近くに入る（倍率を 1 にすると 9.1% のままになり、落ちる）。
    /// </summary>
    [Theory]
    [InlineData(0, 0.091)]
    [InlineData(4, 0.231)]
    public void InboxShareFollowsTheUnreadMultiplier(int unread, double expectedShare)
    {
        var context = Fixture.Context;
        var cooled = WithPostCooldown(InBlock(TimeSpan.FromHours(1)));
        var state = WithUnread(cooled, context, unread);

        var outputs = Enumerable.Range(0, 400).Select(position => Decide(state, (ulong)position, context)).ToList();
        var share = outputs.Count(output => output.Payload.ActionId == Inbox) / 400.0;

        Assert.InRange(share, expectedShare - 0.05, expectedShare + 0.05);
    }

    /// <summary>太郎が、たったいま投稿したところの状態（クールダウン中）。</summary>
    private static SimState WithPostCooldown(SimState state)
    {
        var persona = state.Personas[Fixture.Taro];
        return Fixture.With(state, persona with { Posting = persona.Posting with { LastPostAt = Fixture.Now } });
    }

    /// <summary>太郎の受信箱に、件数の未読の話しかけを入れた状態。</summary>
    private static SimState WithUnread(SimState state, RuleContext context, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var item = new InboxItem(0, "console", InboxKind.Message, "mention", new Sender("花子", "花子", null), Audience.Public, null, "こんにちは", [], [], null, null, null,
                System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { ["line"] = "mention" }));
            var arrived = Fixture.Event(30 + i, Fixture.Now, EventTypes.NotificationArrived, new NotificationArrivedPayload(new PersonaDefId("taro"), item), null);
            state = new EventApplier(context).Apply(state, arrived).State;
        }

        return state;
    }
}
