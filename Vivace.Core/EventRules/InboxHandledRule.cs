using System.Collections.Immutable;
using Vivace.Core.Domain.State;
using Vivace.Core.Events;
using Vivace.Core.Events.Payloads;

namespace Vivace.Core.EventRules;

/// <summary>受信箱の処理の結果を当てる。処理した通知を受信箱から外す。行動の途中で届いた通知は、残す。</summary>
internal sealed class InboxHandledRule : EventRule<InboxHandledPayload>
{
    /// <summary>扱うイベントタイプ。</summary>
    public override string EventType => EventTypes.InboxHandled;

    /// <summary>処理した通知（結果の連番）を受信箱から外す。</summary>
    protected override ApplyResult Apply(RuleContext ctx, SimState state, SimEvent ev, InboxHandledPayload payload)
    {
        if (state.AlivePersona(ev.PersonaId) is not { } persona)
        {
            return ApplyResult.Skipped(state, "ペルソナがない");
        }

        var handled = payload.Outcomes.Select(outcome => outcome.ItemSeq).ToImmutableHashSet();
        var remaining = persona.Inbox.RemoveAll(item => handled.Contains(item.Seq));
        return ApplyResult.Applied(state.WithPersona(persona with { Inbox = remaining }));
    }
}
