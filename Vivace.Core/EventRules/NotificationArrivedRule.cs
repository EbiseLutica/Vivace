using Vivace.Core.Domain;
using Vivace.Core.Domain.State;
using Vivace.Core.Events;
using Vivace.Core.Events.Payloads;

namespace Vivace.Core.EventRules;

/// <summary>外から届いた通知を、ペルソナの受信箱に積む。処理はしない。</summary>
internal sealed class NotificationArrivedRule : EventRule<NotificationArrivedPayload>
{
    /// <summary>扱うイベントタイプ。</summary>
    public override string EventType => EventTypes.NotificationArrived;

    /// <summary>通知を受信箱に積む。アイテムの連番は、このイベントの連番にする。</summary>
    protected override ApplyResult Apply(RuleContext ctx, SimState state, SimEvent ev, NotificationArrivedPayload payload)
    {
        if (state.AlivePersona(new PersonaId(payload.DefId.Value)) is not { } persona)
        {
            return ApplyResult.Skipped(state, "ペルソナがない");
        }

        var item = payload.Item with { Seq = ev.Seq };
        return ApplyResult.Applied(state.WithPersona(persona with { Inbox = persona.Inbox.Add(item) }));
    }

    /// <summary>
    /// ペルソナの定義があり、そのチャンネルにつながっていれば受け付ける。ペルソナが生きていないときは、同じ時刻までに生成がキューにあれば受け付ける。
    /// </summary>
    protected override string? CheckInjection(RuleContext ctx, SimState state, IEnumerable<SimEvent> pending, NotificationArrivedPayload payload, DateTimeOffset at)
    {
        if (!ctx.Defs.Personas.TryGetValue(payload.DefId, out var personaDef))
        {
            return "定義がない";
        }

        if (!personaDef.Channels.Contains(payload.Item.Channel))
        {
            return "チャンネルにつながっていない";
        }

        if (state.AlivePersona(new PersonaId(payload.DefId.Value)) is not null)
        {
            return null;
        }

        var queued = pending.Any(ev =>
            ev.EventType == EventTypes.PersonaCreated
            && ev.Time <= at
            && ev.Payload is PersonaCreatedPayload created
            && created.DefId == payload.DefId);
        return queued ? null : "ペルソナがない";
    }
}
