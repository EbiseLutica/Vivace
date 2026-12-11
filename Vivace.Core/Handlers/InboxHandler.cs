using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Vivace.Core.Definitions.Model;
using Vivace.Core.Domain;
using Vivace.Core.Domain.State;
using Vivace.Core.Events;
using Vivace.Core.Events.Guards;
using Vivace.Core.Events.Payloads;
using Vivace.Core.Llm;
using Vivace.Core.Signals;
using Vivace.Core.Time;

namespace Vivace.Core.Handlers;

/// <summary>
/// 受信箱の効果（sns.inbox）。スマホを開いた副行動の終わりに、受信箱の先頭から最大 20 件を処理する。
/// 話しかけは、同じ会話の最後の1通に返信する（文面は LLM が作る）。フォローは、方針が always ならフォローし返す。
/// リアクションは見たものとして扱い、ほかは何もしない。文面が作れなかった話しかけは処理せず、受信箱に残す。
/// </summary>
internal static class InboxHandler
{
    /// <summary>効果の名前（行動の effects.handler）。</summary>
    public const string Name = "sns.inbox";

    /// <summary>LLM の目的。</summary>
    public const string Purpose = "inbox.reply";

    /// <summary>1回のスマホを開く機会で処理する通知の上限。</summary>
    public const int BatchLimit = 20;

    /// <summary>
    /// 受信箱を処理する。出力は返信（outbound.speech）、フォローバック（outbound.operation）、処理の結果（inbox.handled）。
    /// 例外は、文面の作れなかった話しかけだけを残して続ける。取り消しは例外として伝える。
    /// </summary>
    /// <param name="ctx">規則のコンテキスト（定義とルート）。</param>
    /// <param name="llm">LLM。</param>
    /// <param name="snapshot">起動の時点の状態。</param>
    /// <param name="effect">起動のシグナル。</param>
    /// <param name="ct">取り消し。</param>
    public static async Task<ImmutableArray<EventDraft>> RunAsync(RuleContext ctx, ILlmClient llm, SimState snapshot, StartEffectSignal effect, CancellationToken ct)
    {
        var persona = snapshot.Personas[effect.Persona];
        var world = ctx.Defs.Worlds[snapshot.Worlds[persona.World].DefId];
        var personaDef = ctx.Defs.Personas[persona.DefId];
        var guard = new Guard([new ActivityVersionCheck(effect.ActivityVersion)], RejectAction.Drop);
        var drafts = new List<EventDraft>();
        var outcomes = new List<InboxHandledPayload.InboxOutcome>();
        var items = persona.Inbox.OrderBy(item => item.Seq).Take(BatchLimit).ToList();

        var followed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.Where(item => item.Kind == InboxKind.Follow))
        {
            if (personaDef.FollowBack == FollowBackPolicy.Always && followed.Add(item.Sender.UserId))
            {
                drafts.Add(Operation(effect, persona, item, "follow", new Dictionary<string, string>(StringComparer.Ordinal) { ["userId"] = item.Sender.UserId }, guard));
                outcomes.Add(new(item.Seq, InboxHandledPayload.InboxOutcomeKind.FollowBack));
            }
            else
            {
                outcomes.Add(new(item.Seq, InboxHandledPayload.InboxOutcomeKind.Seen));
            }
        }

        foreach (var item in items.Where(item => item.Kind == InboxKind.Reaction))
        {
            outcomes.Add(new(item.Seq, InboxHandledPayload.InboxOutcomeKind.Seen));
        }

        foreach (var item in items.Where(item => item.Kind == InboxKind.Other))
        {
            outcomes.Add(new(item.Seq, InboxHandledPayload.InboxOutcomeKind.Nothing));
        }

