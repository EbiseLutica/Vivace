using System.Collections.Immutable;
using System.Text.Json;
using Vivace.Core;
using Vivace.Core.Domain;
using Vivace.Core.Domain.State;
using Vivace.Core.Events;
using Vivace.Core.Events.Payloads;
using Vivace.Core.Signals;
using Vivace.Tests.Support;

namespace Vivace.Tests.Rules;

/// <summary>受信箱の処理の結果を当てる規則（処理した通知を外す）と、発話でない外向きの操作の規則。</summary>
public class InboxOperationRulesTests
{
    /// <summary>太郎宛ての通知（連番は seq）を受信箱に積んだ状態。</summary>
    private static SimState WithInbox(params long[] seqs)
    {
        var state = Fixture.WithTaro();
        foreach (var seq in seqs)
        {
            state = Fixture.Apply(state, Arrived(seq)).State;
        }

        return state;
    }

    /// <summary>処理の結果を当てると、結果に入った通知だけが受信箱から外れ、残りは残る。</summary>
    [Fact]
    public void HandledRemovesOnlyTheItemsInTheOutcomes()
    {
        var state = WithInbox(9, 10, 11);
        var outcomes = ImmutableArray.Create(new InboxHandledPayload.InboxOutcome(9, InboxHandledPayload.InboxOutcomeKind.Reply), new InboxHandledPayload.InboxOutcome(11, InboxHandledPayload.InboxOutcomeKind.Seen));

        var result = Fixture.Apply(state, Handled(20, outcomes));

        Assert.Equal(EventStatus.Applied, result.Status);
        Assert.Equal([10L], result.State.Personas[Fixture.Taro].Inbox.Select(item => item.Seq));
    }

    /// <summary>処理の結果は、ペルソナがいなければ適用しない。</summary>
    [Fact]
    public void HandledWithoutPersonaIsSkipped()
    {
        var result = Fixture.Apply(Fixture.Empty(), Handled(20, []));

        Assert.Equal(EventStatus.Skipped, result.Status);
    }

    /// <summary>発話でない外向きの操作（フォロー）は、未送信の操作として積まれ、配信のシグナルが出る。発話にはならない。</summary>
    [Fact]
    public void FollowOperationQueuesAnOperationAndSignalsDelivery()
    {
        var result = Fixture.Apply(Fixture.WithTaro(), Follow(30, "花子"));

        Assert.Equal(EventStatus.Applied, result.Status);
        var operation = Assert.Single(result.State.Personas[Fixture.Taro].Outbound);
        Assert.Equal(30, operation.Seq);
        Assert.Equal("console", operation.Channel);
        Assert.Equal("follow", operation.OperationKind);
        Assert.False(operation.IsSpeech);
        Assert.Equal("花子", operation.Payload.GetProperty("userId").GetString());
        var signal = Assert.IsType<DeliverSignal>(Assert.Single(result.Signals));
        Assert.Equal(operation, signal.Operation);
        Assert.Empty(result.State.Personas[Fixture.Taro].Posting.Recent);
    }

    /// <summary>太郎宛ての到着（メンション）のイベント。</summary>
    private static SimEvent Arrived(long seq) =>
        Fixture.Event(seq, Fixture.Now, EventTypes.NotificationArrived, new NotificationArrivedPayload(new PersonaDefId("taro"), Item(seq)), null);

    /// <summary>受信箱のアイテム（花子からのメンション）。</summary>
    private static InboxItem Item(long seq) =>
        new(0, "console", InboxKind.Message, "mention", new Sender("花子", "花子", null), Audience.Public, null, $"こんにちは {seq}", [], [], null, null, null, JsonDocument.Parse("{}").RootElement.Clone());

    /// <summary>処理の結果のイベント。</summary>
    private static SimEvent Handled(long seq, ImmutableArray<InboxHandledPayload.InboxOutcome> outcomes) =>
        Fixture.Event(seq, Fixture.Now, EventTypes.InboxHandled, new InboxHandledPayload(outcomes, null), Fixture.Taro);

    /// <summary>フォローバックの操作のイベント。</summary>
    private static SimEvent Follow(long seq, string userId) =>
        Fixture.Event(seq, Fixture.Now, EventTypes.OutboundOperation,
            new OutboundOperationPayload("console", "follow", JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { ["userId"] = userId })),
            Fixture.Taro);
}
