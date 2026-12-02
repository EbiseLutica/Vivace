using System.Text.Json;
using Vivace.Core;
using Vivace.Core.Domain.State;
using Vivace.Core.Domain;
using Vivace.Core.Events;
using Vivace.Core.Events.Payloads;
using Vivace.Tests.Support;
using Vivace.Testing;

namespace Vivace.Tests.Rules;

/// <summary>到着イベント（notification.arrived）の適用と投入の検査。</summary>
public class NotificationArrivedRulesTests
{
    private static readonly PersonaDefId TaroDef = new("taro");

    /// <summary>到着は、ペルソナの受信箱に、このイベントの連番のアイテムとして積まれる。処理はしない（シグナルは出さない）。</summary>
    [Fact]
    public void ArrivalIsAddedToInboxWithEventSeq()
    {
        var ev = Fixture.Event(9, Fixture.Now, EventTypes.NotificationArrived, new NotificationArrivedPayload(TaroDef, Item("console")), null);

        var result = Fixture.Apply(Fixture.WithTaro(), ev);

        Assert.Equal(EventStatus.Applied, result.Status);
        Assert.Empty(result.Signals);
        var item = Assert.Single(result.State.Personas[Fixture.Taro].Inbox);
        Assert.Equal(9, item.Seq);
        Assert.Equal("console", item.Channel);
    }

    /// <summary>ペルソナがいなければ、到着は捨てる。</summary>
    [Fact]
    public void ArrivalWithoutPersonaIsSkipped()
    {
        var ev = Fixture.Event(9, Fixture.Now, EventTypes.NotificationArrived, new NotificationArrivedPayload(TaroDef, Item("console")), null);

        var result = Fixture.Apply(Fixture.Empty(), ev);

        Assert.Equal(EventStatus.Skipped, result.Status);
        Assert.Equal("ペルソナがない", result.Reason);
    }

    /// <summary>ペルソナがつながっているチャンネルへの到着は、投入を受け付ける。</summary>
    [Fact]
    public void InjectionOnConnectedChannelIsAccepted()
    {
        var request = InjectRequest.NotificationArrived(TaroDef, Item("console"), Origin.Test);

        var draft = Accept(Fixture.Context, Fixture.WithTaro(), [], request);

        Assert.Equal(EventTypes.NotificationArrived, draft.EventType);
        Assert.Equal(Fixture.Now, draft.Time);
    }

    /// <summary>ペルソナがつながっていないチャンネルへの到着は、拒否する。</summary>
    [Fact]
    public void InjectionOnUnconnectedChannelIsRejected()
    {
        var request = InjectRequest.NotificationArrived(TaroDef, Item("misskey"), Origin.Test);

        Assert.Equal("チャンネルにつながっていない", Reject(Fixture.Context, Fixture.WithTaro(), [], request));
    }

    /// <summary>ペルソナの定義がない到着は、拒否する。</summary>
    [Fact]
    public void InjectionForUnknownPersonaIsRejected()
    {
        var request = InjectRequest.NotificationArrived(new PersonaDefId("nobody"), Item("console"), Origin.Test);

        Assert.Equal("定義がない", Reject(Fixture.Context, Fixture.WithTaro(), [], request));
    }

    /// <summary>ペルソナが生きていなくても、同じ時刻までに生成がキューにあれば、到着を受け付ける。</summary>
    [Fact]
    public void InjectionWithQueuedPersonaIsAccepted()
    {
        var queued = new SimEvent(1, Fixture.Now, EventTypes.PersonaCreated, null, null, new PersonaCreatedPayload(TaroDef, new PlaceId("taro_room")), null, null, null, Origin.Test, null, null);
        var request = InjectRequest.NotificationArrived(TaroDef, Item("console"), Origin.Test);

        var draft = Accept(Fixture.Context, Fixture.Empty(), [queued], request);

        Assert.Equal(EventTypes.NotificationArrived, draft.EventType);
    }

    /// <summary>生成がキューにあっても、到着の時刻より後なら、ペルソナはいないとみなして拒否する（到着の方が先に適用されるため）。</summary>
    [Fact]
    public void InjectionWithPersonaQueuedAfterArrivalIsRejected()
    {
        var queued = new SimEvent(1, Fixture.Now.AddHours(1), EventTypes.PersonaCreated, null, null, new PersonaCreatedPayload(TaroDef, new PlaceId("taro_room")), null, null, null, Origin.Test, null, null);
        var request = InjectRequest.NotificationArrived(TaroDef, Item("console"), Origin.Test);

        Assert.Equal("ペルソナがない", Reject(Fixture.Context, Fixture.Empty(), [queued], request));
    }

    /// <summary>ペルソナが生きておらず、キューにも生成がなければ、拒否する。</summary>
    [Fact]
    public void InjectionWithoutPersonaIsRejected()
    {
        var request = InjectRequest.NotificationArrived(TaroDef, Item("console"), Origin.Test);

        Assert.Equal("ペルソナがない", Reject(Fixture.Context, Fixture.Empty(), [], request));
    }

    /// <summary>通知の中身（受信箱のアイテム）を作る。Seq は受け付けたときは 0。</summary>
    /// <param name="channel">チャンネルの種類。</param>
    private static InboxItem Item(string channel) =>
        new(0, channel, InboxKind.Message, "mention", new Sender("u1", "花子", "hanako"), Audience.Public, null, "こんにちは", [], [], null, null, null, JsonDocument.Parse("{}").RootElement.Clone());

    /// <summary>検査して、通ることを確かめてドラフトを返す。</summary>
    /// <param name="ctx">規則のコンテキスト。</param>
    /// <param name="state">いまの状態。</param>
    /// <param name="pending">未適用のイベント。</param>
    /// <param name="request">投入の要求。</param>
    private static EventDraft Accept(RuleContext ctx, SimState state, SimEvent[] pending, InjectRequest request)
    {
        var accepted = new InjectionValidator(ctx).TryValidate(state, pending, request, Fixture.Now, out var draft, out var reason);

        Assert.True(accepted, reason);
        return draft!;
    }

    /// <summary>検査して、通らないことを確かめて理由を返す。</summary>
    /// <param name="ctx">規則のコンテキスト。</param>
    /// <param name="state">いまの状態。</param>
    /// <param name="pending">未適用のイベント。</param>
    /// <param name="request">投入の要求。</param>
    private static string Reject(RuleContext ctx, SimState state, SimEvent[] pending, InjectRequest request)
    {
        var accepted = new InjectionValidator(ctx).TryValidate(state, pending, request, Fixture.Now, out var draft, out var reason);

        Assert.False(accepted);
        Assert.Null(draft);
        return reason!;
    }
}
