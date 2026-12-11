using System.Collections.Immutable;
using System.Text.Json;
using Vivace.Core;
using Vivace.Core.Definitions;
using Vivace.Core.Domain;
using Vivace.Core.Domain.State;
using Vivace.Core.Events;
using Vivace.Core.Events.Payloads;
using Vivace.Core.Handlers;
using Vivace.Core.Llm;
using Vivace.Core.Routes;
using Vivace.Core.Signals;
using Vivace.Testing;
using Vivace.Tests.Definitions;
using Vivace.Tests.Support;

namespace Vivace.Tests.Handlers;

/// <summary>
/// 受信箱の処理。会話ごとの返事（同じ会話は最後の1通へ1回）、DM の公開範囲の引き継ぎ、フォローバック（方針つき、同じ送り主は1回）、LLM が失敗した会話だけ受信箱に残ること。
/// </summary>
public class InboxHandlerTests
{
    private static readonly PlaceId TaroRoom = new("taro_room");

    /// <summary>同じ会話の複数通は、LLM を1回だけ呼び、最後の1通へ1件の返事にまとめる。返事の根拠は、その会話の全部の通知。</summary>
    [Fact]
    public async Task SameConversationGetsOneReplyToItsLastMessage()
    {
        var state = Arrive(Fixture.WithTaro(), Message(10, "a", Audience.Public, "一通目"), Message(11, "a", Audience.Public, "二通目"));

        var drafts = await Run(new ScriptedLlm().Reply("inbox.reply", "まとめての返事"), state, Fixture.Context);

        var speech = Assert.Single(drafts, draft => draft.EventType == EventTypes.OutboundSpeech).Payload as OutboundSpeechPayload;
        Assert.NotNull(speech);
        Assert.Equal([10L, 11L], speech.BasisSeqs);
    }

    /// <summary>LLM が失敗した会話は受信箱に残り、ほかの会話の返事は続けて作る。</summary>
    [Fact]
    public async Task FailingConversationStaysInTheInboxAndOthersStillReply()
    {
        var state = Arrive(Fixture.WithTaro(), Message(10, "a", Audience.Public, "AAA"), Message(11, "b", Audience.Public, "BBB"));
        var llm = new ScriptedLlm()
            .Fail("inbox.reply", new InvalidOperationException("LLM の失敗"), contains: "AAA")
            .Reply("inbox.reply", "Bへの返事", contains: "BBB");

        var drafts = await Run(llm, state, Fixture.Context);

        var speech = Assert.Single(drafts, draft => draft.EventType == EventTypes.OutboundSpeech).Payload as OutboundSpeechPayload;
        Assert.NotNull(speech);
        Assert.Equal([11L], speech.BasisSeqs);
        var handled = Assert.Single(drafts, draft => draft.EventType == EventTypes.InboxHandled).Payload as InboxHandledPayload;
        Assert.NotNull(handled);
        Assert.DoesNotContain(handled.Outcomes, outcome => outcome.ItemSeq == 10);
        Assert.Contains(handled.Outcomes, outcome => outcome.ItemSeq == 11 && outcome.Result == InboxHandledPayload.InboxOutcomeKind.Reply);
    }

    /// <summary>DM への返事は、DM の公開範囲を引き継ぐ（公開の返事にしない）。返信先は送り主。</summary>
    [Fact]
    public async Task DmReplyKeepsTheDmAudienceAndAddressesTheSender()
    {
        var state = Arrive(Fixture.WithTaro(), Message(10, "dm", Audience.Dm, "内緒の話"));

        var drafts = await Run(new ScriptedLlm().Reply("inbox.reply", "内緒の返事"), state, Fixture.Context);

        var speech = Assert.Single(drafts, draft => draft.EventType == EventTypes.OutboundSpeech).Payload as OutboundSpeechPayload;
        Assert.NotNull(speech);
        Assert.Equal(Audience.Dm, speech.Audience);
        Assert.Equal("花子", speech.ReplyTo);
    }

