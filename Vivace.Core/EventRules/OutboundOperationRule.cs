using Vivace.Core.Domain.State;
using Vivace.Core.Events;
using Vivace.Core.Events.Payloads;
using Vivace.Core.Signals;

namespace Vivace.Core.EventRules;

/// <summary>発話でない外向きの操作（フォローなど）の決定を当てる。未送信の操作を積んで、配信を依頼する。</summary>
internal sealed class OutboundOperationRule : EventRule<OutboundOperationPayload>
{
    /// <summary>扱うイベントタイプ。</summary>
    public override string EventType => EventTypes.OutboundOperation;

    /// <summary>未送信の操作を積み、配信のシグナルを出す。「言ったこと」には入れない。</summary>
    protected override ApplyResult Apply(RuleContext ctx, SimState state, SimEvent ev, OutboundOperationPayload payload)
    {
        if (state.AlivePersona(ev.PersonaId) is not { } persona)
        {
            return ApplyResult.Skipped(state, "ペルソナがない");
        }

        var operation = new OutboundOp(ev.Seq, payload.Channel, payload.OperationKind, false, payload.ChannelPayload);
        var updated = persona with { Outbound = persona.Outbound.Add(operation) };
        return ApplyResult.Applied(state.WithPersona(updated), signals: [new DeliverSignal(persona.Id, operation)]);
    }
}