        foreach (var conversation in items.Where(item => item.Kind == InboxKind.Message).GroupBy(item => item.ConversationKey ?? $"seq:{item.Seq}", StringComparer.Ordinal))
        {
            var group = conversation.ToList();
            var last = group[^1];
            try
            {
                var reply = await llm.GenerateTextAsync(ReplyRequest(ctx, personaDef, world, persona, effect, last), ct);
                var body = reply.Value.Trim();
                var kind = body.Length == 0 ? InboxHandledPayload.InboxOutcomeKind.Nothing : InboxHandledPayload.InboxOutcomeKind.Reply;
                if (body.Length > 0)
                {
                    var speech = new OutboundSpeechPayload(last.Channel, OutboundSpeechPayload.OutboundPostKind.Reply, body, last.Sender.UserId, last.Audience, group.Select(item => item.Seq).ToImmutableArray(), last.Payload, null);
                    drafts.Add(new EventDraft(effect.Horizon, EventTypes.OutboundSpeech, persona.World, persona.Id, speech, guard, effect.BatchSeq));
                }

                outcomes.AddRange(group.Select(item => new InboxHandledPayload.InboxOutcome(item.Seq, kind)));
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
            }
        }

        drafts.Add(new EventDraft(effect.Horizon, EventTypes.InboxHandled, persona.World, persona.Id, new InboxHandledPayload([.. outcomes], null), guard, effect.BatchSeq));
        return [.. drafts];
    }

    /// <summary>
    /// 処理をしない出力（追いつきの最中、または効果が失敗したとき）。処理の結果は空にし、通知は受信箱に残す（配信もしない）。
    /// </summary>
    /// <param name="snapshot">起動の時点の状態。</param>
    /// <param name="effect">起動のシグナル。</param>
    public static ImmutableArray<EventDraft> Skipped(SimState snapshot, StartEffectSignal effect)
    {
        var persona = snapshot.Personas[effect.Persona];
        var guard = new Guard([new ActivityVersionCheck(effect.ActivityVersion)], RejectAction.Drop);
        return [new EventDraft(effect.Horizon, EventTypes.InboxHandled, persona.World, persona.Id, new InboxHandledPayload([], null), guard, effect.BatchSeq)];
    }

    /// <summary>フォローバックなどの発話でない操作を、出力のイベントにする。チャンネルは通知のチャンネル。</summary>
    private static EventDraft Operation(StartEffectSignal effect, PersonaState persona, InboxItem item, string kind, Dictionary<string, string> payload, Guard guard) =>
        new(effect.Horizon, EventTypes.OutboundOperation, persona.World, persona.Id, new OutboundOperationPayload(item.Channel, kind, JsonSerializer.SerializeToElement(payload)), guard, effect.BatchSeq);

    /// <summary>
    /// 返信の呼び出し。システムの指示にはペルソナと世界の lore、メッセージには時刻、いまの行動、場所、相手の本文とそれまでの会話を置く。
    /// </summary>
    private static LlmRequest ReplyRequest(RuleContext ctx, PersonaDef personaDef, WorldDef world, PersonaState persona, StartEffectSignal effect, InboxItem item)
    {
        var (date, time) = LocalTimeHelper.ToLocal(effect.Horizon, world.UtcOffset);
        var localTime = string.Create(CultureInfo.InvariantCulture, $"{date:yyyy-MM-dd} {time:HH:mm}");
        var placeName = world.Places.FirstOrDefault(place => place.Id == effect.Place.Value)?.Name ?? effect.Place.Value;
        var examples = string.Join('\n', personaDef.Examples.Select(example => $"- {example}"));
        var system = $"""
            あなたは、次の人物として、スマホに届いたメッセージに返事を1つ書きます。
            人物：{personaDef.Name}
            {personaDef.Lore}
            発言例：
            {examples}
            世界：{world.Name}
            {world.Lore}
            返事は、いまの行動、場所、時刻と矛盾しないように書きます。ここに書いていない人の、いまの様子や居場所は書きません。
            書くのは返事の本文だけです。説明、見出し、引用符、複数の案は書きません。
            """;
        var header = string.Join('\n', new[] { $"いまの時刻：{localTime}", SnsPostHandler.ActivityLine(ctx, persona, effect), $"いる場所：{placeName}" }.OfType<string>());
        var thread = string.Join('\n', item.Thread.Select(message => $"- {(message.IsSelf ? "自分" : message.Sender.DisplayName)}: {message.Text}"));
        var user = $"""
            {header}
            {item.Sender.DisplayName}からのメッセージ：
            {item.Text ?? string.Empty}
            それまでの会話：
            {(thread.Length > 0 ? thread : "- まだない")}
            """;
        return new LlmRequest(LlmTier.Main, Purpose, system, [new LlmMessage(LlmRole.User, user)]);
    }

}