    /// <summary>フォローバックの方針が Always でなければ、フォローし返さない。フォローは既読（見た）として処理する。</summary>
    [Fact]
    public async Task NoFollowBackWhenThePolicyIsNotAlways()
    {
        var context = ContextWithFollowBack("never");
        var state = Arrive(Fixture.WithTaro(), Follow(10, "花子"));

        var drafts = await Run(new ScriptedLlm(), state, context);

        Assert.DoesNotContain(drafts, draft => draft.EventType == EventTypes.OutboundOperation);
        var handled = Assert.Single(drafts, draft => draft.EventType == EventTypes.InboxHandled).Payload as InboxHandledPayload;
        Assert.NotNull(handled);
        Assert.Equal(InboxHandledPayload.InboxOutcomeKind.Seen, Assert.Single(handled.Outcomes).Result);
    }

    /// <summary>同じ送り主からの同じ回のフォローは、1回だけフォローし返す。残りは既読として処理する。</summary>
    [Fact]
    public async Task SameSenderIsFollowedBackOnlyOnceInABatch()
    {
        var state = Arrive(Fixture.WithTaro(), Follow(10, "花子"), Follow(11, "花子"));

        var drafts = await Run(new ScriptedLlm(), state, Fixture.Context);

        Assert.Single(drafts, draft => draft.EventType == EventTypes.OutboundOperation);
        var handled = Assert.Single(drafts, draft => draft.EventType == EventTypes.InboxHandled).Payload as InboxHandledPayload;
        Assert.NotNull(handled);
        Assert.Equal(InboxHandledPayload.InboxOutcomeKind.FollowBack, handled.Outcomes.Single(outcome => outcome.ItemSeq == 10).Result);
        Assert.Equal(InboxHandledPayload.InboxOutcomeKind.Seen, handled.Outcomes.Single(outcome => outcome.ItemSeq == 11).Result);
    }

    /// <summary>受信箱の処理の効果を1回走らせる（起動の時点の状態から、出力のイベント）。</summary>
    private static Task<ImmutableArray<EventDraft>> Run(ILlmClient llm, SimState state, RuleContext context) =>
        InboxHandler.RunAsync(context, llm, state, new StartEffectSignal(10, Fixture.Taro, Fixture.Now.AddMinutes(8), InboxHandler.Name, TaroRoom, 0), CancellationToken.None);

    /// <summary>通知を太郎の受信箱に入れた状態。</summary>
    private static SimState Arrive(SimState state, params (long Seq, InboxItem Item)[] arrivals)
    {
        var context = Fixture.Context;
        foreach (var (seq, item) in arrivals)
        {
            state = new EventApplier(context).Apply(state, Fixture.Event(seq, Fixture.Now, EventTypes.NotificationArrived, new NotificationArrivedPayload(new PersonaDefId("taro"), item), null)).State;
        }

        return state;
    }

    /// <summary>会話の鍵つきのメッセージ（送り主は花子）。</summary>
    private static (long Seq, InboxItem Item) Message(long seq, string conversation, Audience audience, string text) =>
        (seq, Item(seq, InboxKind.Message, "mention", "花子", audience, conversation, text));

    /// <summary>フォロー（送り主は指定）。</summary>
    private static (long Seq, InboxItem Item) Follow(long seq, string sender) =>
        (seq, Item(seq, InboxKind.Follow, "follow", sender, Audience.Public, null, null));

    /// <summary>コンソールの形のアイテム。</summary>
    private static InboxItem Item(long seq, InboxKind kind, string channelType, string sender, Audience audience, string? conversation, string? text) =>
        new(0, Scenario.ChannelKind, kind, channelType, new Sender(sender, sender, null), audience, conversation, text, [], [], null, null, null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { ["line"] = channelType }));

    /// <summary>太郎のフォローバックの方針だけを書き換えた規則のコンテキスト。</summary>
    private static RuleContext ContextWithFollowBack(string policy)
    {
        var files = DefinitionFixtures.Replaced("personas/taro.toml", "follow_back = \"always\"", $"follow_back = \"{policy}\"");
        var definitions = DefinitionLoader.LoadFiles(files).Definitions ?? throw new InvalidOperationException("定義が読めません。");
        return new RuleContext(definitions, RouteCache.Create(definitions));
    }
}
